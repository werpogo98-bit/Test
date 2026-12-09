using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Microsoft.Win32;

/// <summary>
/// Tracks equipped Deadlock active items (slots 1-4), live cooldown timers via runtime Source 2 schema offsets,
/// and player keybinds loaded from Steam/Deadlock local configuration files.
/// </summary>
public sealed class ActiveItemsTracker
{
    public const int ActiveSlotCount = 4;
    public const int AbilitySlotCount = 4;
    private const int AbilitySlotBase = 0; // ESlot_Signature_1..4 = 0..3
    private const int ActiveSlotBase = 4; // ESlot_ActiveItem_1..4 = 4..7
    private const int TotalTrackedSlots = AbilitySlotCount + ActiveSlotCount;
    private const int MaxEntityChunks = 64;
    private const int ChunkSlotCount = 512;
    private const int DefaultStride = 0x70;
    private const ulong OffIdentity = 0x10UL;
    private const ulong OffIdentityDesigner = 0x20UL;
    private const ulong OffOwnerHandle = 0x51CUL;
    private const ulong Steam64Base = 0x0110000100000000UL;

    public struct ActiveItemHudEntry
    {
        public int SlotNumber;
        public bool Equipped;
        public bool OnCooldown;
        public bool Paused;
        public float RemainingSec;
        public int RemainingCharges;
        public string BindKey;
        public int BindVk1;
        public int BindVk2;
    }

    private struct SchemaCandidate
    {
        public ulong FieldAddr;
        public int Offset;
    }

    private struct VecCandidate
    {
        public int CompOffset;
        public int VecOffset;
    }

    private static readonly string[] DefaultBinds = new string[] { "1", "2", "3", "4", "Z", "X", "C", "V" };
    private static readonly int[] CandidateFieldDeltas = new int[] { 0x10, 0x0C, 0x14, 0x18, 0x08 };
    private static readonly int[] GlobalVarsCurTimeOffsets = new int[] { 0x2C, 0x30, 0x34, 0x28, 0x38, 0x3C };

    private static readonly string[] GlobalVarsPatterns = new string[]
    {
        "48 8B 05 ? ? ? ? 48 8B D8 80 78 3D 00 75",
        "48 89 15 ? ? ? ? 48 8D 05 ? ? ? ? 48 85 D2",
        "48 8B 05 ? ? ? ? F3 0F 10 40 2C",
        "48 8B 05 ? ? ? ? F3 0F 10 40 30",
        "48 8B 05 ? ? ? ? F3 0F 10 40 34",
        "48 8B 0D ? ? ? ? F3 0F 10 41 2C",
        "48 8B 0D ? ? ? ? F3 0F 10 41 30",
        "48 8B 0D ? ? ? ? F3 0F 10 41 34",
        "48 8B 05 ? ? ? ? 44 8B 40 34"
    };

    private static readonly byte[][] SchemaNeedles = new byte[][]
    {
        Encoding.ASCII.GetBytes("m_iHealth"),                   // 0
        Encoding.ASCII.GetBytes("m_iTeamNum"),                  // 1
        Encoding.ASCII.GetBytes("m_flCastCompletedTime"),       // 2
        Encoding.ASCII.GetBytes("m_flChannelStartTime"),        // 3
        Encoding.ASCII.GetBytes("m_flCastDelayStartTime"),      // 4
        Encoding.ASCII.GetBytes("m_bIsCoolingDownInternal"),    // 5
        Encoding.ASCII.GetBytes("m_flCooldownStart"),           // 6
        Encoding.ASCII.GetBytes("m_flCooldownEnd"),             // 7
        Encoding.ASCII.GetBytes("m_flStoppedCooldownRemaining"),// 8
        Encoding.ASCII.GetBytes("m_eAbilitySlot"),              // 9
        Encoding.ASCII.GetBytes("m_iRemainingCharges"),         // 10
        Encoding.ASCII.GetBytes("m_flChargeRechargeStart"),     // 11
        Encoding.ASCII.GetBytes("m_flChargeRechargeEnd"),       // 12
        Encoding.ASCII.GetBytes("m_CCitadelAbilityComponent"),  // 13
        Encoding.ASCII.GetBytes("m_vecAbilities"),              // 14
        Encoding.ASCII.GetBytes("m_flSimulationTime")           // 15
    };

    // Schema resolution state
    private ulong _schemaModuleBase;
    private uint _schemaModuleSize;
    private int _schemaResolveState; // 0 = idle, 1 = running, 2 = complete
    private volatile bool _hasAbilitySchema;

    private int _offCoolingDown = -1;
    private int _offCooldownStart = -1;
    private int _offCooldownEnd = -1;
    private int _offStoppedCooldown = -1;
    private int _offAbilitySlot = -1;
    private int _offRemainingCharges = -1;
    private int _offChargeStart = -1;
    private int _offChargeEnd = -1;
    private int _offCastCompleted = -1;
    private int _offSimTime = -1;

    private VecCandidate[] _vecCandidates = new VecCandidate[0];
    private ulong[] _gvCandidateRvas = new ulong[0];

    // Locked vector layout for m_CCitadelAbilityComponent -> m_vecAbilities
    private bool _vecLayoutLocked;
    private int _lockedCompOff;
    private int _lockedVecOff;
    private bool _lockedCompIsPtr;
    private int _lockedVecSizeOff;
    private int _lockedVecDataOff;

    // Locked GlobalVars pointer & curtime offset
    private bool _gvLocked;
    private ulong _lockedGvRva;
    private int _lockedGvCurTimeOff;
    private float _gvProbePrevVal;
    private DateTime _gvProbePrevUtc = DateTime.MinValue;
    private ulong _gvProbeRva;
    private int _gvProbeOff;

    // Smoothed clock state
    private float _clockAnchorGame;
    private DateTime _clockAnchorUtc = DateTime.MinValue;
    private float _lastSimTimeSeen;
    private float _lastMaxEventTime;

    // Entity caches & slot state
    private ulong _lastLocalPawn;
    private readonly ulong[] _slotEntities = new ulong[TotalTrackedSlots];
    private readonly bool[] _edgeActive = new bool[TotalTrackedSlots];
    private readonly float[] _edgeCdStart = new float[TotalTrackedSlots];
    private readonly float[] _edgeCdEnd = new float[TotalTrackedSlots];
    private readonly DateTime[] _edgeStartUtc = new DateTime[TotalTrackedSlots];
    private readonly float[] _prevCdStart = new float[TotalTrackedSlots];
    private readonly bool[] _prevCoolingDown = new bool[TotalTrackedSlots];

    private DateTime _lastDiscoveryUtc = DateTime.MinValue;
    private DateTime _lastFallbackScanUtc = DateTime.MinValue;
    private DateTime _lastPollUtc = DateTime.MinValue;
    private DateTime _lastChunksReadUtc = DateTime.MinValue;

    private readonly ulong[] _chunks = new ulong[MaxEntityChunks];
    private readonly byte[] _ptrTableBuf = new byte[MaxEntityChunks * 8];
    private readonly byte[] _handleVecBuf = new byte[64 * 4];
    private byte[] _abilReadBuf = new byte[256];
    private byte[] _fallbackChunkBuf;
    private readonly byte[] _u32Buf = new byte[4];
    private readonly byte[] _vecHeaderBuf = new byte[24];
    private readonly HashSet<ulong> _seenEntities = new HashSet<ulong>();

    // Keybinds state
    private readonly string[] _binds = new string[] { "1", "2", "3", "4", "Z", "X", "C", "V" };
    private readonly int[] _bindVk1 = new int[] { (int)'1', (int)'2', (int)'3', (int)'4', (int)'Z', (int)'X', (int)'C', (int)'V' };
    private readonly int[] _bindVk2 = new int[TotalTrackedSlots];
    private int _meleeVk1 = (int)'Q';
    private int _meleeVk2 = 0;
    private ulong _lastBindSteamId;
    private DateTime _lastBindCheckUtc = DateTime.MinValue;
    private string _resolvedPersonalLstPath;
    private string _resolvedUserKeysPath;
    private DateTime _lastPersonalWriteUtc = DateTime.MinValue;
    private DateTime _lastUserKeysWriteUtc = DateTime.MinValue;

    private readonly ActiveItemHudEntry[] _entries = new ActiveItemHudEntry[TotalTrackedSlots];

    public int MeleeVk1 { get { return Thread.VolatileRead(ref _meleeVk1); } }
    public int MeleeVk2 { get { return Thread.VolatileRead(ref _meleeVk2); } }

    public ActiveItemsTracker()
    {
        for (int i = 0; i < TotalTrackedSlots; i++)
        {
            _entries[i].SlotNumber = SlotDisplayNumber(i);
            _entries[i].BindKey = DefaultBinds[i];
            _entries[i].BindVk1 = _bindVk1[i];
            _entries[i].BindVk2 = 0;
            _entries[i].RemainingCharges = -1;
        }
    }

    private static int SlotDisplayNumber(int slotIndex)
    {
        return (slotIndex < ActiveSlotBase) ? (slotIndex + 1) : (slotIndex - ActiveSlotBase + 1);
    }

