using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

/// <summary>
/// Read-only tracker that scans the entity table to count enemy melee events and own parry activations.
/// </summary>
public sealed class MeleeParryCounter
{
    private const int ChunkCount = 64;
    private const int ChunkSlots = 512;
    private const int DefaultStride = 0x70;
    private const long StaleEntityScanThreshold = 250;
    private const double EventDebounceMs = 250.0;
    private const float TimestampEpsilon = 0.001f;

    private const ulong OffIdentity = 0x10;
    private const ulong OffIdentityDesigner = 0x20;
    private const ulong OffOwnerHandle = 0x51C;

    private const ulong OffChanneling = 0x748;
    private const ulong OffInCastDelay = 0x749;
    private const ulong OffShouldBeExecuted = 0x74A;
    private const ulong OffCastCompleted = 0x778;
    private const ulong OffChannelStart = 0x77C;
    private const ulong OffCastDelayStart = 0x780;
    private const ulong OffActiveReason = 0x144C;

    private const int StateBlockSize = (int)(OffCastDelayStart + 4 - OffChanneling); // 0x748..0x784 = 60 bytes

    private enum AbilityKind : byte
    {
        None = 0,
        Melee = 1,
        Parry = 2
    }

    private struct EnemyMeleeState
    {
        public float CastCompleted;
        public float CastDelayStart;
        public float ChannelStart;
        public byte ShouldBeExecuted;
        public byte Channeling;
        public byte InCastDelay;
        public DateTime LastCountUtc;
        public long LastSeenScan;
    }

    private struct ParryTrackState
    {
        public bool Active;
        public float ChannelStart;
        public float CastDelayStart;
        public float CastCompleted;
        public DateTime LastCountUtc;
        public long LastSeenScan;
    }

    private readonly byte[] _ptrTableBuf = new byte[ChunkCount * 8];
    private readonly ulong[] _chunks = new ulong[ChunkCount];
    private byte[] _chunkBuf;
    private readonly byte[] _u64Buf = new byte[8];
    private readonly byte[] _u32Buf = new byte[4];
    private readonly byte[] _u8Buf = new byte[1];
    private readonly byte[] _stateBuf = new byte[StateBlockSize];

    private readonly HashSet<ulong> _seenInPass = new HashSet<ulong>();
    private readonly Dictionary<ulong, AbilityKind> _designerCache = new Dictionary<ulong, AbilityKind>(128);
    private readonly Dictionary<ulong, EnemyMeleeState> _enemyMeleeStates = new Dictionary<ulong, EnemyMeleeState>(32);
    private readonly Dictionary<ulong, ParryTrackState> _ownParryStates = new Dictionary<ulong, ParryTrackState>(8);
    private readonly List<ulong> _pruneBuf = new List<ulong>(16);

    private long _scanSerial;
    private bool _diagWritten;

    public int EnemyMeleeCount { get; private set; }
    public int OwnParryCount { get; private set; }
    public int EnemyMeleeFound { get; private set; }
    public int TotalMeleeFound { get; private set; }
    public int TotalParryFound { get; private set; }
    public int TotalEntitiesScanned { get; private set; }

    /// <summary>
    /// Clears all saved snapshots/states and zeroes all counters.
    /// </summary>
    public void Reset()
    {
        _scanSerial = 0;
        _diagWritten = false;
        _enemyMeleeStates.Clear();
        _ownParryStates.Clear();
        EnemyMeleeCount = 0;
        OwnParryCount = 0;
        EnemyMeleeFound = 0;
        TotalMeleeFound = 0;
        TotalParryFound = 0;
        TotalEntitiesScanned = 0;
    }

