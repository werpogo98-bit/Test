using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

/// <summary>
/// Read-only diagnostic tracker that locks onto the nearest enemy pawn, inspects CModifierProperty (+0x348)
/// modifiers, calibrates out noisy memory, and logs body/modifier changes to pawn_diff.txt.
/// </summary>
public sealed class EnemyPawnSnapshot
{
    private const ulong OffModifierProp = 0x348UL;
    private const int PawnScanSize = 0x3000;
    private const int ModPropScanSize = 0x300;
    private const int ModObjScanSize = 0x100;

    private const double CalibrationMs = 1200.0;
    private const int NoiseTickThreshold = 10;
    private const int RuntimeMuteThreshold = 15;
    private const double MinDiffLogIntervalMs = 80.0;
    private const int MaxLoggedEvents = 350;
    private const int MaxPrintedDiffsPerEvent = 40;
    private const int MaxModifiers = 128;

    private static readonly ulong[] IndirectVDataOffsets = new ulong[] { 0x08, 0x10, 0x18, 0x20, 0x28, 0x30 };

    private sealed class ModInfo
    {
        public ulong Addr;
        public string Rtti;
        public string StrName;
        public string Key;
        public string Display;
    }

    private struct DwordDiff
    {
        public int Offset;
        public uint OldVal;
        public uint NewVal;
        public uint BaseVal;
        public bool MutedNow;
    }

    private readonly byte[] _currPawnBuf = new byte[PawnScanSize];
    private readonly byte[] _prevPawnBuf = new byte[PawnScanSize];
    private readonly byte[] _basePawnBuf = new byte[PawnScanSize];
    private readonly byte[] _prevLoggedPawnBuf = new byte[PawnScanSize];
    private readonly int[] _pawnChangeCounts = new int[PawnScanSize / 4];
    private readonly int[] _pawnRuntimeHits = new int[PawnScanSize / 4];
    private readonly bool[] _pawnNoisy = new bool[PawnScanSize / 4];

    private readonly byte[] _currModPropBuf = new byte[ModPropScanSize];
    private readonly byte[] _prevModPropBuf = new byte[ModPropScanSize];
    private readonly byte[] _baseModPropBuf = new byte[ModPropScanSize];
    private readonly byte[] _prevLoggedModPropBuf = new byte[ModPropScanSize];
    private readonly int[] _modPropChangeCounts = new int[ModPropScanSize / 4];
    private readonly int[] _modPropRuntimeHits = new int[ModPropScanSize / 4];
    private readonly bool[] _modPropNoisy = new bool[ModPropScanSize / 4];

    private readonly byte[] _modObjBuf = new byte[ModObjScanSize];
    private readonly byte[] _u64Buf = new byte[8];
    private readonly byte[] _u32Buf = new byte[4];
    private byte[] _vecBuf = new byte[MaxModifiers * 8];

    private readonly string _diagPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pawn_diff.txt");

    private ulong _targetPawn;
    private string _targetName = string.Empty;
    private int _basePawnLen;
    private int _baseModPropLen;
    private ulong _lastModPropAddr;

    private bool _calibrating;
    private DateTime _calibrationStartUtc;
    private DateTime _captureStartUtc;
    private DateTime _lastDiffLogUtc;
    private int _calibrationTicks;
    private int _eventCount;

    private int _modVecOffset = -1;
    private bool _modVecPtrFirst;

    private List<ModInfo> _prevMods = new List<ModInfo>();

    public string HudStatus { get; private set; }

    public EnemyPawnSnapshot()
    {
        HudStatus = "Снимок: ожидание врага...";
    }

    /// <summary>
    /// Resets locked target, calibration baseline, noise filters, and event counter.
    /// </summary>
    public void Reset()
    {
        ResetInternal();
        HudStatus = "Снимок: сброшено, ожидание врага...";
    }