    /// <summary>
    /// Clears cached entity pointers, schema state, and cooldown clocks when detaching or switching maps.
    /// </summary>
    public void Reset(bool clearSchema)
    {
        ClearSlots();
        _clockAnchorGame = 0f;
        _clockAnchorUtc = DateTime.MinValue;
        _lastSimTimeSeen = 0f;
        _lastMaxEventTime = 0f;
        _lastDiscoveryUtc = DateTime.MinValue;
        _lastFallbackScanUtc = DateTime.MinValue;
        _lastPollUtc = DateTime.MinValue;
        _lastChunksReadUtc = DateTime.MinValue;
        _lastLocalPawn = 0;

        if (clearSchema)
        {
            _schemaModuleBase = 0;
            _schemaModuleSize = 0;
            Interlocked.Exchange(ref _schemaResolveState, 0);
            _hasAbilitySchema = false;
            _vecLayoutLocked = false;
            _vecCandidates = new VecCandidate[0];
            _gvCandidateRvas = new ulong[0];
            _gvLocked = false;
            _lockedGvRva = 0;
            _lockedGvCurTimeOff = 0;
            _gvProbeRva = 0;
            _gvProbeOff = 0;
            _gvProbePrevUtc = DateTime.MinValue;
        }
    }

    private void ClearSlots()
    {
        for (int i = 0; i < TotalTrackedSlots; i++)
        {
            _slotEntities[i] = 0;
            _edgeActive[i] = false;
            _edgeCdStart[i] = 0f;
            _edgeCdEnd[i] = 0f;
            _edgeStartUtc[i] = DateTime.MinValue;
            _prevCdStart[i] = 0f;
            _prevCoolingDown[i] = false;
            _entries[i].SlotNumber = SlotDisplayNumber(i);
            _entries[i].Equipped = false;
            _entries[i].OnCooldown = false;
            _entries[i].Paused = false;
            _entries[i].RemainingSec = 0f;
            _entries[i].RemainingCharges = -1;
        }
    }

    /// <summary>
    /// Copies the latest 4 active item HUD rows into a caller-owned array.
    /// </summary>
    public ActiveItemHudEntry[] CopySnapshot()
    {
        ActiveItemHudEntry[] copy = new ActiveItemHudEntry[ActiveSlotCount];
        Array.Copy(_entries, ActiveSlotBase, copy, 0, ActiveSlotCount);
        return copy;
    }

    /// <summary>
    /// Copies the latest 4 hero ability HUD rows into a caller-owned array.
    /// </summary>
    public ActiveItemHudEntry[] CopyAbilitiesSnapshot()
    {
        ActiveItemHudEntry[] copy = new ActiveItemHudEntry[AbilitySlotCount];
        Array.Copy(_entries, AbilitySlotBase, copy, 0, AbilitySlotCount);
        return copy;
    }

    /// <summary>
    /// Normalizes left/right modifier virtual keys into their generic VK codes for comparison.
    /// </summary>
    public static int NormalizeVk(int vk)
    {
        if (vk == 0xA0 || vk == 0xA1) return 0x10;
        if (vk == 0xA2 || vk == 0xA3) return 0x11;
        if (vk == 0xA4 || vk == 0xA5) return 0x12;
        return vk;
    }

    /// <summary>
    /// Finds the first configured key bound to an equipped active item slot that is not on cooldown.
    /// </summary>
    public int FindFirstReadyBoundKey(IList<int> configuredVks, out int matchedSlotNumber)
    {
        return FindFirstReadyKeyInRange(configuredVks, ActiveSlotBase, ActiveSlotCount, out matchedSlotNumber);
    }

    /// <summary>
    /// Finds the first configured key bound to a hero ability slot that is not on cooldown.
    /// </summary>
    public int FindFirstReadyAbilityKey(IList<int> configuredVks, out int matchedSlotNumber)
    {
        return FindFirstReadyKeyInRange(configuredVks, AbilitySlotBase, AbilitySlotCount, out matchedSlotNumber);
    }

    private int FindFirstReadyKeyInRange(IList<int> configuredVks, int startSlot, int count, out int matchedSlotNumber)
    {
        matchedSlotNumber = 0;
        if (configuredVks == null || configuredVks.Count == 0)
            return 0;

        int endSlot = Math.Min(TotalTrackedSlots, startSlot + count);
        for (int i = 0; i < configuredVks.Count; i++)
        {
            int vk = configuredVks[i];
            if (vk < 1 || vk > 254)
                continue;

            int norm = NormalizeVk(vk);
            for (int s = startSlot; s < endSlot; s++)
            {
                ActiveItemHudEntry entry = _entries[s];
                if (!entry.Equipped || entry.OnCooldown)
                    continue;

                if ((entry.BindVk1 != 0 && entry.BindVk1 == norm) ||
                    (entry.BindVk2 != 0 && entry.BindVk2 == norm))
                {
                    matchedSlotNumber = entry.SlotNumber;
                    return vk;
                }
            }
        }

        return 0;
    }