    /// <summary>
    /// Scans all chunks in the entity table and updates melee event and parry counters.
    /// </summary>
    public void Update(
        ProcessMemory mem,
        ulong moduleBase,
        uint moduleSize,
        ulong entityListPtr,
        ulong localPawn,
        ulong localController)
    {
        EnemyMeleeFound = 0;
        TotalMeleeFound = 0;
        TotalParryFound = 0;
        TotalEntitiesScanned = 0;

        if (mem == null || !mem.IsOpen || !ProcessMemory.IsValidUserAddress(entityListPtr))
            return;

        int stride = Offsets.Stride;
        if (stride <= 0 || stride > 0x1000) stride = DefaultStride;

        ulong chunkArray;
        int detectedStride, probeValidChunks, probeReadable;
        if (!Offsets.ResolveChunkArrayForPass(
                mem,
                entityListPtr,
                stride,
                true,
                false,
                out chunkArray,
                out detectedStride,
                out probeValidChunks,
                out probeReadable))
        {
            return;
        }
        if (detectedStride > 0)
            stride = detectedStride;

        if (!mem.ReadBytes(chunkArray, _ptrTableBuf, _ptrTableBuf.Length))
        {
            for (int c = 0; c < ChunkCount; c++)
                _chunks[c] = ReadPtrFast(mem, chunkArray + (ulong)(c * 8));
        }
        else
        {
            for (int c = 0; c < ChunkCount; c++)
                _chunks[c] = BitConverter.ToUInt64(_ptrTableBuf, c * 8);
        }

        int chunkSize = ChunkSlots * stride;
        if (_chunkBuf == null || _chunkBuf.Length != chunkSize)
            _chunkBuf = new byte[chunkSize];

        DateTime nowUtc = DateTime.UtcNow;
        bool hasLocal = (localPawn != 0 || localController != 0);
        int validChunks = 0;
        int totalEntitiesThisTick = 0;
        int enemyMeleeThisTick = 0;
        int totalMeleeThisTick = 0;
        int totalParryThisTick = 0;

        _scanSerial++;
        _seenInPass.Clear();
        _designerCache.Clear();

        for (int chunkIdx = 0; chunkIdx < ChunkCount; chunkIdx++)
        {
            ulong chunk = _chunks[chunkIdx];
            if (!ProcessMemory.IsValidUserAddress(chunk)) continue;
            if (!mem.ReadBytes(chunk, _chunkBuf, chunkSize)) continue;

            validChunks++;

            for (int slot = 0; slot < ChunkSlots; slot++)
            {
                ulong entity = BitConverter.ToUInt64(_chunkBuf, slot * stride);
                if (!ProcessMemory.IsValidUserAddress(entity)) continue;
                if (!_seenInPass.Add(entity)) continue;

                totalEntitiesThisTick++;

                AbilityKind kind = ReadAndClassifyAbility(mem, entity);
                if (kind == AbilityKind.None) continue;

                ulong owner = ResolveOwner(mem, entity, stride);
                bool isOwn = hasLocal && owner != 0 && ((localPawn != 0 && owner == localPawn) || (localController != 0 && owner == localController));

                if (kind == AbilityKind.Parry)
                {
                    totalParryThisTick++;
                    if (hasLocal && isOwn)
                        UpdateOwnParry(mem, entity, nowUtc);
                }
                else if (kind == AbilityKind.Melee)
                {
                    totalMeleeThisTick++;
                    enemyMeleeThisTick++;
                    UpdateEnemyMeleeEvent(mem, entity, nowUtc);
                }
            }
        }

        if (validChunks < Offsets.MinValidEntityChunks)
            return;

        EnemyMeleeFound = enemyMeleeThisTick;
        TotalMeleeFound = totalMeleeThisTick;
        TotalParryFound = totalParryThisTick;
        TotalEntitiesScanned = totalEntitiesThisTick;

        if (!_diagWritten && totalEntitiesThisTick > 0)
        {
            WriteDiagnosticsSnapshot(mem, entityListPtr, chunkArray, stride, validChunks, totalEntitiesThisTick, localPawn, localController);
            _diagWritten = true;
        }

        PruneStaleMeleeStates();
        PruneStaleParryStates();
    }