    /// <summary>
    /// Reads the locked enemy pawn and its modifier property, calibrating baseline noise then logging diffs.
    /// </summary>
    public void Update(ProcessMemory mem, ulong moduleBase, uint moduleSize, ulong enemyPawn, string enemyName)
    {
        if (mem == null || !mem.IsOpen || !ProcessMemory.IsValidUserAddress(enemyPawn))
        {
            HudStatus = "Снимок: нет врага";
            return;
        }

        DateTime now = DateTime.UtcNow;
        if (enemyPawn != _targetPawn)
        {
            ResetInternal();
            _targetPawn = enemyPawn;
            _targetName = string.IsNullOrEmpty(enemyName) ? "Enemy" : enemyName;
            _calibrating = true;
            _calibrationStartUtc = now;
        }

        int currPawnLen = ReadRegionWithFallback(mem, _targetPawn, _currPawnBuf, PawnScanSize, 0x1000);
        if (currPawnLen < 0x400)
        {
            HudStatus = "Снимок: ошибка чтения пешки";
            return;
        }

        ulong modProp = BitConverter.ToUInt64(_currPawnBuf, (int)OffModifierProp);
        int currModPropLen = 0;
        if (ProcessMemory.IsValidUserAddress(modProp))
            currModPropLen = ReadRegionWithFallback(mem, modProp, _currModPropBuf, ModPropScanSize, 0x100);

        List<ModInfo> currMods = ReadModifiers(mem, moduleBase, moduleSize, modProp, _currModPropBuf, currModPropLen);

        if (_calibrating)
        {
            RunCalibrationStep(now, currPawnLen, modProp, currModPropLen, currMods);
            return;
        }

        if (_eventCount >= MaxLoggedEvents)
        {
            HudStatus = "Снимок: " + _targetName + " | Моды: " + currMods.Count + " | Лимит " + MaxLoggedEvents + " (R-сброс)";
            return;
        }

        List<ModInfo> addedMods;
        List<ModInfo> removedMods;
        DiffModifiers(_prevMods, currMods, out addedMods, out removedMods);
        bool modChanged = addedMods.Count > 0 || removedMods.Count > 0;
        bool intervalReady = (now - _lastDiffLogUtc).TotalMilliseconds >= MinDiffLogIntervalMs;

        if (!modChanged && !intervalReady)
        {
            HudStatus = "Снимок: " + _targetName + " | Моды: " + currMods.Count + " | Событий: " + _eventCount + " (R-сброс)";
            return;
        }

        int modPropCompareLen = Math.Min(currModPropLen, _baseModPropLen);
        List<DwordDiff> modPropDiffs = CollectDwordDiffs(
            _currModPropBuf,
            _prevLoggedModPropBuf,
            _baseModPropBuf,
            _modPropNoisy,
            _modPropRuntimeHits,
            modPropCompareLen);

        int pawnCompareLen = Math.Min(currPawnLen, _basePawnLen);
        List<DwordDiff> pawnDiffs = CollectDwordDiffs(
            _currPawnBuf,
            _prevLoggedPawnBuf,
            _basePawnBuf,
            _pawnNoisy,
            _pawnRuntimeHits,
            pawnCompareLen);

        if (modChanged || modPropDiffs.Count > 0 || pawnDiffs.Count > 0)
        {
            _eventCount++;
            _lastDiffLogUtc = now;
            AppendEventLog(now, modProp, currMods, addedMods, removedMods, modPropDiffs, pawnDiffs);

            _prevMods = currMods;
            if (modPropCompareLen > 0)
                Buffer.BlockCopy(_currModPropBuf, 0, _prevLoggedModPropBuf, 0, modPropCompareLen);
            if (pawnCompareLen > 0)
                Buffer.BlockCopy(_currPawnBuf, 0, _prevLoggedPawnBuf, 0, pawnCompareLen);
        }

        HudStatus = "Снимок: " + _targetName + " | Моды: " + currMods.Count + " | Событий: " + _eventCount + " (R-сброс)";
    }

    private void ResetInternal()
    {
        _targetPawn = 0;
        _targetName = string.Empty;
        _basePawnLen = 0;
        _baseModPropLen = 0;
        _lastModPropAddr = 0;
        _calibrating = false;
        _calibrationStartUtc = DateTime.MinValue;
        _captureStartUtc = DateTime.MinValue;
        _lastDiffLogUtc = DateTime.MinValue;
        _calibrationTicks = 0;
        _eventCount = 0;
        _modVecOffset = -1;
        _modVecPtrFirst = false;
        _prevMods = new List<ModInfo>();

        Array.Clear(_pawnChangeCounts, 0, _pawnChangeCounts.Length);
        Array.Clear(_pawnRuntimeHits, 0, _pawnRuntimeHits.Length);
        Array.Clear(_pawnNoisy, 0, _pawnNoisy.Length);
        Array.Clear(_modPropChangeCounts, 0, _modPropChangeCounts.Length);
        Array.Clear(_modPropRuntimeHits, 0, _modPropRuntimeHits.Length);
        Array.Clear(_modPropNoisy, 0, _modPropNoisy.Length);
    }