    /// <summary>
    /// Updates keybinds, equipped active items, hero abilities, and cooldown timers.
    /// </summary>
    public void Update(
        ProcessMemory mem,
        ulong moduleBase,
        uint moduleSize,
        ulong chunkArray,
        ulong localPawn,
        ulong localSteamId,
        DateTime nowUtc,
        bool forcePoll = false)
    {
        RefreshKeybindsIfNeeded(localSteamId, nowUtc);
        for (int s = 0; s < TotalTrackedSlots; s++)
        {
            _entries[s].BindKey = _binds[s];
            _entries[s].BindVk1 = _bindVk1[s];
            _entries[s].BindVk2 = _bindVk2[s];
        }

        if (mem == null || !mem.IsOpen || moduleBase == 0 || moduleSize == 0)
        {
            Reset(true);
            return;
        }

        if (_schemaModuleBase != moduleBase || _schemaModuleSize != moduleSize)
        {
            Reset(true);
            _schemaModuleBase = moduleBase;
            _schemaModuleSize = moduleSize;
        }

        EnsureSchemaResolvedAsync(mem, moduleBase, moduleSize);

        if (!ProcessMemory.IsValidUserAddress(localPawn) || !ProcessMemory.IsValidUserAddress(chunkArray))
        {
            if (_lastLocalPawn != 0)
            {
                _lastLocalPawn = 0;
                ClearSlots();
                _clockAnchorUtc = DateTime.MinValue;
                _lastSimTimeSeen = 0f;
            }
            return;
        }

        if (_lastLocalPawn != localPawn)
        {
            _lastLocalPawn = localPawn;
            ClearSlots();
            _clockAnchorUtc = DateTime.MinValue;
            _lastSimTimeSeen = 0f;
            _lastDiscoveryUtc = DateTime.MinValue;
            _lastFallbackScanUtc = DateTime.MinValue;
        }

        if (!_hasAbilitySchema || _offAbilitySlot < 0 || _offCooldownEnd < 0 || _offCoolingDown < 0)
            return;

        if (!forcePoll && _lastPollUtc != DateTime.MinValue && (nowUtc - _lastPollUtc).TotalMilliseconds < 33.0)
            return;
        _lastPollUtc = nowUtc;

        float simTime = ReadSimulationTime(mem, localPawn);
        float gvCurtime;
        bool hasGv = TryReadGlobalVarsCurtime(mem, moduleBase, simTime, nowUtc, out gvCurtime);

        if (_lastChunksReadUtc == DateTime.MinValue || (nowUtc - _lastChunksReadUtc).TotalMilliseconds >= 220.0)
            RefreshChunkPointers(mem, chunkArray, nowUtc);

        bool needDiscovery = _lastDiscoveryUtc == DateTime.MinValue || (nowUtc - _lastDiscoveryUtc).TotalMilliseconds >= 220.0;
        if (!needDiscovery)
        {
            for (int i = 0; i < TotalTrackedSlots; i++)
            {
                if (_slotEntities[i] != 0 && !VerifySlotEntity(mem, chunkArray, localPawn, _slotEntities[i], i))
                {
                    _slotEntities[i] = 0;
                    needDiscovery = true;
                }
            }
        }

        if (needDiscovery)
        {
            _lastDiscoveryUtc = nowUtc;
            DiscoverActiveItemSlots(mem, chunkArray, localPawn, nowUtc);
        }

        int winStart = Math.Min(_offCoolingDown, Math.Min(_offCooldownStart, Math.Min(_offCooldownEnd, _offAbilitySlot)));
        if (_offStoppedCooldown >= 0) winStart = Math.Min(winStart, _offStoppedCooldown);
        if (_offRemainingCharges >= 0) winStart = Math.Min(winStart, _offRemainingCharges);
        if (_offChargeStart >= 0) winStart = Math.Min(winStart, _offChargeStart);
        if (_offChargeEnd >= 0) winStart = Math.Min(winStart, _offChargeEnd);
        if (_offCastCompleted >= 0) winStart = Math.Min(winStart, _offCastCompleted);

        int winEnd = Math.Max(_offCoolingDown + 1, Math.Max(_offCooldownStart + 4, Math.Max(_offCooldownEnd + 4, _offAbilitySlot + 2)));
        if (_offStoppedCooldown >= 0) winEnd = Math.Max(winEnd, _offStoppedCooldown + 4);
        if (_offRemainingCharges >= 0) winEnd = Math.Max(winEnd, _offRemainingCharges + 4);
        if (_offChargeStart >= 0) winEnd = Math.Max(winEnd, _offChargeStart + 4);
        if (_offChargeEnd >= 0) winEnd = Math.Max(winEnd, _offChargeEnd + 4);
        if (_offCastCompleted >= 0) winEnd = Math.Max(winEnd, _offCastCompleted + 4);

        int winSize = winEnd - winStart;
        if (winSize <= 0 || winSize > 512)
            return;
        if (_abilReadBuf.Length < winSize)
            _abilReadBuf = new byte[winSize];

        float maxHintTime = 0f;
        bool[] readOk = new bool[TotalTrackedSlots];
        bool[] cooling = new bool[TotalTrackedSlots];
        float[] cdStart = new float[TotalTrackedSlots];
        float[] cdEnd = new float[TotalTrackedSlots];
        float[] stoppedRem = new float[TotalTrackedSlots];
        int[] charges = new int[TotalTrackedSlots];
        float[] chgStart = new float[TotalTrackedSlots];
        float[] chgEnd = new float[TotalTrackedSlots];

        for (int s = 0; s < TotalTrackedSlots; s++)
        {
            ulong ent = _slotEntities[s];
            if (!ProcessMemory.IsValidUserAddress(ent))
                continue;

            if (!mem.ReadBytes(ent + (ulong)winStart, _abilReadBuf, winSize))
                continue;

            ushort rawSlot = BitConverter.ToUInt16(_abilReadBuf, _offAbilitySlot - winStart);
            if (rawSlot != (ushort)s)
            {
                _slotEntities[s] = 0;
                continue;
            }

            readOk[s] = true;
            cooling[s] = _abilReadBuf[_offCoolingDown - winStart] != 0;
            cdStart[s] = SanitizeGameTime(BitConverter.ToSingle(_abilReadBuf, _offCooldownStart - winStart));
            cdEnd[s] = SanitizeGameTime(BitConverter.ToSingle(_abilReadBuf, _offCooldownEnd - winStart));
            stoppedRem[s] = (_offStoppedCooldown >= 0)
                ? BitConverter.ToSingle(_abilReadBuf, _offStoppedCooldown - winStart)
                : 0f;
            if (float.IsNaN(stoppedRem[s]) || float.IsInfinity(stoppedRem[s]) || stoppedRem[s] < 0f || stoppedRem[s] > 3600f)
                stoppedRem[s] = 0f;

            charges[s] = (_offRemainingCharges >= 0)
                ? BitConverter.ToInt32(_abilReadBuf, _offRemainingCharges - winStart)
                : -1;
            chgStart[s] = (_offChargeStart >= 0)
                ? SanitizeGameTime(BitConverter.ToSingle(_abilReadBuf, _offChargeStart - winStart))
                : 0f;
            chgEnd[s] = (_offChargeEnd >= 0)
                ? SanitizeGameTime(BitConverter.ToSingle(_abilReadBuf, _offChargeEnd - winStart))
                : 0f;

            float castComp = (_offCastCompleted >= 0)
                ? SanitizeGameTime(BitConverter.ToSingle(_abilReadBuf, _offCastCompleted - winStart))
                : 0f;

            bool startedNewCooldown = cdStart[s] > 1f && cdEnd[s] > cdStart[s] &&
                (!_prevCoolingDown[s] && cooling[s] || Math.Abs(cdStart[s] - _prevCdStart[s]) > 0.02f);

            if (cooling[s] && startedNewCooldown)
            {
                _edgeActive[s] = true;
                _edgeCdStart[s] = cdStart[s];
                _edgeCdEnd[s] = cdEnd[s];
                _edgeStartUtc[s] = nowUtc;
            }
            else if (!cooling[s])
            {
                _edgeActive[s] = false;
            }

            _prevCoolingDown[s] = cooling[s];
            _prevCdStart[s] = cdStart[s];

            if (cdStart[s] > maxHintTime) maxHintTime = cdStart[s];
            if (chgStart[s] > maxHintTime) maxHintTime = chgStart[s];
            if (castComp > maxHintTime) maxHintTime = castComp;
        }

        float gameNow = UpdateAndEstimateGameTime(nowUtc, simTime, hasGv ? gvCurtime : 0f, hasGv, maxHintTime);

        for (int s = 0; s < TotalTrackedSlots; s++)
        {
            _entries[s].SlotNumber = SlotDisplayNumber(s);
            _entries[s].BindKey = _binds[s];
            _entries[s].BindVk1 = _bindVk1[s];
            _entries[s].BindVk2 = _bindVk2[s];

            if (!readOk[s])
            {
                _entries[s].Equipped = false;
                _entries[s].OnCooldown = false;
                _entries[s].Paused = false;
                _entries[s].RemainingSec = 0f;
                _entries[s].RemainingCharges = -1;
                continue;
            }

            _entries[s].Equipped = true;
            _entries[s].RemainingCharges = (charges[s] >= 0 && charges[s] <= 20) ? charges[s] : -1;

            float remaining = 0f;
            bool paused = false;
            bool onCd = false;

            if (stoppedRem[s] > 0.02f)
            {
                remaining = stoppedRem[s];
                paused = true;
                onCd = true;
            }
            else if (cooling[s])
            {
                onCd = true;
                if (hasGv && cdEnd[s] > 1f)
                {
                    remaining = cdEnd[s] - gvCurtime;
                }
                else if (gameNow > 1f && cdEnd[s] > 1f)
                {
                    remaining = cdEnd[s] - gameNow;
                }
                else if (_edgeActive[s] && _edgeCdEnd[s] > _edgeCdStart[s])
                {
                    remaining = (_edgeCdEnd[s] - _edgeCdStart[s]) - (float)(nowUtc - _edgeStartUtc[s]).TotalSeconds;
                }

                if (remaining < 0f) remaining = 0f;
                if (remaining > 600f) remaining = 0f;
            }
            else if (charges[s] == 0 && chgEnd[s] > chgStart[s] && gameNow > 1f)
            {
                float chgRem = chgEnd[s] - gameNow;
                if (chgRem > 0.05f && chgRem < 600f)
                {
                    remaining = chgRem;
                    onCd = true;
                }
            }

            _entries[s].OnCooldown = onCd;
            _entries[s].Paused = paused;
            _entries[s].RemainingSec = remaining;
        }
    }

    private float ReadSimulationTime(ProcessMemory mem, ulong localPawn)
    {
        if (_offSimTime <= 0)
            return 0f;
        float val = mem.ReadFloat(localPawn + (ulong)_offSimTime);
        return SanitizeGameTime(val);
    }

    private bool TryReadGlobalVarsCurtime(
        ProcessMemory mem,
        ulong moduleBase,
        float simTime,
        DateTime nowUtc,
        out float curtime)
    {
        curtime = 0f;
        if (_gvLocked && _lockedGvRva != 0)
        {
            ulong gvPtr = mem.ReadPtr(moduleBase + _lockedGvRva);
            if (ProcessMemory.IsValidUserAddress(gvPtr))
            {
                float v = SanitizeGameTime(mem.ReadFloat(gvPtr + (ulong)_lockedGvCurTimeOff));
                if (v > 1f && (simTime <= 1f || Math.Abs(v - simTime) < 10f))
                {
                    curtime = v;
                    return true;
                }
            }
            _gvLocked = false;
            _lockedGvRva = 0;
            _gvProbeRva = 0;
        }

        if (_gvCandidateRvas == null || _gvCandidateRvas.Length == 0 || simTime <= 1f)
            return false;

        if (_gvProbeRva != 0)
        {
            ulong gvPtr = mem.ReadPtr(moduleBase + _gvProbeRva);
            if (ProcessMemory.IsValidUserAddress(gvPtr))
            {
                float v = SanitizeGameTime(mem.ReadFloat(gvPtr + (ulong)_gvProbeOff));
                double realDt = (nowUtc - _gvProbePrevUtc).TotalSeconds;
                float gameDt = v - _gvProbePrevVal;
                if (realDt >= 0.08 && realDt <= 2.0 && v > 1f && Math.Abs(v - simTime) < 3.0f &&
                    gameDt > 0.01f && Math.Abs(gameDt - (float)realDt) < Math.Max(0.20f, (float)realDt * 0.6f))
                {
                    _gvLocked = true;
                    _lockedGvRva = _gvProbeRva;
                    _lockedGvCurTimeOff = _gvProbeOff;
                    curtime = v;
                    return true;
                }
            }
            _gvProbeRva = 0;
        }

        for (int i = 0; i < _gvCandidateRvas.Length; i++)
        {
            ulong rva = _gvCandidateRvas[i];
            ulong gvPtr = mem.ReadPtr(moduleBase + rva);
            if (!ProcessMemory.IsValidUserAddress(gvPtr))
                continue;

            for (int k = 0; k < GlobalVarsCurTimeOffsets.Length; k++)
            {
                int off = GlobalVarsCurTimeOffsets[k];
                float v = SanitizeGameTime(mem.ReadFloat(gvPtr + (ulong)off));
                if (v > 1f && Math.Abs(v - simTime) < 2.5f)
                {
                    _gvProbeRva = rva;
                    _gvProbeOff = off;
                    _gvProbePrevVal = v;
                    _gvProbePrevUtc = nowUtc;
                    return false;
                }
            }
        }

        return false;
    }