    private void UpdateOwnParry(ProcessMemory mem, ulong entity, DateTime nowUtc)
    {
        float castCompleted;
        float castDelayStart;
        float channelStart;
        byte shouldBeExecuted;
        byte channeling;
        byte inCastDelay;

        if (!TryReadAbilityBlock(
                mem,
                entity,
                out castCompleted,
                out castDelayStart,
                out channelStart,
                out shouldBeExecuted,
                out channeling,
                out inCastDelay))
        {
            return;
        }

        int activeReason = ReadIntFast(mem, entity + OffActiveReason);
        bool isActive = (channeling != 0 || inCastDelay != 0 || shouldBeExecuted != 0 || activeReason != 0);

        ParryTrackState prev;
        if (!_ownParryStates.TryGetValue(entity, out prev))
        {
            ParryTrackState initial;
            initial.Active = isActive;
            initial.ChannelStart = SanitizeTimestamp(channelStart);
            initial.CastDelayStart = SanitizeTimestamp(castDelayStart);
            initial.CastCompleted = SanitizeTimestamp(castCompleted);
            initial.LastCountUtc = DateTime.MinValue;
            initial.LastSeenScan = _scanSerial;
            _ownParryStates[entity] = initial;
            return;
        }

        bool triggered =
            (!prev.Active && isActive) ||
            IsTimestampIncreased(prev.ChannelStart, channelStart) ||
            IsTimestampIncreased(prev.CastDelayStart, castDelayStart) ||
            IsTimestampIncreased(prev.CastCompleted, castCompleted);

        DateTime lastCountUtc = prev.LastCountUtc;
        if (triggered && (lastCountUtc == DateTime.MinValue || (nowUtc - lastCountUtc).TotalMilliseconds >= EventDebounceMs))
        {
            OwnParryCount++;
            lastCountUtc = nowUtc;
        }

        ParryTrackState next;
        next.Active = isActive;
        next.ChannelStart = IsValidPositiveTimestamp(channelStart) ? channelStart : prev.ChannelStart;
        next.CastDelayStart = IsValidPositiveTimestamp(castDelayStart) ? castDelayStart : prev.CastDelayStart;
        next.CastCompleted = IsValidPositiveTimestamp(castCompleted) ? castCompleted : prev.CastCompleted;
        next.LastCountUtc = lastCountUtc;
        next.LastSeenScan = _scanSerial;
        _ownParryStates[entity] = next;
    }

    private void UpdateEnemyMeleeEvent(ProcessMemory mem, ulong entity, DateTime nowUtc)
    {
        float castCompleted;
        float castDelayStart;
        float channelStart;
        byte shouldBeExecuted;
        byte channeling;
        byte inCastDelay;

        if (!TryReadAbilityBlock(
                mem,
                entity,
                out castCompleted,
                out castDelayStart,
                out channelStart,
                out shouldBeExecuted,
                out channeling,
                out inCastDelay))
        {
            return;
        }

        EnemyMeleeState prev;
        if (!_enemyMeleeStates.TryGetValue(entity, out prev))
        {
            EnemyMeleeState initial;
            initial.CastCompleted = SanitizeTimestamp(castCompleted);
            initial.CastDelayStart = SanitizeTimestamp(castDelayStart);
            initial.ChannelStart = SanitizeTimestamp(channelStart);
            initial.ShouldBeExecuted = shouldBeExecuted;
            initial.Channeling = channeling;
            initial.InCastDelay = inCastDelay;
            initial.LastCountUtc = DateTime.MinValue;
            initial.LastSeenScan = _scanSerial;
            _enemyMeleeStates[entity] = initial;
            return;
        }

        bool triggered =
            IsTimestampIncreased(prev.CastCompleted, castCompleted) ||
            IsTimestampIncreased(prev.CastDelayStart, castDelayStart) ||
            IsTimestampIncreased(prev.ChannelStart, channelStart) ||
            (prev.ShouldBeExecuted == 0 && shouldBeExecuted != 0) ||
            (prev.Channeling == 0 && channeling != 0) ||
            (prev.InCastDelay == 0 && inCastDelay != 0);

        DateTime lastCountUtc = prev.LastCountUtc;
        if (triggered && (lastCountUtc == DateTime.MinValue || (nowUtc - lastCountUtc).TotalMilliseconds >= EventDebounceMs))
        {
            EnemyMeleeCount++;
            lastCountUtc = nowUtc;
        }

        EnemyMeleeState next;
        next.CastCompleted = IsValidPositiveTimestamp(castCompleted) ? castCompleted : prev.CastCompleted;
        next.CastDelayStart = IsValidPositiveTimestamp(castDelayStart) ? castDelayStart : prev.CastDelayStart;
        next.ChannelStart = IsValidPositiveTimestamp(channelStart) ? channelStart : prev.ChannelStart;
        next.ShouldBeExecuted = shouldBeExecuted;
        next.Channeling = channeling;
        next.InCastDelay = inCastDelay;
        next.LastCountUtc = lastCountUtc;
        next.LastSeenScan = _scanSerial;
        _enemyMeleeStates[entity] = next;
    }