    private void RunCalibrationStep(
        DateTime now,
        int currPawnLen,
        ulong modProp,
        int currModPropLen,
        List<ModInfo> currMods)
    {
        if (_calibrationTicks == 0)
        {
            _basePawnLen = currPawnLen;
            _baseModPropLen = currModPropLen;
            _lastModPropAddr = modProp;
            Buffer.BlockCopy(_currPawnBuf, 0, _prevPawnBuf, 0, currPawnLen);
            Buffer.BlockCopy(_currPawnBuf, 0, _basePawnBuf, 0, currPawnLen);
            if (currModPropLen > 0)
            {
                Buffer.BlockCopy(_currModPropBuf, 0, _prevModPropBuf, 0, currModPropLen);
                Buffer.BlockCopy(_currModPropBuf, 0, _baseModPropBuf, 0, currModPropLen);
            }
        }
        else
        {
            int pawnDwords = Math.Min(currPawnLen, _basePawnLen) / 4;
            for (int i = 0; i < pawnDwords; i++)
            {
                int byteOff = i * 4;
                uint c = BitConverter.ToUInt32(_currPawnBuf, byteOff);
                uint p = BitConverter.ToUInt32(_prevPawnBuf, byteOff);
                if (c != p) _pawnChangeCounts[i]++;
            }
            Buffer.BlockCopy(_currPawnBuf, 0, _prevPawnBuf, 0, Math.Min(currPawnLen, _prevPawnBuf.Length));

            int mpDwords = Math.Min(currModPropLen, _baseModPropLen) / 4;
            for (int i = 0; i < mpDwords; i++)
            {
                int byteOff = i * 4;
                uint c = BitConverter.ToUInt32(_currModPropBuf, byteOff);
                uint p = BitConverter.ToUInt32(_prevModPropBuf, byteOff);
                if (c != p) _modPropChangeCounts[i]++;
            }
            if (currModPropLen > 0)
                Buffer.BlockCopy(_currModPropBuf, 0, _prevModPropBuf, 0, Math.Min(currModPropLen, _prevModPropBuf.Length));
        }

        _calibrationTicks++;

        if ((now - _calibrationStartUtc).TotalMilliseconds >= CalibrationMs && _calibrationTicks >= 15)
        {
            int pawnDwords = Math.Min(currPawnLen, _basePawnLen) / 4;
            for (int i = 0; i < pawnDwords; i++)
            {
                if (_pawnChangeCounts[i] >= NoiseTickThreshold)
                    _pawnNoisy[i] = true;
            }
            int simIdx = 0x3C0 / 4;
            if (simIdx < _pawnNoisy.Length)
                _pawnNoisy[simIdx] = true;

            int mpDwords = Math.Min(currModPropLen, _baseModPropLen) / 4;
            for (int i = 0; i < mpDwords; i++)
            {
                if (_modPropChangeCounts[i] >= NoiseTickThreshold)
                    _modPropNoisy[i] = true;
            }

            _basePawnLen = currPawnLen;
            _baseModPropLen = currModPropLen;
            _lastModPropAddr = modProp;

            Buffer.BlockCopy(_currPawnBuf, 0, _basePawnBuf, 0, currPawnLen);
            Buffer.BlockCopy(_currPawnBuf, 0, _prevLoggedPawnBuf, 0, currPawnLen);
            if (currModPropLen > 0)
            {
                Buffer.BlockCopy(_currModPropBuf, 0, _baseModPropBuf, 0, currModPropLen);
                Buffer.BlockCopy(_currModPropBuf, 0, _prevLoggedModPropBuf, 0, currModPropLen);
            }

            _prevMods = currMods;
            _calibrating = false;
            _captureStartUtc = now;
            _lastDiffLogUtc = DateTime.MinValue;

            WriteInitialHeader(now, modProp, currPawnLen, currModPropLen, currMods);
        }

        HudStatus = "Снимок: " + _targetName + " | Калибровка... (модов: " + currMods.Count + ")";
    }