    private float UpdateAndEstimateGameTime(DateTime nowUtc, float simTime, float gvCurtime, bool hasGv, float maxEventTime)
    {
        if (hasGv && gvCurtime > 1f)
        {
            _clockAnchorGame = gvCurtime;
            _clockAnchorUtc = nowUtc;
            if (simTime > _lastSimTimeSeen) _lastSimTimeSeen = simTime;
            if (maxEventTime > _lastMaxEventTime) _lastMaxEventTime = maxEventTime;
            return gvCurtime;
        }

        if (simTime > 1f && (_clockAnchorUtc == DateTime.MinValue || Math.Abs(simTime - _lastSimTimeSeen) > 0.001f))
        {
            _lastSimTimeSeen = simTime;
            _clockAnchorGame = simTime;
            _clockAnchorUtc = nowUtc;
        }

        if (maxEventTime > 1f && maxEventTime > _lastMaxEventTime)
        {
            _lastMaxEventTime = maxEventTime;
            if (_clockAnchorUtc == DateTime.MinValue || maxEventTime > EstimateFromAnchor(nowUtc) + 0.02f)
            {
                _clockAnchorGame = maxEventTime;
                _clockAnchorUtc = nowUtc;
            }
        }

        if (_clockAnchorUtc == DateTime.MinValue)
            return 0f;

        return EstimateFromAnchor(nowUtc);
    }

    private float EstimateFromAnchor(DateTime nowUtc)
    {
        if (_clockAnchorUtc == DateTime.MinValue)
            return 0f;
        double dt = (nowUtc - _clockAnchorUtc).TotalSeconds;
        if (dt < 0.0) dt = 0.0;
        if (dt > 120.0) dt = 120.0;
        return _clockAnchorGame + (float)dt;
    }

    private static float SanitizeGameTime(float v)
    {
        if (float.IsNaN(v) || float.IsInfinity(v) || v < 0f || v > 1000000f)
            return 0f;
        return v;
    }

    private void RefreshChunkPointers(ProcessMemory mem, ulong chunkArray, DateTime nowUtc)
    {
        _lastChunksReadUtc = nowUtc;
        if (mem.ReadBytes(chunkArray, _ptrTableBuf, _ptrTableBuf.Length))
        {
            for (int c = 0; c < MaxEntityChunks; c++)
                _chunks[c] = BitConverter.ToUInt64(_ptrTableBuf, c * 8);
        }
        else
        {
            for (int c = 0; c < MaxEntityChunks; c++)
                _chunks[c] = mem.ReadPtr(chunkArray + (ulong)(c * 8));
        }
    }

    private ulong EntityAtCachedChunk(ProcessMemory mem, int idx, int stride)
    {
        if (idx < 0 || idx >= MaxEntityChunks * ChunkSlotCount)
            return 0;
        int chunkIdx = idx >> 9;
        int slotIdx = idx & 511;
        ulong chunk = _chunks[chunkIdx];
        if (!ProcessMemory.IsValidUserAddress(chunk))
            return 0;
        return mem.ReadPtr(chunk + (ulong)(slotIdx * stride));
    }

    private bool VerifySlotEntity(ProcessMemory mem, ulong chunkArray, ulong localPawn, ulong entity, int slotIndex)
    {
        if (!ProcessMemory.IsValidUserAddress(entity))
            return false;

        int stride = Offsets.Stride;
        if (stride <= 0 || stride > 0x1000) stride = DefaultStride;

        if (!mem.ReadBytes(entity + OffOwnerHandle, _u32Buf, 4))
            return false;
        int ownerHandle = BitConverter.ToInt32(_u32Buf, 0);
        if (ownerHandle == 0 || ownerHandle == -1)
            return false;

        ulong owner = EntityAtCachedChunk(mem, ownerHandle & 0x7FFF, stride);
        if (owner != localPawn)
            return false;

        if (!mem.ReadBytes(entity + (ulong)_offAbilitySlot, _u32Buf, 2))
            return false;
        ushort slot = BitConverter.ToUInt16(_u32Buf, 0);
        return slot == (ushort)slotIndex;
    }

    private void DiscoverActiveItemSlots(ProcessMemory mem, ulong chunkArray, ulong localPawn, DateTime nowUtc)
    {
        int stride = Offsets.Stride;
        if (stride <= 0 || stride > 0x1000) stride = DefaultStride;

        ulong[] found = new ulong[TotalTrackedSlots];
        if (TryCollectFromAbilityVector(mem, localPawn, stride, found))
        {
            for (int i = 0; i < TotalTrackedSlots; i++)
                _slotEntities[i] = found[i];
            return;
        }

        if (_lastFallbackScanUtc != DateTime.MinValue && (nowUtc - _lastFallbackScanUtc).TotalMilliseconds < 500.0)
            return;
        _lastFallbackScanUtc = nowUtc;

        ScanEntityChunksForActiveItems(mem, chunkArray, localPawn, stride, found);
        for (int i = 0; i < TotalTrackedSlots; i++)
            _slotEntities[i] = found[i];
    }