    private bool TryReadAbilityBlock(
        ProcessMemory mem,
        ulong entity,
        out float castCompleted,
        out float castDelayStart,
        out float channelStart,
        out byte shouldBeExecuted,
        out byte channeling,
        out byte inCastDelay)
    {
        if (mem.ReadBytes(entity + OffChanneling, _stateBuf, StateBlockSize))
        {
            channeling = _stateBuf[0];
            inCastDelay = _stateBuf[(int)(OffInCastDelay - OffChanneling)];
            shouldBeExecuted = _stateBuf[(int)(OffShouldBeExecuted - OffChanneling)];
            castCompleted = BitConverter.ToSingle(_stateBuf, (int)(OffCastCompleted - OffChanneling));
            channelStart = BitConverter.ToSingle(_stateBuf, (int)(OffChannelStart - OffChanneling));
            castDelayStart = BitConverter.ToSingle(_stateBuf, (int)(OffCastDelayStart - OffChanneling));
            return true;
        }

        if (!mem.ReadBytes(entity + OffCastCompleted, _u32Buf, 4))
        {
            castCompleted = 0f;
            castDelayStart = 0f;
            channelStart = 0f;
            shouldBeExecuted = 0;
            channeling = 0;
            inCastDelay = 0;
            return false;
        }
        castCompleted = BitConverter.ToSingle(_u32Buf, 0);
        castDelayStart = ReadFloatFast(mem, entity + OffCastDelayStart);
        channelStart = ReadFloatFast(mem, entity + OffChannelStart);
        shouldBeExecuted = ReadByteFast(mem, entity + OffShouldBeExecuted);
        channeling = ReadByteFast(mem, entity + OffChanneling);
        inCastDelay = ReadByteFast(mem, entity + OffInCastDelay);
        return true;
    }

    private static bool IsValidPositiveTimestamp(float value)
    {
        return value > 0f && !float.IsNaN(value) && !float.IsInfinity(value);
    }

    private static float SanitizeTimestamp(float value)
    {
        return IsValidPositiveTimestamp(value) ? value : 0f;
    }

    private static bool IsTimestampIncreased(float prev, float curr)
    {
        if (!IsValidPositiveTimestamp(curr)) return false;
        float safePrev = IsValidPositiveTimestamp(prev) ? prev : 0f;
        return curr > safePrev + TimestampEpsilon;
    }

    private void PruneStaleMeleeStates()
    {
        if (_enemyMeleeStates.Count == 0) return;

        _pruneBuf.Clear();
        foreach (KeyValuePair<ulong, EnemyMeleeState> kv in _enemyMeleeStates)
        {
            if (_scanSerial - kv.Value.LastSeenScan > StaleEntityScanThreshold)
                _pruneBuf.Add(kv.Key);
        }

        for (int i = 0; i < _pruneBuf.Count; i++)
            _enemyMeleeStates.Remove(_pruneBuf[i]);
    }

    private void PruneStaleParryStates()
    {
        if (_ownParryStates.Count == 0) return;

        _pruneBuf.Clear();
        foreach (KeyValuePair<ulong, ParryTrackState> kv in _ownParryStates)
        {
            if (_scanSerial - kv.Value.LastSeenScan > StaleEntityScanThreshold)
                _pruneBuf.Add(kv.Key);
        }

        for (int i = 0; i < _pruneBuf.Count; i++)
            _ownParryStates.Remove(_pruneBuf[i]);
    }