    private int ReadRegionWithFallback(ProcessMemory mem, ulong baseAddr, byte[] dst, int maxSize, int pageStep)
    {
        if (mem.ReadBytes(baseAddr, dst, maxSize))
            return maxSize;

        int readTotal = 0;
        byte[] chunk = new byte[pageStep];
        for (int off = 0; off < maxSize; off += pageStep)
        {
            if (!mem.ReadBytes(baseAddr + (ulong)off, chunk, pageStep))
                break;
            Buffer.BlockCopy(chunk, 0, dst, off, pageStep);
            readTotal += pageStep;
        }
        return readTotal;
    }

    private List<ModInfo> ReadModifiers(
        ProcessMemory mem,
        ulong moduleBase,
        uint moduleSize,
        ulong modProp,
        byte[] modPropBuf,
        int modPropLen)
    {
        List<ModInfo> result = new List<ModInfo>(16);
        if (!ProcessMemory.IsValidUserAddress(modProp) || modPropLen < 16)
            return result;

        if (_modVecOffset < 0)
            DiscoverModifierVector(mem, moduleBase, moduleSize, modPropBuf, modPropLen);

        if (_modVecOffset < 0 || _modVecOffset + 16 > modPropLen)
            return result;

        int count;
        ulong vecPtr;
        if (_modVecPtrFirst)
        {
            vecPtr = BitConverter.ToUInt64(modPropBuf, _modVecOffset);
            count = BitConverter.ToInt32(modPropBuf, _modVecOffset + 8);
        }
        else
        {
            count = BitConverter.ToInt32(modPropBuf, _modVecOffset);
            vecPtr = BitConverter.ToUInt64(modPropBuf, _modVecOffset + 8);
        }

        if (count <= 0 || count > MaxModifiers || !ProcessMemory.IsValidUserAddress(vecPtr))
            return result;

        int bytesNeeded = count * 8;
        if (_vecBuf.Length < bytesNeeded)
            _vecBuf = new byte[bytesNeeded];
        if (!mem.ReadBytes(vecPtr, _vecBuf, bytesNeeded))
            return result;

        for (int i = 0; i < count; i++)
        {
            ulong modAddr = BitConverter.ToUInt64(_vecBuf, i * 8);
            if (!ProcessMemory.IsValidUserAddress(modAddr)) continue;

            string rtti = ReadRttiName(mem, moduleBase, moduleSize, modAddr);
            string strName = TryReadModifierName(mem, modAddr);

            if (string.IsNullOrEmpty(rtti))
                rtti = "Unknown";

            ModInfo info = new ModInfo();
            info.Addr = modAddr;
            info.Rtti = rtti;
            info.StrName = strName ?? string.Empty;
            info.Key = rtti + "|" + info.StrName + "|0x" + modAddr.ToString("X");
            info.Display = string.IsNullOrEmpty(info.StrName)
                ? string.Format("{0} @0x{1:X}", rtti, modAddr)
                : string.Format("{0} Str=\"{1}\" @0x{2:X}", rtti, info.StrName, modAddr);
            result.Add(info);
        }

        return result;
    }

    private void DiscoverModifierVector(
        ProcessMemory mem,
        ulong moduleBase,
        uint moduleSize,
        byte[] modPropBuf,
        int modPropLen)
    {
        int scanLimit = Math.Min(0x240, modPropLen - 16);
        int bestScore = 0;
        int bestOff = -1;
        bool bestPtrFirst = false;

        for (int off = 0; off <= scanLimit; off += 8)
        {
            for (int layout = 0; layout < 2; layout++)
            {
                bool ptrFirst = (layout == 1);
                int count = ptrFirst
                    ? BitConverter.ToInt32(modPropBuf, off + 8)
                    : BitConverter.ToInt32(modPropBuf, off);
                ulong vecPtr = ptrFirst
                    ? BitConverter.ToUInt64(modPropBuf, off)
                    : BitConverter.ToUInt64(modPropBuf, off + 8);

                if (count < 1 || count > MaxModifiers || !ProcessMemory.IsValidUserAddress(vecPtr))
                    continue;

                int checkCount = Math.Min(count, 3);
                int validElems = 0;
                int modifierHits = 0;
                for (int i = 0; i < checkCount; i++)
                {
                    ulong elem = ReadPtrFast(mem, vecPtr + (ulong)(i * 8));
                    if (!ProcessMemory.IsValidUserAddress(elem)) break;

                    string rtti = ReadRttiName(mem, moduleBase, moduleSize, elem);
                    if (string.IsNullOrEmpty(rtti)) break;

                    validElems++;
                    if (rtti.IndexOf("Modifier", StringComparison.OrdinalIgnoreCase) >= 0)
                        modifierHits++;
                }

                if (validElems == checkCount)
                {
                    int score = validElems + modifierHits * 10;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestOff = off;
                        bestPtrFirst = ptrFirst;
                    }
                }
            }
        }