    private bool TryCollectFromAbilityVector(ProcessMemory mem, ulong localPawn, int stride, ulong[] outSlots)
    {
        if (_vecLayoutLocked)
        {
            if (ReadAbilityVectorIntoSlots(
                    mem,
                    localPawn,
                    stride,
                    _lockedCompOff,
                    _lockedVecOff,
                    _lockedCompIsPtr,
                    _lockedVecSizeOff,
                    _lockedVecDataOff,
                    outSlots))
            {
                return true;
            }
            _vecLayoutLocked = false;
        }

        if (_vecCandidates == null || _vecCandidates.Length == 0)
            return false;

        for (int i = 0; i < _vecCandidates.Length; i++)
        {
            VecCandidate vc = _vecCandidates[i];
            for (int ptrMode = 0; ptrMode < 2; ptrMode++)
            {
                bool compIsPtr = ptrMode == 1;
                for (int layout = 0; layout < 2; layout++)
                {
                    int sizeOff = (layout == 0) ? 0 : 8;
                    int dataOff = (layout == 0) ? 8 : 16;
                    Array.Clear(outSlots, 0, outSlots.Length);
                    if (ReadAbilityVectorIntoSlots(mem, localPawn, stride, vc.CompOffset, vc.VecOffset, compIsPtr, sizeOff, dataOff, outSlots))
                    {
                        _vecLayoutLocked = true;
                        _lockedCompOff = vc.CompOffset;
                        _lockedVecOff = vc.VecOffset;
                        _lockedCompIsPtr = compIsPtr;
                        _lockedVecSizeOff = sizeOff;
                        _lockedVecDataOff = dataOff;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private bool ReadAbilityVectorIntoSlots(
        ProcessMemory mem,
        ulong localPawn,
        int stride,
        int compOff,
        int vecOff,
        bool compIsPtr,
        int sizeOff,
        int dataOff,
        ulong[] outSlots)
    {
        ulong compBase = compIsPtr
            ? mem.ReadPtr(localPawn + (ulong)compOff)
            : (localPawn + (ulong)compOff);
        if (!ProcessMemory.IsValidUserAddress(compBase))
            return false;

        if (!mem.ReadBytes(compBase + (ulong)vecOff, _vecHeaderBuf, 24))
            return false;

        int count = BitConverter.ToInt32(_vecHeaderBuf, sizeOff);
        if (count < 1 || count > 64)
            return false;

        ulong dataPtr = BitConverter.ToUInt64(_vecHeaderBuf, dataOff);
        if (!ProcessMemory.IsValidUserAddress(dataPtr))
            return false;

        int readBytes = count * 4;
        if (!mem.ReadBytes(dataPtr, _handleVecBuf, readBytes))
            return false;

        int ownedVerified = 0;
        for (int i = 0; i < count; i++)
        {
            int handle = BitConverter.ToInt32(_handleVecBuf, i * 4);
            if (handle == 0 || handle == -1) continue;

            ulong ent = EntityAtCachedChunk(mem, handle & 0x7FFF, stride);
            if (!ProcessMemory.IsValidUserAddress(ent)) continue;

            if (!mem.ReadBytes(ent + OffOwnerHandle, _u32Buf, 4)) continue;
            int ownerHandle = BitConverter.ToInt32(_u32Buf, 0);
            if (ownerHandle == 0 || ownerHandle == -1) continue;
            if (EntityAtCachedChunk(mem, ownerHandle & 0x7FFF, stride) != localPawn) continue;

            ownedVerified++;
            if (!mem.ReadBytes(ent + (ulong)_offAbilitySlot, _u32Buf, 2)) continue;
            ushort slot = BitConverter.ToUInt16(_u32Buf, 0);
            if (slot < TotalTrackedSlots)
                outSlots[slot] = ent;
        }

        return ownedVerified >= 1;
    }

    private void ScanEntityChunksForActiveItems(ProcessMemory mem, ulong chunkArray, ulong localPawn, int stride, ulong[] outSlots)
    {
        int chunkBytes = ChunkSlotCount * stride;
        if (_fallbackChunkBuf == null || _fallbackChunkBuf.Length != chunkBytes)
            _fallbackChunkBuf = new byte[chunkBytes];

        _seenEntities.Clear();
        for (int c = 0; c < MaxEntityChunks; c++)
        {
            ulong chunk = _chunks[c];
            if (!ProcessMemory.IsValidUserAddress(chunk)) continue;
            if (!Offsets.ReadChunkBytesSafe(mem, chunk, _fallbackChunkBuf, chunkBytes)) continue;

            for (int slot = 0; slot < ChunkSlotCount; slot++)
            {
                ulong entity = BitConverter.ToUInt64(_fallbackChunkBuf, slot * stride);
                if (!ProcessMemory.IsValidUserAddress(entity) || !_seenEntities.Add(entity))
                    continue;

                if (!mem.ReadBytes(entity + OffOwnerHandle, _u32Buf, 4)) continue;
                int ownerHandle = BitConverter.ToInt32(_u32Buf, 0);
                if (ownerHandle == 0 || ownerHandle == -1) continue;
                if (EntityAtCachedChunk(mem, ownerHandle & 0x7FFF, stride) != localPawn) continue;

                ulong identity = mem.ReadPtr(entity + OffIdentity);
                if (!ProcessMemory.IsValidUserAddress(identity)) continue;
                ulong designerPtr = mem.ReadPtr(identity + OffIdentityDesigner);
                if (!ProcessMemory.IsValidUserAddress(designerPtr)) continue;

                if (!mem.ReadBytes(entity + (ulong)_offAbilitySlot, _u32Buf, 2)) continue;
                ushort abilSlot = BitConverter.ToUInt16(_u32Buf, 0);
                if (abilSlot < TotalTrackedSlots)
                    outSlots[abilSlot] = entity;
            }
        }
    }

    private void EnsureSchemaResolvedAsync(ProcessMemory mem, ulong moduleBase, uint moduleSize)
    {
        if (Interlocked.CompareExchange(ref _schemaResolveState, 1, 0) != 0)
            return;

        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                ResolveSchemaWorker(mem, moduleBase, moduleSize);
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _schemaResolveState, 2);
            }
        });
    }

    private void ResolveSchemaWorker(ProcessMemory mem, ulong moduleBase, uint moduleSize)
    {
        List<ProcessMemory.CodeRegion> regions = mem.GetReadableDataRegions(moduleBase, moduleSize);
        if (regions == null || regions.Count == 0)
            return;

        int needleCount = SchemaNeedles.Length;
        List<ulong>[] stringHits = new List<ulong>[needleCount];
        Dictionary<ulong, int> strAddrToIdx = new Dictionary<ulong, int>(256);
        int maxNeedleLen = 0;
        for (int i = 0; i < needleCount; i++)
        {
            stringHits[i] = new List<ulong>(8);
            if (SchemaNeedles[i].Length > maxNeedleLen)
                maxNeedleLen = SchemaNeedles[i].Length;
        }

        const int ChunkSize = 0x100000;
        int overlap = maxNeedleLen + 2;
        byte[] buf = new byte[ChunkSize + overlap];

        // Pass 1: find exact null-terminated schema field strings.
        for (int r = 0; r < regions.Count; r++)
        {
            ProcessMemory.CodeRegion reg = regions[r];
            ulong cursor = reg.Start;
            ulong end = reg.Start + reg.Size;
            while (cursor < end)
            {
                int toRead = (int)Math.Min((ulong)(ChunkSize + overlap), end - cursor);
                if (mem.ReadBytes(cursor, buf, toRead))
                {
                    int limit = Math.Min(ChunkSize, toRead);
                    ScanChunkForExactStrings(buf, toRead, limit, cursor, SchemaNeedles, stringHits);
                }
                cursor += (ulong)ChunkSize;
            }
        }

        for (int i = 0; i < needleCount; i++)
        {
            for (int h = 0; h < stringHits[i].Count; h++)
                strAddrToIdx[stringHits[i][h]] = i;
        }

        if (strAddrToIdx.Count == 0)
            return;

        // Pass 2: locate SchemaFieldData_t entries referencing those strings.
        Dictionary<ulong, int>[] entryAddrByNeedle = new Dictionary<ulong, int>[needleCount];
        for (int i = 0; i < needleCount; i++)
            entryAddrByNeedle[i] = new Dictionary<ulong, int>(16);

        byte[] deltaWindow = new byte[32];
        int[] deltaVotes = new int[CandidateFieldDeltas.Length];

        for (int r = 0; r < regions.Count; r++)
        {
            ProcessMemory.CodeRegion reg = regions[r];
            ulong cursor = reg.Start;
            ulong end = reg.Start + reg.Size;
            while (cursor < end)
            {
                int toRead = (int)Math.Min((ulong)ChunkSize, end - cursor);
                if (mem.ReadBytes(cursor, buf, toRead))
                {
                    int limit = toRead - 8;
                    for (int pos = 0; pos <= limit; pos += 8)
                    {
                        ulong ptr = BitConverter.ToUInt64(buf, pos);
                        int nIdx;
                        if (!strAddrToIdx.TryGetValue(ptr, out nIdx))
                            continue;

                        ulong fieldAddr = cursor + (ulong)pos;
                        if (entryAddrByNeedle[nIdx].ContainsKey(fieldAddr))
                            continue;

                        if (pos + 32 <= toRead)
                        {
                            entryAddrByNeedle[nIdx][fieldAddr] = -1;
                        }
                        else if (mem.ReadBytes(fieldAddr, deltaWindow, 32))
                        {
                            entryAddrByNeedle[nIdx][fieldAddr] = -1;
                        }
                        else
                        {
                            continue;
                        }

                        if (nIdx == 0 || nIdx == 1)
                        {
                            int expected = (nIdx == 0) ? Offsets.Health : Offsets.TeamNum;
                            for (int d = 0; d < CandidateFieldDeltas.Length; d++)
                            {
                                int off = (pos + CandidateFieldDeltas[d] + 4 <= toRead)
                                    ? BitConverter.ToInt32(buf, pos + CandidateFieldDeltas[d])
                                    : mem.ReadInt(fieldAddr + (ulong)CandidateFieldDeltas[d]);
                                if (off == expected)
                                    deltaVotes[d]++;
                            }
                        }
                    }
                }
                cursor += (ulong)ChunkSize;
            }
        }

        int bestDelta = 0x10;
        int bestVotes = 0;
        for (int d = 0; d < CandidateFieldDeltas.Length; d++)
        {
            if (deltaVotes[d] > bestVotes)
            {
                bestVotes = deltaVotes[d];
                bestDelta = CandidateFieldDeltas[d];
            }
        }

        List<SchemaCandidate>[] candidates = new List<SchemaCandidate>[needleCount];
        for (int i = 0; i < needleCount; i++)
        {
            candidates[i] = new List<SchemaCandidate>(entryAddrByNeedle[i].Count);
            foreach (KeyValuePair<ulong, int> kv in entryAddrByNeedle[i])
            {
                int off = mem.ReadInt(kv.Key + (ulong)bestDelta);
                if (off > 0 && off < 0x8000)
                {
                    SchemaCandidate sc;
                    sc.FieldAddr = kv.Key;
                    sc.Offset = off;
                    candidates[i].Add(sc);
                }
            }
        }

        // Resolve C_CitadelBaseAbility via 3-field consecutive timestamp anchor:
        // m_flCastCompletedTime (X), m_flChannelStartTime (X+4), m_flCastDelayStartTime (X+8).
        for (int i = 0; i < candidates[2].Count; i++)
        {
            SchemaCandidate castHit = candidates[2][i];
            if (castHit.Offset < 0x400 || castHit.Offset > 0x1800)
                continue;

            bool hasChan = HasNearbyOffset(candidates[3], castHit.FieldAddr, 0x180, castHit.Offset + 4);
            bool hasDelay = HasNearbyOffset(candidates[4], castHit.FieldAddr, 0x180, castHit.Offset + 8);
            if (!hasChan || !hasDelay)
                continue;

            int coolStart = FindCooldownStartPair(candidates[6], candidates[7], castHit.FieldAddr, (ulong)castHit.Offset);
            int coolEnd = (coolStart >= 0) ? (coolStart + 4) : -1;
            int cooling = FindClosestOffsetInRange(candidates[5], castHit.FieldAddr, 0x800, castHit.Offset - 0x100, castHit.Offset - 4);
            int stopped = FindClosestOffsetInRange(candidates[8], castHit.FieldAddr, 0x800, coolEnd > 0 ? coolEnd : castHit.Offset - 0x40, castHit.Offset + 0x20);
            int abilSlot = FindClosestOffsetInRange(candidates[9], castHit.FieldAddr, 0x800, castHit.Offset + 8, castHit.Offset + 0x60);
            int remCharges = FindClosestOffsetInRange(candidates[10], castHit.FieldAddr, 0x800, abilSlot > 0 ? abilSlot + 2 : castHit.Offset + 8, castHit.Offset + 0x80);
            int chgStart = FindCooldownStartPair(candidates[11], candidates[12], castHit.FieldAddr, (ulong)(castHit.Offset + 0xC0));
            int chgEnd = (chgStart >= 0) ? (chgStart + 4) : -1;

            if (cooling >= 0 && coolStart >= 0 && coolEnd >= 0 && abilSlot >= 0)
            {
                _offCastCompleted = castHit.Offset;
                _offCoolingDown = cooling;
                _offCooldownStart = coolStart;
                _offCooldownEnd = coolEnd;
                _offStoppedCooldown = stopped;
                _offAbilitySlot = abilSlot;
                _offRemainingCharges = remCharges;
                _offChargeStart = chgStart;
                _offChargeEnd = chgEnd;
                _hasAbilitySchema = true;
                break;
            }
        }

        // Resolve C_BaseEntity::m_flSimulationTime near m_iHealth (Offsets.Health).
        for (int i = 0; i < candidates[0].Count; i++)
        {
            SchemaCandidate hpHit = candidates[0][i];
            if (hpHit.Offset != Offsets.Health)
                continue;
            if (!HasNearbyOffset(candidates[1], hpHit.FieldAddr, 0x800, Offsets.TeamNum))
                continue;

            int simOff = FindClosestOffsetInRange(candidates[15], hpHit.FieldAddr, 0x800, 0x180, Offsets.Health + 0x180);
            if (simOff > 0)
            {
                _offSimTime = simOff;
                break;
            }
        }

        // Build candidate (m_CCitadelAbilityComponent, m_vecAbilities) pairs for fast local handle lookup.
        List<int> compOffsets = CollectUniqueOffsetsInRange(candidates[13], 0x400, 0x3800);
        List<int> vecOffsets = CollectUniqueOffsetsInRange(candidates[14], 0x08, 0x600);
        List<VecCandidate> pairs = new List<VecCandidate>(compOffsets.Count * vecOffsets.Count);
        for (int c = 0; c < compOffsets.Count; c++)
        {
            for (int v = 0; v < vecOffsets.Count; v++)
            {
                VecCandidate vc;
                vc.CompOffset = compOffsets[c];
                vc.VecOffset = vecOffsets[v];
                pairs.Add(vc);
            }
        }
        _vecCandidates = pairs.ToArray();

        // Collect candidate GlobalVars pointer RVAs via quick executable pattern scan.
        try
        {
            List<ProcessMemory.CodeRegion> execRegions = mem.GetExecutableRegions(moduleBase, moduleSize);
            if (execRegions != null && execRegions.Count > 0)
            {
                HashSet<ulong> gvSet = new HashSet<ulong>();
                for (int p = 0; p < GlobalVarsPatterns.Length; p++)
                {
                    List<ulong> matches = mem.FindPattern(execRegions, GlobalVarsPatterns[p], 16);
                    for (int m = 0; m < matches.Count; m++)
                    {
                        ulong rva = mem.ResolveRipRva(moduleBase, moduleSize, matches[m], 3, 7);
                        if (rva != 0)
                            gvSet.Add(rva);
                    }
                }
                ulong[] gvArr = new ulong[gvSet.Count];
                gvSet.CopyTo(gvArr);
                _gvCandidateRvas = gvArr;
            }
        }
        catch { }
    }

    private static void ScanChunkForExactStrings(
        byte[] buf,
        int len,
        int limit,
        ulong baseAddr,
        byte[][] needles,
        List<ulong>[] hitLists)
    {
        for (int i = 0; i < limit; i++)
        {
            if (buf[i] != (byte)'m' || (i > 0 && buf[i - 1] != 0))
                continue;
            if (i + 1 >= len || buf[i + 1] != (byte)'_')
                continue;

            for (int n = 0; n < needles.Length; n++)
            {
                byte[] needle = needles[n];
                int nLen = needle.Length;
                if (i + nLen >= len || buf[i + nLen] != 0)
                    continue;

                bool eq = true;
                for (int j = 2; j < nLen; j++)
                {
                    if (buf[i + j] != needle[j])
                    {
                        eq = false;
                        break;
                    }
                }
                if (eq)
                    hitLists[n].Add(baseAddr + (ulong)i);
            }
        }
    }

    private static bool HasNearbyOffset(List<SchemaCandidate> list, ulong anchorFieldAddr, ulong maxFieldDist, int targetOffset)
    {
        for (int i = 0; i < list.Count; i++)
        {
            SchemaCandidate c = list[i];
            if (c.Offset != targetOffset) continue;
            ulong dist = (c.FieldAddr >= anchorFieldAddr) ? (c.FieldAddr - anchorFieldAddr) : (anchorFieldAddr - c.FieldAddr);
            if (dist <= maxFieldDist)
                return true;
        }
        return false;
    }

    private static int FindCooldownStartPair(List<SchemaCandidate> starts, List<SchemaCandidate> ends, ulong anchorFieldAddr, ulong minEndSearchLimit)
    {
        int bestOff = -1;
        ulong bestDist = ulong.MaxValue;
        for (int i = 0; i < starts.Count; i++)
        {
            SchemaCandidate s = starts[i];
            if ((ulong)s.Offset > minEndSearchLimit) continue;
            ulong dist = (s.FieldAddr >= anchorFieldAddr) ? (s.FieldAddr - anchorFieldAddr) : (anchorFieldAddr - s.FieldAddr);
            if (dist > 0x600) continue;
            if (!HasNearbyOffset(ends, s.FieldAddr, 0x100, s.Offset + 4)) continue;

            if (dist < bestDist)
            {
                bestDist = dist;
                bestOff = s.Offset;
            }
        }
        return bestOff;
    }

    private static int FindClosestOffsetInRange(List<SchemaCandidate> list, ulong anchorFieldAddr, ulong maxFieldDist, int minOff, int maxOff)
    {
        int bestOff = -1;
        ulong bestDist = ulong.MaxValue;
        for (int i = 0; i < list.Count; i++)
        {
            SchemaCandidate c = list[i];
            if (c.Offset < minOff || c.Offset > maxOff) continue;
            ulong dist = (c.FieldAddr >= anchorFieldAddr) ? (c.FieldAddr - anchorFieldAddr) : (anchorFieldAddr - c.FieldAddr);
            if (dist > maxFieldDist) continue;
            if (dist < bestDist)
            {
                bestDist = dist;
                bestOff = c.Offset;
            }
        }
        return bestOff;
    }

    private static List<int> CollectUniqueOffsetsInRange(List<SchemaCandidate> list, int minOff, int maxOff)
    {
        List<int> res = new List<int>(4);
        for (int i = 0; i < list.Count; i++)
        {
            int off = list[i].Offset;
            if (off < minOff || off > maxOff) continue;
            if (!res.Contains(off))
                res.Add(off);
        }
        return res;
    }

    // ---- Steam & Deadlock Keybinds Reader ----

    private void RefreshKeybindsIfNeeded(ulong localSteamId, DateTime nowUtc)
    {
        bool steamChanged = (localSteamId != 0 && localSteamId != _lastBindSteamId);
        if (!steamChanged && _lastBindCheckUtc != DateTime.MinValue && (nowUtc - _lastBindCheckUtc).TotalMilliseconds < 2000.0)
            return;

        _lastBindCheckUtc = nowUtc;
        if (steamChanged || string.IsNullOrEmpty(_resolvedPersonalLstPath))
        {
            if (localSteamId != 0)
                _lastBindSteamId = localSteamId;
            ResolveKeybindFilePaths(localSteamId, out _resolvedPersonalLstPath, out _resolvedUserKeysPath);
            _lastPersonalWriteUtc = DateTime.MinValue;
            _lastUserKeysWriteUtc = DateTime.MinValue;
        }

        DateTime pTime = DateTime.MinValue;
        DateTime uTime = DateTime.MinValue;
        try
        {
            if (!string.IsNullOrEmpty(_resolvedPersonalLstPath) && File.Exists(_resolvedPersonalLstPath))
                pTime = File.GetLastWriteTimeUtc(_resolvedPersonalLstPath);
            if (!string.IsNullOrEmpty(_resolvedUserKeysPath) && File.Exists(_resolvedUserKeysPath))
                uTime = File.GetLastWriteTimeUtc(_resolvedUserKeysPath);
        }
        catch { }

        if (pTime == _lastPersonalWriteUtc && uTime == _lastUserKeysWriteUtc && _lastPersonalWriteUtc != DateTime.MinValue)
            return;

        _lastPersonalWriteUtc = pTime;
        _lastUserKeysWriteUtc = uTime;

        string[] next = new string[]
        {
            DefaultBinds[0], DefaultBinds[1], DefaultBinds[2], DefaultBinds[3],
            DefaultBinds[4], DefaultBinds[5], DefaultBinds[6], DefaultBinds[7]
        };
        int[] nextVk1 = new int[] { (int)'1', (int)'2', (int)'3', (int)'4', (int)'Z', (int)'X', (int)'C', (int)'V' };
        int[] nextVk2 = new int[TotalTrackedSlots];
        int nextMeleeVk1 = (int)'Q';
        int nextMeleeVk2 = 0;
        bool loadedAny = false;

        if (pTime != DateTime.MinValue)
        {
            try
            {
                string[] lines = File.ReadAllLines(_resolvedPersonalLstPath, Encoding.UTF8);
                loadedAny = ParseCitadelPersonalKeys(lines, next, nextVk1, nextVk2, ref nextMeleeVk1, ref nextMeleeVk2) || loadedAny;
            }
            catch { }
        }

        if (uTime != DateTime.MinValue)
        {
            try
            {
                string[] lines = File.ReadAllLines(_resolvedUserKeysPath, Encoding.UTF8);
                loadedAny = ParseUserKeysVcfg(lines, next, nextVk1, nextVk2, ref nextMeleeVk1, ref nextMeleeVk2) || loadedAny;
            }
            catch { }
        }

        if (loadedAny || pTime == DateTime.MinValue)
        {
            for (int i = 0; i < TotalTrackedSlots; i++)
            {
                _binds[i] = next[i];
                _bindVk1[i] = nextVk1[i];
                _bindVk2[i] = nextVk2[i];
            }
            if (nextMeleeVk1 == 0 && nextMeleeVk2 == 0)
                nextMeleeVk1 = (int)'Q';
            Thread.VolatileWrite(ref _meleeVk1, nextMeleeVk1);
            Thread.VolatileWrite(ref _meleeVk2, nextMeleeVk2);
        }
    }

    private static void ResolveKeybindFilePaths(ulong steamId64, out string personalLstPath, out string userKeysPath)
    {
        personalLstPath = null;
        userKeysPath = null;

        List<string> steamRoots = GetSteamInstallPaths();
        if (steamRoots.Count == 0)
            return;

        string preferredAccount = null;
        if (steamId64 > Steam64Base)
        {
            ulong acc = steamId64 - Steam64Base;
            if (acc > 0 && acc <= uint.MaxValue)
                preferredAccount = ((uint)acc).ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            try
            {
                object activeObj = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", "ActiveUser", null);
                if (activeObj is int && (int)activeObj > 0)
                    preferredAccount = ((uint)(int)activeObj).ToString(CultureInfo.InvariantCulture);
            }
            catch { }
        }

        if (!string.IsNullOrEmpty(preferredAccount))
        {
            for (int r = 0; r < steamRoots.Count; r++)
            {
                string appDir = Path.Combine(steamRoots[r], "userdata", preferredAccount, "1422450");
                string pCand = Path.Combine(appDir, "remote", "cfg", "citadelkeys_personal.lst");
                string uCand = Path.Combine(appDir, "local", "cfg", "user_keys_0_slot0.vcfg");
                if (File.Exists(pCand) || File.Exists(uCand))
                {
                    if (File.Exists(pCand)) personalLstPath = pCand;
                    if (File.Exists(uCand)) userKeysPath = uCand;
                    return;
                }
            }
        }

        DateTime newest = DateTime.MinValue;
        for (int r = 0; r < steamRoots.Count; r++)
        {
            string userdataDir = Path.Combine(steamRoots[r], "userdata");
            if (!Directory.Exists(userdataDir))
                continue;

            string[] userDirs;
            try { userDirs = Directory.GetDirectories(userdataDir); }
            catch { continue; }

            for (int d = 0; d < userDirs.Length; d++)
            {
                string appDir = Path.Combine(userDirs[d], "1422450");
                string pCand = Path.Combine(appDir, "remote", "cfg", "citadelkeys_personal.lst");
                string uCand = Path.Combine(appDir, "local", "cfg", "user_keys_0_slot0.vcfg");
                try
                {
                    DateTime ts = DateTime.MinValue;
                    if (File.Exists(pCand))
                    {
                        DateTime pt = File.GetLastWriteTimeUtc(pCand);
                        if (pt > ts) ts = pt;
                    }
                    if (File.Exists(uCand))
                    {
                        DateTime ut = File.GetLastWriteTimeUtc(uCand);
                        if (ut > ts) ts = ut;
                    }
                    if (ts > newest)
                    {
                        newest = ts;
                        personalLstPath = File.Exists(pCand) ? pCand : null;
                        userKeysPath = File.Exists(uCand) ? uCand : null;
                    }
                }
                catch { }
            }
        }
    }

    private static List<string> GetSteamInstallPaths()
    {
        List<string> roots = new List<string>(4);
        AddUniqueExistingDir(roots, Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string);
        AddUniqueExistingDir(roots, Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string);
        AddUniqueExistingDir(roots, Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath", null) as string);
        AddUniqueExistingDir(roots, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
        AddUniqueExistingDir(roots, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"));
        return roots;
    }

    private static void AddUniqueExistingDir(List<string> roots, string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return;
        string normalized = raw.Trim().Replace('/', '\\').TrimEnd('\\');
        if (normalized.Length == 0 || !Directory.Exists(normalized))
            return;
        for (int i = 0; i < roots.Count; i++)
        {
            if (string.Equals(roots[i], normalized, StringComparison.OrdinalIgnoreCase))
                return;
        }
        roots.Add(normalized);
    }

    private static bool ParseCitadelPersonalKeys(
        string[] lines,
        string[] bindsOut,
        int[] vk1Out,
        int[] vk2Out,
        ref int meleeVk1Out,
        ref int meleeVk2Out)
    {
        if (lines == null || lines.Length == 0)
            return false;

        int activeItemIdx = -1;
        bool inMeleeBlock = false;
        int braceDepth = 0;
        int blockDepth = -1;
        string key1 = null;
        string key2 = null;
        bool foundAny = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;

            if (line == "{")
            {
                braceDepth++;
                continue;
            }
            if (line == "}")
            {
                if (activeItemIdx >= 0 && braceDepth == blockDepth + 1)
                {
                    string picked = !string.IsNullOrEmpty(key1) ? key1 : key2;
                    bindsOut[activeItemIdx] = string.IsNullOrEmpty(picked) ? "-" : FormatBindDisplay(picked);
                    int parsedVk1;
                    int parsedVk2;
                    vk1Out[activeItemIdx] = (!string.IsNullOrEmpty(key1) && TryParseDeadlockKeyToVk(key1, out parsedVk1))
                        ? parsedVk1
                        : 0;
                    vk2Out[activeItemIdx] = (!string.IsNullOrEmpty(key2) && TryParseDeadlockKeyToVk(key2, out parsedVk2))
                        ? parsedVk2
                        : 0;
                    foundAny = true;
                    activeItemIdx = -1;
                    blockDepth = -1;
                    key1 = null;
                    key2 = null;
                }
                else if (inMeleeBlock && braceDepth == blockDepth + 1)
                {
                    int parsedVk1;
                    int parsedVk2;
                    meleeVk1Out = (!string.IsNullOrEmpty(key1) && TryParseDeadlockKeyToVk(key1, out parsedVk1))
                        ? parsedVk1
                        : 0;
                    meleeVk2Out = (!string.IsNullOrEmpty(key2) && TryParseDeadlockKeyToVk(key2, out parsedVk2))
                        ? parsedVk2
                        : 0;
                    foundAny = true;
                    inMeleeBlock = false;
                    blockDepth = -1;
                    key1 = null;
                    key2 = null;
                }
                braceDepth--;
                continue;
            }

            string k, v;
            if (TryParseQuotedPair(line, out k, out v))
            {
                if ((activeItemIdx >= 0 || inMeleeBlock) && braceDepth >= blockDepth + 1)
                {
                    if (string.Equals(k, "Key", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.Equals(v, "NONE", StringComparison.OrdinalIgnoreCase))
                            key1 = v;
                    }
                    else if (string.Equals(k, "Key2", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.Equals(v, "NONE", StringComparison.OrdinalIgnoreCase))
                            key2 = v;
                    }
                }
            }
            else if (TryParseSingleQuotedToken(line, out k))
            {
                if (string.Equals(k, "AbilityMelee", StringComparison.OrdinalIgnoreCase))
                {
                    inMeleeBlock = true;
                    activeItemIdx = -1;
                    blockDepth = braceDepth;
                    key1 = null;
                    key2 = null;
                }
                else
                {
                    int slotIdx = ParseItemActionSlotIndex(k);
                    if (slotIdx >= 0)
                    {
                        inMeleeBlock = false;
                        activeItemIdx = slotIdx;
                        blockDepth = braceDepth;
                        key1 = null;
                        key2 = null;
                    }
                }
            }
        }

        return foundAny;
    }

    private static bool ParseUserKeysVcfg(
        string[] lines,
        string[] bindsOut,
        int[] vk1Out,
        int[] vk2Out,
        ref int meleeVk1Out,
        ref int meleeVk2Out)
    {
        if (lines == null || lines.Length == 0)
            return false;

        bool foundAny = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0) continue;

            string keyTok, cmdTok;
            if (!TryParseQuotedPair(line, out keyTok, out cmdTok))
                continue;

            int slotIdx = ParseCommandItemSlotIndex(cmdTok);
            if (slotIdx >= 0 && !string.IsNullOrEmpty(keyTok) && !string.Equals(keyTok, "NONE", StringComparison.OrdinalIgnoreCase))
            {
                bindsOut[slotIdx] = FormatBindDisplay(keyTok);
                int parsedVk;
                vk1Out[slotIdx] = TryParseDeadlockKeyToVk(keyTok, out parsedVk) ? parsedVk : 0;
                vk2Out[slotIdx] = 0;
                foundAny = true;
            }
            else if (!string.IsNullOrEmpty(cmdTok) && !string.IsNullOrEmpty(keyTok) && !string.Equals(keyTok, "NONE", StringComparison.OrdinalIgnoreCase))
            {
                string lowCmd = cmdTok.Trim().ToLowerInvariant();
                if (lowCmd == "+in_melee" || lowCmd == "in_melee" || lowCmd == "+melee" || lowCmd == "+citadel_melee")
                {
                    int parsedVk;
                    if (TryParseDeadlockKeyToVk(keyTok, out parsedVk))
                    {
                        meleeVk1Out = parsedVk;
                        meleeVk2Out = 0;
                        foundAny = true;
                    }
                }
            }
        }
        return foundAny;
    }

    private static bool TryParseDeadlockKeyToVk(string rawKey, out int vk)
    {
        vk = 0;
        if (string.IsNullOrEmpty(rawKey))
            return false;

        string up = rawKey.Trim().ToUpperInvariant();
        if (up.Length == 0 || up == "NONE")
            return false;

        if (up.Length == 1)
        {
            char c = up[0];
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
            {
                vk = (int)c;
                return true;
            }
        }

        if (up == "MOUSE1") { vk = 0x01; return true; }
        if (up == "MOUSE2") { vk = 0x02; return true; }
        if (up == "MOUSE3") { vk = 0x04; return true; }
        if (up == "MOUSE4") { vk = 0x05; return true; }
        if (up == "MOUSE5") { vk = 0x06; return true; }

        if (up.Length >= 2 && up[0] == 'F')
        {
            int fNum;
            if (int.TryParse(up.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out fNum) &&
                fNum >= 1 && fNum <= 12)
            {
                vk = 0x70 + (fNum - 1);
                return true;
            }
        }

        if (up.StartsWith("KP_", StringComparison.Ordinal) || up.StartsWith("NUMPAD", StringComparison.Ordinal))
        {
            string tail = up.StartsWith("KP_", StringComparison.Ordinal) ? up.Substring(3) : up.Substring(6);
            int npNum;
            if (tail.Length == 1 && int.TryParse(tail, NumberStyles.Integer, CultureInfo.InvariantCulture, out npNum) &&
                npNum >= 0 && npNum <= 9)
            {
                vk = 0x60 + npNum;
                return true;
            }
        }

        switch (up)
        {
            case "SPACE": vk = 0x20; return true;
            case "TAB": vk = 0x09; return true;
            case "SHIFT":
            case "LSHIFT":
            case "RSHIFT": vk = 0x10; return true;
            case "CTRL":
            case "CONTROL":
            case "LCTRL":
            case "RCTRL": vk = 0x11; return true;
            case "ALT":
            case "LALT":
            case "RALT": vk = 0x12; return true;
            case "CAPSLOCK":
            case "CAPS": vk = 0x14; return true;
            case "BACKSPACE": vk = 0x08; return true;
            case "ENTER":
            case "RETURN": vk = 0x0D; return true;
            case "INS":
            case "INSERT": vk = 0x2D; return true;
            case "DEL":
            case "DELETE": vk = 0x2E; return true;
            case "HOME": vk = 0x24; return true;
            case "END": vk = 0x23; return true;
            case "PGUP": vk = 0x21; return true;
            case "PGDN": vk = 0x22; return true;
            case "MINUS":
            case "-": vk = 0xBD; return true;
            case "EQUAL":
            case "EQUALS":
            case "=": vk = 0xBB; return true;
            case "LBRACKET":
            case "[": vk = 0xDB; return true;
            case "RBRACKET":
            case "]": vk = 0xDD; return true;
            case "SEMICOLON":
            case ";": vk = 0xBA; return true;
            case "APOSTROPHE":
            case "'": vk = 0xDE; return true;
            case "COMMA":
            case ",": vk = 0xBC; return true;
            case "PERIOD":
            case ".": vk = 0xBE; return true;
            case "SLASH":
            case "/": vk = 0xBF; return true;
            case "BACKSLASH":
            case "\\": vk = 0xDC; return true;
            case "GRAVE":
            case "TILDE":
            case "`":
            case "~": vk = 0xC0; return true;
        }

        return false;
    }

    private static int ParseItemActionSlotIndex(string token)
    {
        if (string.Equals(token, "Ability1", StringComparison.OrdinalIgnoreCase)) return AbilitySlotBase + 0;
        if (string.Equals(token, "Ability2", StringComparison.OrdinalIgnoreCase)) return AbilitySlotBase + 1;
        if (string.Equals(token, "Ability3", StringComparison.OrdinalIgnoreCase)) return AbilitySlotBase + 2;
        if (string.Equals(token, "Ability4", StringComparison.OrdinalIgnoreCase)) return AbilitySlotBase + 3;
        if (string.Equals(token, "Item1", StringComparison.OrdinalIgnoreCase)) return ActiveSlotBase + 0;
        if (string.Equals(token, "Item2", StringComparison.OrdinalIgnoreCase)) return ActiveSlotBase + 1;
        if (string.Equals(token, "Item3", StringComparison.OrdinalIgnoreCase)) return ActiveSlotBase + 2;
        if (string.Equals(token, "Item4", StringComparison.OrdinalIgnoreCase)) return ActiveSlotBase + 3;
        return -1;
    }

    private static int ParseCommandItemSlotIndex(string cmd)
    {
        if (string.IsNullOrEmpty(cmd)) return -1;
        string c = cmd.Trim().ToLowerInvariant();
        if (c == "+in_ability1" || c == "in_ability1" || c == "+ability1" || c == "+citadel_ability1") return AbilitySlotBase + 0;
        if (c == "+in_ability2" || c == "in_ability2" || c == "+ability2" || c == "+citadel_ability2") return AbilitySlotBase + 1;
        if (c == "+in_ability3" || c == "in_ability3" || c == "+ability3" || c == "+citadel_ability3") return AbilitySlotBase + 2;
        if (c == "+in_ability4" || c == "in_ability4" || c == "+ability4" || c == "+citadel_ability4") return AbilitySlotBase + 3;
        if (c == "+in_item1" || c == "in_item1" || c == "+item1" || c == "+citadel_item1") return ActiveSlotBase + 0;
        if (c == "+in_item2" || c == "in_item2" || c == "+item2" || c == "+citadel_item2") return ActiveSlotBase + 1;
        if (c == "+in_item3" || c == "in_item3" || c == "+item3" || c == "+citadel_item3") return ActiveSlotBase + 2;
        if (c == "+in_item4" || c == "in_item4" || c == "+item4" || c == "+citadel_item4") return ActiveSlotBase + 3;
        return -1;
    }

    private static string FormatBindDisplay(string rawKey)
    {
        if (string.IsNullOrEmpty(rawKey))
            return "-";
        string up = rawKey.Trim().ToUpperInvariant();
        if (up == "NONE") return "-";
        if (up == "MOUSE1") return "LMB";
        if (up == "MOUSE2") return "RMB";
        if (up == "MOUSE3") return "MMB";
        if (up == "MOUSE4") return "M4";
        if (up == "MOUSE5") return "M5";
        if (up == "BACKSPACE") return "BKSP";
        if (up == "CAPSLOCK") return "CAPS";
        return up;
    }

    private static bool TryParseSingleQuotedToken(string line, out string token)
    {
        token = null;
        if (line.Length < 2 || line[0] != '"')
            return false;
        int end = line.IndexOf('"', 1);
        if (end <= 1)
            return false;
        for (int j = end + 1; j < line.Length; j++)
        {
            if (!char.IsWhiteSpace(line[j]))
                return false;
        }
        token = line.Substring(1, end - 1);
        return true;
    }

    private static bool TryParseQuotedPair(string line, out string key, out string val)
    {
        key = null;
        val = null;
        int q1 = line.IndexOf('"');
        if (q1 < 0) return false;
        int q2 = line.IndexOf('"', q1 + 1);
        if (q2 <= q1 + 1) return false;
        int q3 = line.IndexOf('"', q2 + 1);
        if (q3 < 0) return false;
        int q4 = line.IndexOf('"', q3 + 1);
        if (q4 < q3 + 1) return false;

        key = line.Substring(q1 + 1, q2 - q1 - 1);
        val = line.Substring(q3 + 1, q4 - q3 - 1);
        return true;
    }
}