    private AbilityKind ReadAndClassifyAbility(ProcessMemory mem, ulong entity)
    {
        ulong identity = ReadPtrFast(mem, entity + OffIdentity);
        if (!ProcessMemory.IsValidUserAddress(identity)) return AbilityKind.None;

        ulong designerPtr = ReadPtrFast(mem, identity + OffIdentityDesigner);
        if (!ProcessMemory.IsValidUserAddress(designerPtr)) return AbilityKind.None;

        AbilityKind cached;
        if (_designerCache.TryGetValue(designerPtr, out cached))
            return cached;

        string designer = mem.ReadName(designerPtr, 64);
        AbilityKind classified = ClassifyDesigner(designer);
        _designerCache[designerPtr] = classified;
        return classified;
    }

    private static AbilityKind ClassifyDesigner(string designer)
    {
        if (string.IsNullOrEmpty(designer)) return AbilityKind.None;
        if (designer.IndexOf("parry", StringComparison.OrdinalIgnoreCase) >= 0)
            return AbilityKind.Parry;

        if (designer.IndexOf("upgrade", StringComparison.OrdinalIgnoreCase) >= 0
            || designer.IndexOf("trooper", StringComparison.OrdinalIgnoreCase) >= 0
            || designer.IndexOf("creep", StringComparison.OrdinalIgnoreCase) >= 0)
            return AbilityKind.None;

        if (designer.IndexOf("melee", StringComparison.OrdinalIgnoreCase) >= 0)
            return AbilityKind.Melee;

        return AbilityKind.None;
    }

    private ulong ResolveOwner(ProcessMemory mem, ulong entity, int stride)
    {
        int ownerHandle = ReadIntFast(mem, entity + OffOwnerHandle);
        if (ownerHandle == 0 || ownerHandle == -1) return 0;

        int ownerIdx = ownerHandle & 0x7FFF;
        if (ownerIdx <= 0) return 0;

        int chunkIdx = ownerIdx >> 9;
        if (chunkIdx < 0 || chunkIdx >= ChunkCount) return 0;

        ulong chunk = _chunks[chunkIdx];
        if (!ProcessMemory.IsValidUserAddress(chunk)) return 0;

        ulong owner = ReadPtrFast(mem, chunk + (ulong)stride * (uint)(ownerIdx & 0x1FF));
        if (!ProcessMemory.IsValidUserAddress(owner) || owner == entity) return 0;
        return owner;
    }