        if (bestOff >= 0)
        {
            _modVecOffset = bestOff;
            _modVecPtrFirst = bestPtrFirst;
        }
    }

    private string ReadRttiName(ProcessMemory mem, ulong moduleBase, uint moduleSize, ulong objAddr)
    {
        if (moduleBase == 0 || moduleSize == 0 || !ProcessMemory.IsValidUserAddress(objAddr))
            return null;

        ulong vtable = ReadPtrFast(mem, objAddr);
        if (vtable < 8 || vtable < moduleBase || vtable >= moduleBase + moduleSize)
            return null;

        ulong col = ReadPtrFast(mem, vtable - 8UL);
        if (!ProcessMemory.IsValidUserAddress(col))
            return null;

        int sig = ReadIntFast(mem, col);
        if (sig != 1)
            return null;

        uint tdRva = (uint)ReadIntFast(mem, col + 0x0CUL);
        if (tdRva == 0 || tdRva >= moduleSize)
            return null;

        ulong typeDesc = moduleBase + tdRva;
        string raw = mem.ReadName(typeDesc + 0x10UL, 96);
        if (string.IsNullOrEmpty(raw))
            return null;

        if (raw.StartsWith(".?AV", StringComparison.Ordinal) || raw.StartsWith(".?AU", StringComparison.Ordinal))
            raw = raw.Substring(4);
        int endIdx = raw.IndexOf("@@", StringComparison.Ordinal);
        if (endIdx > 0)
            raw = raw.Substring(0, endIdx);

        return raw.Length > 0 ? raw : null;
    }

    private string TryReadModifierName(ProcessMemory mem, ulong modAddr)
    {
        if (!mem.ReadBytes(modAddr, _modObjBuf, ModObjScanSize))
            return null;

        string best = null;
        int bestScore = -1;

        for (int off = 8; off <= ModObjScanSize - 8; off += 8)
        {
            ulong ptr = BitConverter.ToUInt64(_modObjBuf, off);
            if (!ProcessMemory.IsValidUserAddress(ptr)) continue;

            string direct = TryReadIdentifierString(mem, ptr);
            if (direct != null)
            {
                int s = ScoreIdentifierString(direct);
                if (s > bestScore) { bestScore = s; best = direct; }
            }

            for (int v = 0; v < IndirectVDataOffsets.Length; v++)
            {
                ulong indirectPtr = ReadPtrFast(mem, ptr + IndirectVDataOffsets[v]);
                if (!ProcessMemory.IsValidUserAddress(indirectPtr)) continue;

                string indirect = TryReadIdentifierString(mem, indirectPtr);
                if (indirect != null)
                {
                    int s = ScoreIdentifierString(indirect);
                    if (s > bestScore) { bestScore = s; best = indirect; }
                }
            }
        }

        return best;
    }

    private static string TryReadIdentifierString(ProcessMemory mem, ulong addr)
    {
        string s = mem.ReadName(addr, 80);
        if (string.IsNullOrEmpty(s) || s.Length < 4 || s.Length > 80)
            return null;

        bool hasLetter = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            bool ok = (c >= 'A' && c <= 'Z')
                || (c >= 'a' && c <= 'z')
                || (c >= '0' && c <= '9')
                || c == '_' || c == '.' || c == '/' || c == ':' || c == '-';
            if (!ok) return null;
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))
                hasLetter = true;
        }

        return hasLetter ? s : null;
    }

    private static int ScoreIdentifierString(string s)
    {
        if (s.IndexOf("melee", StringComparison.OrdinalIgnoreCase) >= 0) return 5;
        if (s.IndexOf("parry", StringComparison.OrdinalIgnoreCase) >= 0) return 5;
        if (s.IndexOf("modifier", StringComparison.OrdinalIgnoreCase) >= 0) return 4;
        if (s.IndexOf("citadel", StringComparison.OrdinalIgnoreCase) >= 0) return 3;
        if (s.IndexOf("ability", StringComparison.OrdinalIgnoreCase) >= 0) return 2;
        if (s.IndexOf('_') >= 0) return 1;
        return 0;
    }

    private static List<DwordDiff> CollectDwordDiffs(
        byte[] curr,
        byte[] prevLogged,
        byte[] baseBuf,
        bool[] noisy,
        int[] runtimeHits,
        int compareLen)
    {
        List<DwordDiff> diffs = new List<DwordDiff>(16);
        int dwords = compareLen / 4;
        for (int i = 0; i < dwords; i++)
        {
            if (noisy[i]) continue;
            int byteOff = i * 4;
            uint oldVal = BitConverter.ToUInt32(prevLogged, byteOff);
            uint newVal = BitConverter.ToUInt32(curr, byteOff);
            if (oldVal == newVal) continue;

            runtimeHits[i]++;
            bool mutedNow = false;
            if (runtimeHits[i] > RuntimeMuteThreshold)
            {
                noisy[i] = true;
                mutedNow = true;
            }

            DwordDiff d;
            d.Offset = byteOff;
            d.OldVal = oldVal;
            d.NewVal = newVal;
            d.BaseVal = BitConverter.ToUInt32(baseBuf, byteOff);
            d.MutedNow = mutedNow;
            diffs.Add(d);
        }
        return diffs;
    }

    private static void DiffModifiers(
        List<ModInfo> prev,
        List<ModInfo> curr,
        out List<ModInfo> added,
        out List<ModInfo> removed)
    {
        added = new List<ModInfo>();
        removed = new List<ModInfo>();

        HashSet<string> prevKeys = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < prev.Count; i++) prevKeys.Add(prev[i].Key);

        HashSet<string> currKeys = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < curr.Count; i++) currKeys.Add(curr[i].Key);

        for (int i = 0; i < curr.Count; i++)
        {
            if (!prevKeys.Contains(curr[i].Key))
                added.Add(curr[i]);
        }

        for (int i = 0; i < prev.Count; i++)
        {
            if (!currKeys.Contains(prev[i].Key))
                removed.Add(prev[i]);
        }
    }

    private void WriteInitialHeader(
        DateTime now,
        ulong modProp,
        int currPawnLen,
        int currModPropLen,
        List<ModInfo> currMods)
    {
        try
        {
            int noisyPawnCount = 0;
            for (int i = 0; i < currPawnLen / 4; i++)
                if (_pawnNoisy[i]) noisyPawnCount++;

            int noisyMpCount = 0;
            for (int i = 0; i < currModPropLen / 4; i++)
                if (_modPropNoisy[i]) noisyMpCount++;

            StringBuilder sb = new StringBuilder(2048);
            sb.AppendFormat("UTC={0:O}", now).AppendLine();
            sb.AppendFormat(
                "Target={0} pawn=0x{1:X} pawnBytes=0x{2:X} modProp(0x348)=0x{3:X} modPropBytes=0x{4:X}",
                _targetName, _targetPawn, currPawnLen, modProp, currModPropLen).AppendLine();
            sb.AppendFormat(
                "ModVecOffset={0} PtrFirst={1} CalibrationTicks={2} NoisyPawnDwords={3} NoisyModPropDwords={4}",
                _modVecOffset >= 0 ? ("0x" + _modVecOffset.ToString("X")) : "NOT_FOUND",
                _modVecPtrFirst,
                _calibrationTicks,
                noisyPawnCount,
                noisyMpCount).AppendLine();

            sb.AppendFormat("--- Baseline Modifiers ({0}) ---", currMods.Count).AppendLine();
            for (int i = 0; i < currMods.Count; i++)
                sb.AppendLine("  " + currMods[i].Display);

            if (_modVecOffset < 0 && currModPropLen > 0)
            {
                int dumpLen = Math.Min(0x100, currModPropLen);
                sb.AppendLine("--- CModifierProperty Raw Hex (first 0x100 bytes) ---");
                for (int off = 0; off < dumpLen; off += 16)
                {
                    ulong q0 = (off + 8 <= dumpLen) ? BitConverter.ToUInt64(_currModPropBuf, off) : 0UL;
                    ulong q1 = (off + 16 <= dumpLen) ? BitConverter.ToUInt64(_currModPropBuf, off + 8) : 0UL;
                    sb.AppendFormat("  +0x{0:X3}: 0x{1:X16}  0x{2:X16}", off, q0, q1).AppendLine();
                }
            }

            sb.AppendLine("=== Live Events ===");
            File.WriteAllText(_diagPath, sb.ToString(), Encoding.UTF8);
        }
        catch
        {
        }
    }

    private void AppendEventLog(
        DateTime now,
        ulong modProp,
        List<ModInfo> currMods,
        List<ModInfo> addedMods,
        List<ModInfo> removedMods,
        List<DwordDiff> modPropDiffs,
        List<DwordDiff> pawnDiffs)
    {
        try
        {
            double elapsedSec = _captureStartUtc != DateTime.MinValue ? (now - _captureStartUtc).TotalSeconds : 0.0;
            StringBuilder sb = new StringBuilder(1024);
            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "[+{0:0.000}s] Event #{1} | mods={2} (+{3}/-{4}) | mpDiffs={5} | pawnDiffs={6}",
                elapsedSec,
                _eventCount,
                currMods.Count,
                addedMods.Count,
                removedMods.Count,
                modPropDiffs.Count,
                pawnDiffs.Count);
            if (modProp != _lastModPropAddr)
                sb.AppendFormat(" | modPropChanged=0x{0:X}->0x{1:X}", _lastModPropAddr, modProp);
            sb.AppendLine();

            for (int i = 0; i < addedMods.Count; i++)
                sb.AppendLine("  +MOD: " + addedMods[i].Display);
            for (int i = 0; i < removedMods.Count; i++)
                sb.AppendLine("  -MOD: " + removedMods[i].Display);

            AppendDiffLines(sb, "MP", modPropDiffs, MaxPrintedDiffsPerEvent);
            AppendDiffLines(sb, "PAWN", pawnDiffs, MaxPrintedDiffsPerEvent);

            File.AppendAllText(_diagPath, sb.ToString(), Encoding.UTF8);
        }
        catch
        {
        }
    }

    private static void AppendDiffLines(StringBuilder sb, string tag, List<DwordDiff> diffs, int maxCount)
    {
        int limit = Math.Min(diffs.Count, maxCount);
        for (int i = 0; i < limit; i++)
        {
            DwordDiff d = diffs[i];
            int oldInt = unchecked((int)d.OldVal);
            int newInt = unchecked((int)d.NewVal);
            float newFloat = BitConverter.ToSingle(BitConverter.GetBytes(d.NewVal), 0);

            sb.AppendFormat(
                "  {0} +0x{1:X4}: {2:X8}->{3:X8} (i:{4}->{5}",
                tag,
                d.Offset,
                d.OldVal,
                d.NewVal,
                oldInt,
                newInt);

            if (!float.IsNaN(newFloat) && !float.IsInfinity(newFloat) && Math.Abs(newFloat) > 1e-4f && Math.Abs(newFloat) < 1e6f)
                sb.AppendFormat(CultureInfo.InvariantCulture, " f:{0:0.###}", newFloat);

            sb.AppendFormat(" base:{0:X8})", d.BaseVal);
            if (d.MutedNow) sb.Append(" [MUTE]");
            sb.AppendLine();
        }

        if (diffs.Count > maxCount)
            sb.AppendFormat("  {0} ... (+{1} more)", tag, diffs.Count - maxCount).AppendLine();
    }

    private ulong ReadPtrFast(ProcessMemory mem, ulong addr)
    {
        return mem.ReadBytes(addr, _u64Buf, 8) ? BitConverter.ToUInt64(_u64Buf, 0) : 0;
    }

    private int ReadIntFast(ProcessMemory mem, ulong addr)
    {
        return mem.ReadBytes(addr, _u32Buf, 4) ? BitConverter.ToInt32(_u32Buf, 0) : 0;
    }
}