    private void WriteDiagnosticsSnapshot(
        ProcessMemory mem,
        ulong entityListPtr,
        ulong chunkArray,
        int stride,
        int validChunks,
        int totalEntities,
        ulong localPawn,
        ulong localController)
    {
        try
        {
            int chunkSize = ChunkSlots * stride;
            if (_chunkBuf == null || _chunkBuf.Length != chunkSize) return;

            int validIdentities = 0;
            int validDesignerPtrs = 0;
            int nonEmptyNames = 0;

            HashSet<ulong> diagSeen = new HashSet<ulong>();
            HashSet<string> sampleNames = new HashSet<string>(StringComparer.Ordinal);
            List<string> sampleList = new List<string>(40);
            List<string> matchedLines = new List<string>(80);

            for (int chunkIdx = 0; chunkIdx < ChunkCount; chunkIdx++)
            {
                ulong chunk = _chunks[chunkIdx];
                if (!ProcessMemory.IsValidUserAddress(chunk)) continue;
                if (!mem.ReadBytes(chunk, _chunkBuf, chunkSize)) continue;

                for (int slot = 0; slot < ChunkSlots; slot++)
                {
                    ulong entity = BitConverter.ToUInt64(_chunkBuf, slot * stride);
                    if (!ProcessMemory.IsValidUserAddress(entity)) continue;
                    if (!diagSeen.Add(entity)) continue;

                    ulong identity = ReadPtrFast(mem, entity + OffIdentity);
                    if (!ProcessMemory.IsValidUserAddress(identity)) continue;
                    validIdentities++;

                    ulong designerPtr = ReadPtrFast(mem, identity + OffIdentityDesigner);
                    if (!ProcessMemory.IsValidUserAddress(designerPtr)) continue;
                    validDesignerPtrs++;

                    string name = mem.ReadName(designerPtr, 64);
                    if (string.IsNullOrEmpty(name)) continue;
                    nonEmptyNames++;

                    if (sampleList.Count < 40 && sampleNames.Add(name))
                        sampleList.Add(name);

                    bool isMatch =
                        name.IndexOf("melee", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("parry", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("punch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("ability", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("weapon", StringComparison.OrdinalIgnoreCase) >= 0;

                    if (isMatch && matchedLines.Count < 80)
                    {
                        ulong owner = ResolveOwner(mem, entity, stride);
                        bool isOwn = (localPawn != 0 && owner == localPawn) || (localController != 0 && owner == localController);

                        float cc, cds, chs;
                        byte sbe, ch, icd;
                        bool blkOk = TryReadAbilityBlock(mem, entity, out cc, out cds, out chs, out sbe, out ch, out icd);
                        int ar = ReadIntFast(mem, entity + OffActiveReason);

                        matchedLines.Add(string.Format(
                            "ent=0x{0:X} name=\"{1}\" owner=0x{2:X} isOwn={3} blk={4} 748={5} 749={6} 74A={7} 778={8:0.###} 77C={9:0.###} 780={10:0.###} 144C={11}",
                            entity, name, owner, isOwn, blkOk, ch, icd, sbe, cc, chs, cds, ar));
                    }
                }
            }

            StringBuilder sb = new StringBuilder(4096);
            sb.AppendFormat("UTC={0:O}", DateTime.UtcNow).AppendLine();
            sb.AppendFormat(
                "entityListPtr=0x{0:X} chunkArray=0x{1:X} stride=0x{2:X} validChunks={3} totalEntities={4}",
                entityListPtr, chunkArray, stride, validChunks, totalEntities).AppendLine();
            sb.AppendFormat(
                "localPawn=0x{0:X} localController=0x{1:X} EnemyMeleeFound={2} TotalMeleeFound={3} TotalParryFound={4}",
                localPawn, localController, EnemyMeleeFound, TotalMeleeFound, TotalParryFound).AppendLine();
            sb.AppendFormat(
                "validIdentities={0} validDesignerPtrs={1} nonEmptyNames={2}",
                validIdentities, validDesignerPtrs, nonEmptyNames).AppendLine();

            sb.AppendLine("--- Matched Entities (melee/parry/punch/ability/weapon, max 80) ---");
            for (int i = 0; i < matchedLines.Count; i++)
                sb.AppendLine(matchedLines[i]);

            sb.AppendLine("--- Sample Designer Names (max 40) ---");
            for (int i = 0; i < sampleList.Count; i++)
                sb.AppendLine(sampleList[i]);

            string diagPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "melee_diag.txt");
            File.WriteAllText(diagPath, sb.ToString(), Encoding.UTF8);
        }
        catch
        {
        }
    }

    private ulong ReadPtrFast(ProcessMemory mem, ulong addr)
    {
        return mem.ReadBytes(addr, _u64Buf, 8) ? BitConverter.ToUInt64(_u64Buf, 0) : 0;
    }

    private int ReadIntFast(ProcessMemory mem, ulong addr)
    {
        return mem.ReadBytes(addr, _u32Buf, 4) ? BitConverter.ToInt32(_u32Buf, 0) : 0;
    }

    private float ReadFloatFast(ProcessMemory mem, ulong addr)
    {
        return mem.ReadBytes(addr, _u32Buf, 4) ? BitConverter.ToSingle(_u32Buf, 0) : 0f;
    }

    private byte ReadByteFast(ProcessMemory mem, ulong addr)
    {
        return mem.ReadBytes(addr, _u8Buf, 1) ? _u8Buf[0] : (byte)0;
    }
}
