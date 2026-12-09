using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Threading;

/// <summary>
/// Manages memory offsets for Deadlock with built-in defaults, remote JSON sync, manual overrides, and live pattern scanning.
/// </summary>
public static class Offsets
{
    private const string Url = "https://raw.githubusercontent.com/iqsell/deadlock-dumper/master/output/offsets.json";
    private static readonly string BaseDir = AppDomain.CurrentDomain.BaseDirectory;
    private static readonly string CachePath = Path.Combine(BaseDir, "offsets.cache");
    private static readonly string CfgPath = Path.Combine(BaseDir, "offsets.cfg");

    private const ulong DefaultEntityList      = 0x3652CD8;
    private const ulong DefaultLocalController = 0x3E88BE0;
    private const ulong DefaultViewMatrix      = 0x3ED94E0;

    public static ulong EntityList      = DefaultEntityList;
    public static ulong LocalController = DefaultLocalController;
    public static ulong ViewMatrix      = DefaultViewMatrix;

    public static ulong RemoteEntityList;
    public static ulong RemoteLocalController;
    public static ulong RemoteViewMatrix;

    public static ulong CfgEntityList;
    public static ulong CfgLocalController;
    public static ulong CfgViewMatrix;

    public static int Stride     = 0x70;
    public static int Health     = 0x354;
    public static int TeamNum    = 0x3EF;
    public static int SceneNode  = 0x330;
    public static int AbsOrigin  = 0xC8;
    public static int Controller = 0x1050;
    public static int Designer   = 0x20;
    public static int ViewOffset = 0xA88;
    public static int ModelName  = -1;
    public static int ModelState = Offsets.ModelName - 0xA8;
    public static int BoneArray  = 0x80;

    public const int MinValidEntityChunks = 2;
    public const int MinValidIdentities = 3;
    public const int MinPlayerDesigners = 3;
    public const int MinResolvedOwners = 1;
    private const int MinStrongSingleChunkIdentities = 12;
    private const ulong ProbeOwnerHandleOffset = 0x51CUL;

    public enum CandidateRejectReason : byte
    {
        None = 0,
        Chunks = 1,
        Identities = 2,
        Designers = 3,
        Owner = 4
    }

    public static bool StrideAutoDetected;
    public static bool EntityListUsesHolderOffset;
    public static bool HasEntityListLayout;
    public static volatile bool ElValid;
    public static volatile bool LcValid;
    public static volatile bool VmValid;
    public static volatile string Status = "builtin";

    private struct ChunkLayoutProbeResult
    {
        public bool IsValid;
        public bool UsesHolderOffset;
        public ulong ChunkArray;
        public int DetectedStride;
        public int ValidChunks;
        public int ReadableIdentities;
        public int PlayerDesigners;
        public int CorePlayerDesigners;
        public int ResolvedOwners;
        public bool Slot0Valid;
        public string FirstDesigner;
    }

    private struct CachedChunkStats
    {
        public bool Valid;
        public int ReadableIdentities;
        public int PlayerDesigners;
        public int CorePlayerDesigners;
        public bool HasResolvedOwner;
    }

    private struct CachedDesignerInfo
    {
        public bool Readable;
        public bool PlayerOrNpc;
        public bool CorePlayerOrNpc;
        public string Preview;
    }

    private static readonly object ResolveLock = new object();
    private static readonly object PatternScanLock = new object();
    private static readonly object ChunkLayoutLock = new object();
    private static readonly byte[] _probePtrTable = new byte[64 * 8];
    private static readonly byte[] _probeU64Buf = new byte[8];
    private static readonly byte[] _probeU32Buf = new byte[4];
    private static readonly byte[] _strideProbeChunkBuf = new byte[65 * 0xA0];
    private static readonly HashSet<ulong> _probeSeenChunks = new HashSet<ulong>();
    private static readonly Dictionary<ulong, CachedChunkStats> _probeChunkCache = new Dictionary<ulong, CachedChunkStats>(32);
    private static readonly Dictionary<ulong, CachedDesignerInfo> _probeDesignerCache = new Dictionary<ulong, CachedDesignerInfo>(256);
    private static byte[] _probeChunkBuf;
    private static int _probeCacheStride;
    private static bool _cachedLayoutExpectsSlot0;
    private static int _cachedLayoutValidChunks = MinValidEntityChunks;
    private static volatile string resolvedElSrc, resolvedLcSrc, resolvedVmSrc;
    private static int _sessionAcceptedCandidates;
    private static int _sessionRejectedCandidates;
    private static int _rejectChunksCount;
    private static int _rejectIdentitiesCount;
    private static int _rejectDesignersCount;
    private static int _rejectOwnerCount;
    private static int _lastRejectReason;
    private static volatile string _firstChunkDesigner = "-";

    /// <summary>
    /// Returns the source used to resolve the active EntityList offset (cfg, builtin, remote, sig, or none).
    /// </summary>
    public static string EntityListSource
    {
        get
        {
            string src = resolvedElSrc;
            return (ElValid && !string.IsNullOrEmpty(src)) ? src : "none";
        }
    }

    /// <summary>
    /// Returns the source used to resolve the active LocalController offset (cfg, builtin, remote, sig, or none).
    /// </summary>
    public static string LocalControllerSource
    {
        get
        {
            string src = resolvedLcSrc;
            return (LcValid && !string.IsNullOrEmpty(src)) ? src : "none";
        }
    }

    public static int SessionAcceptedCandidates
    {
        get { return Interlocked.CompareExchange(ref _sessionAcceptedCandidates, 0, 0); }
    }

    public static int SessionRejectedCandidates
    {
        get { return Interlocked.CompareExchange(ref _sessionRejectedCandidates, 0, 0); }
    }

    public static int RejectChunksCount
    {
        get { return Interlocked.CompareExchange(ref _rejectChunksCount, 0, 0); }
    }

    public static int RejectIdentitiesCount
    {
        get { return Interlocked.CompareExchange(ref _rejectIdentitiesCount, 0, 0); }
    }

    public static int RejectDesignersCount
    {
        get { return Interlocked.CompareExchange(ref _rejectDesignersCount, 0, 0); }
    }

    public static int RejectOwnerCount
    {
        get { return Interlocked.CompareExchange(ref _rejectOwnerCount, 0, 0); }
    }

    public static CandidateRejectReason LastRejectReason
    {
        get { return (CandidateRejectReason)Interlocked.CompareExchange(ref _lastRejectReason, 0, 0); }
    }

    public static string FirstChunkDesigner
    {
        get { return _firstChunkDesigner; }
    }

    /// <summary>
    /// Resets per-session resolver counters, rejection breakdowns, and the cached first designer preview.
    /// </summary>
    public static void ResetSessionDiagnostics()
    {
        Interlocked.Exchange(ref _sessionAcceptedCandidates, 0);
        Interlocked.Exchange(ref _sessionRejectedCandidates, 0);
        Interlocked.Exchange(ref _rejectChunksCount, 0);
        Interlocked.Exchange(ref _rejectIdentitiesCount, 0);
        Interlocked.Exchange(ref _rejectDesignersCount, 0);
        Interlocked.Exchange(ref _rejectOwnerCount, 0);
        Interlocked.Exchange(ref _lastRejectReason, (int)CandidateRejectReason.None);
        _firstChunkDesigner = "-";
    }

    /// <summary>
    /// Records an EntityList candidate validation outcome along with the failing condition when rejected.
    /// </summary>
    private static void RecordEntityListCandidateResult(bool accepted, CandidateRejectReason rejectReason)
    {
        if (accepted)
        {
            Interlocked.Increment(ref _sessionAcceptedCandidates);
            return;
        }

        Interlocked.Increment(ref _sessionRejectedCandidates);
        Interlocked.Exchange(ref _lastRejectReason, (int)rejectReason);
        switch (rejectReason)
        {
            case CandidateRejectReason.Chunks:
                Interlocked.Increment(ref _rejectChunksCount);
                break;
            case CandidateRejectReason.Identities:
                Interlocked.Increment(ref _rejectIdentitiesCount);
                break;
            case CandidateRejectReason.Designers:
                Interlocked.Increment(ref _rejectDesignersCount);
                break;
            case CandidateRejectReason.Owner:
                Interlocked.Increment(ref _rejectOwnerCount);
                break;
        }
    }

    private static string FormatDesignerPreview(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return "<empty>";

        const int MaxLen = 24;
        int take = raw.Length > MaxLen ? MaxLen : raw.Length;
        char[] chars = new char[take];
        int n = 0;
        for (int i = 0; i < take; i++)
        {
            char c = raw[i];
            if (c >= 0x20 && c <= 0x7E)
                chars[n++] = c;
            else
                chars[n++] = '?';
        }
        return n > 0 ? new string(chars, 0, n) : "<empty>";
    }

    /// <summary>
    /// Records the first designer string observed while reading a chunk slot.
    /// </summary>
    public static void RecordFirstChunkDesigner(string rawName, bool alreadyFormatted)
    {
        string formatted = alreadyFormatted ? rawName : FormatDesignerPreview(rawName);
        if (string.IsNullOrEmpty(formatted))
            return;

        if (!string.Equals(formatted, "<empty>", StringComparison.Ordinal))
        {
            _firstChunkDesigner = formatted;
        }
        else if (string.Equals(_firstChunkDesigner, "-", StringComparison.Ordinal))
        {
            _firstChunkDesigner = formatted;
        }
    }

    private sealed class TimeoutWebClient : WebClient
    {
        private readonly int timeoutMs;

        public TimeoutWebClient(int timeoutMs)
        {
            this.timeoutMs = timeoutMs;
        }

        protected override WebRequest GetWebRequest(Uri address)
        {
            WebRequest req = base.GetWebRequest(address);
            if (req != null) req.Timeout = timeoutMs;
            return req;
        }
    }

    public static void ResetDefaults()
    {
        EntityList      = DefaultEntityList;
        LocalController = DefaultLocalController;
        ViewMatrix      = DefaultViewMatrix;
        RemoteEntityList      = 0;
        RemoteLocalController = 0;
        RemoteViewMatrix      = 0;
        CfgEntityList         = 0;
        CfgLocalController    = 0;
        CfgViewMatrix         = 0;
        Stride          = 0x70;
        Health          = 0x354;
        TeamNum         = 0x3EF;
        SceneNode       = 0x330;
        AbsOrigin       = 0xC8;
        Controller      = 0x1050;
        Designer        = 0x20;
        ViewOffset      = 0xA88;
        ModelName       = -1;
        ModelState      = Offsets.ModelName - 0xA8;
        BoneArray       = 0x80;
        StrideAutoDetected = false;
        ResetChunkLayoutCache();
        ElValid = false;
        LcValid = false;
        VmValid = false;
        resolvedElSrc = null;
        resolvedLcSrc = null;
        resolvedVmSrc = null;
        Status          = "builtin";
    }

    public static void Load(bool forceRemote = false)
    {
        lock (ResolveLock)
        {
            if (string.IsNullOrEmpty(resolvedElSrc) && !VmValid)
            {
                ResetDefaults();
            }
            else
            {
                RemoteEntityList = 0;
                RemoteLocalController = 0;
                RemoteViewMatrix = 0;
                CfgEntityList = 0;
                CfgLocalController = 0;
                CfgViewMatrix = 0;
            }

            bool downloaded = false;
            if (forceRemote || !Fresh())
            {
                downloaded = Refresh();
            }

            bool fromCache = Apply(CachePath, false);
            if (string.IsNullOrEmpty(resolvedElSrc) && !VmValid)
            {
                if (downloaded) Status = "remote";
                else if (fromCache && Status == "builtin") Status = "cache";
            }

            if (Apply(CfgPath, true))
            {
                if (string.IsNullOrEmpty(resolvedElSrc) && !VmValid)
                {
                    if (CfgEntityList != 0) EntityList = CfgEntityList;
                    if (CfgLocalController != 0) LocalController = CfgLocalController;
                    if (CfgViewMatrix != 0) ViewMatrix = CfgViewMatrix;
                    Status = (Status == "builtin") ? "cfg" : (Status + "+cfg");
                }
            }
        }
    }

    private static bool Fresh()
    {
        try
        {
            if (!File.Exists(CachePath)) return false;
            return (DateTime.UtcNow - File.GetLastWriteTimeUtc(CachePath)).TotalHours < 24;
        }
        catch { return false; }
    }

    public static bool Refresh()
    {
        try
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            using (TimeoutWebClient wc = new TimeoutWebClient(4000))
            {
                wc.Headers.Add("User-Agent", "overlay");
                string body = wc.DownloadString(Url);
                ulong el = Num(body, "dwEntityList", 0);
                ulong lc = Num(body, "dwLocalPlayerController", 0);
                ulong vm = Num(body, "dwViewMatrix", 0);
                if (el == 0 || lc == 0 || vm == 0)
                {
                    Status = "remote-empty";
                    return false;
                }

                File.WriteAllText(CachePath,
                    "entitylist=0x" + el.ToString("X") + Environment.NewLine
                    + "localcontroller=0x" + lc.ToString("X") + Environment.NewLine
                    + "viewmatrix=0x" + vm.ToString("X") + Environment.NewLine);
                Status = "remote";
                return true;
            }
        }
        catch
        {
            Status = "remote-fail";
            return false;
        }
    }

    private static bool ValidateEntityListSkipSame(
        ProcessMemory mem,
        ulong module,
        uint modSize,
        ulong rva,
        ulong skipPtrA,
        ulong skipPtrB,
        ulong skipPtrC,
        out ulong testedPtr,
        out int detectedStride)
    {
        testedPtr = 0;
        detectedStride = 0;
        if (rva == 0 || rva >= modSize)
        {
            RecordEntityListCandidateResult(false, CandidateRejectReason.Chunks);
            return false;
        }

        ulong list = mem.ReadPtr(module + rva);
        testedPtr = list;
        if ((skipPtrA != 0 && list == skipPtrA)
            || (skipPtrB != 0 && list == skipPtrB)
            || (skipPtrC != 0 && list == skipPtrC))
        {
            return false;
        }

        return ValidateEntityListPointer(mem, module, modSize, list, out detectedStride);
    }

    private static void RecordFailedListPtr(ulong testedPtr, ref ulong failA, ref ulong failB, ref ulong failC)
    {
        if (testedPtr == 0) return;
        if (failA == 0) { failA = testedPtr; return; }
        if (testedPtr == failA) return;
        if (failB == 0) { failB = testedPtr; return; }
        if (testedPtr == failB) return;
        if (failC == 0) failC = testedPtr;
    }

    private static bool TryResolveKnownEntityList(
        ProcessMemory mem,
        ulong module,
        uint modSize,
        ulong cfgEl,
        ulong remEl,
        ulong currEl,
        bool checkCurrentFirst,
        ulong skipFailedListPtr,
        out ulong resolvedEl,
        out int resolvedStride,
        out bool resolvedStrideAuto,
        out string elSrc)
    {
        resolvedEl = 0;
        resolvedStride = 0;
        resolvedStrideAuto = false;
        elSrc = null;

        ulong[] rvas = new ulong[4];
        string[] srcs = new string[4];
        int count = 0;

        if (checkCurrentFirst && currEl != 0)
        {
            rvas[count] = currEl;
            srcs[count++] = !string.IsNullOrEmpty(resolvedElSrc) ? resolvedElSrc : "sig";
        }
        if (cfgEl != 0)
        {
            rvas[count] = cfgEl;
            srcs[count++] = "cfg";
        }
        rvas[count] = DefaultEntityList;
        srcs[count++] = "builtin";
        if (remEl != 0)
        {
            rvas[count] = remEl;
            srcs[count++] = "remote";
        }
        if (!checkCurrentFirst && currEl != 0)
        {
            rvas[count] = currEl;
            srcs[count++] = !string.IsNullOrEmpty(resolvedElSrc) ? resolvedElSrc : "sig";
        }

        ulong failA = skipFailedListPtr;
        ulong failB = 0;
        ulong failC = 0;
        for (int i = 0; i < count; i++)
        {
            ulong rva = rvas[i];
            if (rva == 0) continue;
            bool dup = false;
            for (int p = 0; p < i; p++)
            {
                if (rvas[p] == rva) { dup = true; break; }
            }
            if (dup) continue;

            ulong testedPtr;
            int detectedStride;
            if (ValidateEntityListSkipSame(mem, module, modSize, rva, failA, failB, failC, out testedPtr, out detectedStride))
            {
                resolvedEl = rva;
                if (detectedStride > 0) { resolvedStride = detectedStride; resolvedStrideAuto = true; }
                elSrc = srcs[i];
                return true;
            }
            RecordFailedListPtr(testedPtr, ref failA, ref failB, ref failC);
        }

        return false;
    }

    private static bool TryResolveKnownLocalController(
        ProcessMemory mem,
        ulong module,
        ulong cfgLc,
        ulong remLc,
        ulong currLc,
        out ulong resolvedLc,
        out string lcSrc)
    {
        resolvedLc = 0;
        lcSrc = null;
        if (cfgLc != 0 && ValidateLocalControllerCandidate(mem, cfgLc, module)) { resolvedLc = cfgLc; lcSrc = "cfg"; return true; }
        if (ValidateLocalControllerCandidate(mem, DefaultLocalController, module)) { resolvedLc = DefaultLocalController; lcSrc = "builtin"; return true; }
        if (remLc != 0 && ValidateLocalControllerCandidate(mem, remLc, module)) { resolvedLc = remLc; lcSrc = "remote"; return true; }
        if (currLc != 0 && ValidateLocalControllerCandidate(mem, currLc, module))
        {
            resolvedLc = currLc;
            lcSrc = !string.IsNullOrEmpty(resolvedLcSrc) ? resolvedLcSrc : "sig";
            return true;
        }
        return false;
    }

    private static bool TryResolveKnownViewMatrix(
        ProcessMemory mem,
        ulong module,
        ulong cfgVm,
        ulong remVm,
        ulong currVm,
        out ulong resolvedVm,
        out string vmSrc)
    {
        resolvedVm = 0;
        vmSrc = null;
        if (cfgVm != 0 && ValidateViewMatrix(mem, module + cfgVm)) { resolvedVm = cfgVm; vmSrc = "cfg"; return true; }
        if (ValidateViewMatrix(mem, module + DefaultViewMatrix)) { resolvedVm = DefaultViewMatrix; vmSrc = "builtin"; return true; }
        if (remVm != 0 && ValidateViewMatrix(mem, module + remVm)) { resolvedVm = remVm; vmSrc = "remote"; return true; }
        if (currVm != 0 && ValidateViewMatrix(mem, module + currVm))
        {
            resolvedVm = currVm;
            vmSrc = !string.IsNullOrEmpty(resolvedVmSrc) ? resolvedVmSrc : "sig";
            return true;
        }
        return false;
    }

    /// <summary>
    /// Fast check of known candidate offsets (cfg, builtin, remote, or active sig RVA) without scanning module code.
    /// Rolls back to previous offsets when trial validation fails. Returns true if EntityList validated.
    /// </summary>
    public static bool ResolveQuick(ProcessMemory mem, ulong module, uint modSize, ulong skipFailedListPtr = 0)
    {
        if (mem == null || !mem.IsOpen || module == 0 || modSize == 0) return false;

        ulong cfgEl, remEl, currEl;
        ulong cfgLc, remLc, currLc;
        ulong cfgVm, remVm, currVm;

        lock (ResolveLock)
        {
            cfgEl = CfgEntityList;
            remEl = RemoteEntityList;
            currEl = ElValid ? EntityList : 0;
            cfgLc = CfgLocalController;
            remLc = RemoteLocalController;
            currLc = LcValid ? LocalController : 0;
            cfgVm = CfgViewMatrix;
            remVm = RemoteViewMatrix;
            currVm = VmValid ? ViewMatrix : 0;
        }

        string elSrc, lcSrc, vmSrc;
        ulong resolvedEl;
        int resolvedStride;
        bool resolvedStrideAuto;
        if (!TryResolveKnownEntityList(
                mem, module, modSize, cfgEl, remEl, currEl, false, skipFailedListPtr,
                out resolvedEl, out resolvedStride, out resolvedStrideAuto, out elSrc)
            && skipFailedListPtr != 0)
        {
            TryResolveKnownEntityList(
                mem, module, modSize, cfgEl, remEl, currEl, true, 0,
                out resolvedEl, out resolvedStride, out resolvedStrideAuto, out elSrc);
        }

        ulong resolvedLc;
        TryResolveKnownLocalController(mem, module, cfgLc, remLc, currLc, out resolvedLc, out lcSrc);

        ulong resolvedVm;
        TryResolveKnownViewMatrix(mem, module, cfgVm, remVm, currVm, out resolvedVm, out vmSrc);

        lock (ResolveLock)
        {
            if (elSrc != null)
            {
                EntityList = resolvedEl;
                if (resolvedStride > 0) Stride = resolvedStride;
                if (resolvedStrideAuto) StrideAutoDetected = true;
                ElValid = true;
                resolvedElSrc = elSrc;
            }
            if (lcSrc != null)
            {
                LocalController = resolvedLc;
                LcValid = true;
                resolvedLcSrc = lcSrc;
            }
            if (vmSrc != null)
            {
                ViewMatrix = resolvedVm;
                VmValid = true;
                resolvedVmSrc = vmSrc;
            }
            UpdateResolvedStatus();
            return elSrc != null;
        }
    }

    /// <summary>
    /// Validates candidate offsets against live process memory and falls back to signature scanning if needed.
    /// Commits only validated sources without rolling back already working offsets.
    /// </summary>
    public static void ResolveForProcess(ProcessMemory mem, ulong module, uint modSize)
    {
        if (mem == null || !mem.IsOpen || module == 0 || modSize == 0) return;

        lock (PatternScanLock)
        {
            ulong cfgEl, remEl, currEl;
            ulong cfgLc, remLc, currLc;
            ulong cfgVm, remVm, currVm;
            bool hadValidEl, hadValidLc, hadValidVm;

            lock (ResolveLock)
            {
                cfgEl = CfgEntityList;
                remEl = RemoteEntityList;
                currEl = EntityList;
                hadValidEl = ElValid && currEl != 0;
                cfgLc = CfgLocalController;
                remLc = RemoteLocalController;
                currLc = LocalController;
                hadValidLc = LcValid && currLc != 0;
                cfgVm = CfgViewMatrix;
                remVm = RemoteViewMatrix;
                currVm = ViewMatrix;
                hadValidVm = VmValid && currVm != 0;
            }

            List<ProcessMemory.CodeRegion> code = null;
            string elSrc = null, lcSrc = null, vmSrc = null;
            ulong resolvedEl = 0;
            int resolvedStride = 0;
            bool resolvedStrideAuto = false;
            ulong resolvedLc = 0;
            ulong resolvedVm = 0;

            // 1. EntityList: preserve already-validated working pointer before scanning module code
            if (!TryResolveKnownEntityList(
                    mem, module, modSize, cfgEl, remEl, hadValidEl ? currEl : 0, hadValidEl, 0,
                    out resolvedEl, out resolvedStride, out resolvedStrideAuto, out elSrc))
            {
                int detectedStride;
                code = mem.GetExecutableRegions(module, modSize);
                ulong foundEl = ScanEntityListPattern(mem, module, modSize, code, out detectedStride);
                if (foundEl != 0)
                {
                    resolvedEl = foundEl;
                    if (detectedStride > 0) { resolvedStride = detectedStride; resolvedStrideAuto = true; }
                    elSrc = "sig";
                }
            }

            if (elSrc != null)
            {
                lock (ResolveLock)
                {
                    EntityList = resolvedEl;
                    if (resolvedStride > 0) Stride = resolvedStride;
                    if (resolvedStrideAuto) StrideAutoDetected = true;
                    ElValid = true;
                    resolvedElSrc = elSrc;
                }
            }

            // 2. LocalController
            if (!TryResolveKnownLocalController(mem, module, cfgLc, remLc, hadValidLc ? currLc : 0, out resolvedLc, out lcSrc))
            {
                if (code == null) code = mem.GetExecutableRegions(module, modSize);
                ulong foundLc = ScanLocalControllerPattern(mem, module, modSize, code);
                if (foundLc != 0)
                {
                    resolvedLc = foundLc;
                    lcSrc = "sig";
                }
            }

            // 3. ViewMatrix
            if (!TryResolveKnownViewMatrix(mem, module, cfgVm, remVm, hadValidVm ? currVm : 0, out resolvedVm, out vmSrc))
            {
                if (code == null) code = mem.GetExecutableRegions(module, modSize);
                ulong foundVm = ScanViewMatrixPattern(mem, module, modSize, code);
                if (foundVm != 0)
                {
                    resolvedVm = foundVm;
                    vmSrc = "sig";
                }
            }

            lock (ResolveLock)
            {
                if (lcSrc != null)
                {
                    LocalController = resolvedLc;
                    LcValid = true;
                    resolvedLcSrc = lcSrc;
                }
                if (vmSrc != null)
                {
                    ViewMatrix = resolvedVm;
                    VmValid = true;
                    resolvedVmSrc = vmSrc;
                }
                UpdateResolvedStatus();
            }
        }
    }

    private static void UpdateResolvedStatus()
    {
        if (resolvedElSrc == null && resolvedLcSrc == null && resolvedVmSrc == null)
        {
            Status = "не найдены";
        }
        else if (resolvedElSrc == resolvedLcSrc && resolvedLcSrc == resolvedVmSrc && resolvedElSrc != null)
        {
            Status = resolvedElSrc;
        }
        else
        {
            Status = "EL:" + (resolvedElSrc ?? "?") + " LC:" + (resolvedLcSrc ?? "?") + " VM:" + (resolvedVmSrc ?? "?");
        }
    }

    /// <summary>
    /// Fast check of candidate LocalController RVAs without scanning module code.
    /// </summary>
    public static ulong ResolveLocalControllerOnly(ProcessMemory mem, ulong module, uint modSize)
    {
        if (mem == null || !mem.IsOpen || module == 0 || modSize == 0) return 0;

        lock (ResolveLock)
        {
            ulong resolvedLc;
            string lcSrc;
            if (TryResolveKnownLocalController(mem, module, CfgLocalController, RemoteLocalController, LcValid ? LocalController : 0, out resolvedLc, out lcSrc))
            {
                LocalController = resolvedLc;
                LcValid = true;
                resolvedLcSrc = lcSrc;
                UpdateResolvedStatus();
                return mem.ReadPtr(module + LocalController);
            }
            return 0;
        }
    }

    /// <summary>
    /// Marks LocalController RVA as currently valid and ensures resolvedLcSrc is populated for status display.
    /// </summary>
    public static void ConfirmLocalControllerRva()
    {
        lock (ResolveLock)
        {
            if (LocalController == 0) return;
            LcValid = true;
            if (string.IsNullOrEmpty(resolvedLcSrc) || resolvedLcSrc == "table" || resolvedLcSrc == "cache")
            {
                if (CfgLocalController != 0 && LocalController == CfgLocalController)
                    resolvedLcSrc = "cfg";
                else if (LocalController == DefaultLocalController)
                    resolvedLcSrc = "builtin";
                else if (RemoteLocalController != 0 && LocalController == RemoteLocalController)
                    resolvedLcSrc = "remote";
                else
                    resolvedLcSrc = "sig";
            }
            UpdateResolvedStatus();
        }
    }

    /// <summary>
    /// Records dynamic controller resolution source (e.g. table or cache) for status display.
    /// </summary>
    public static void ReportDynamicLocalController(string src, bool overrideStaleRva)
    {
        if (string.IsNullOrEmpty(src)) return;
        lock (ResolveLock)
        {
            LcValid = true;
            if (overrideStaleRva || string.IsNullOrEmpty(resolvedLcSrc) || resolvedLcSrc == "cache" || resolvedLcSrc == "table")
                resolvedLcSrc = src;
            UpdateResolvedStatus();
        }
    }

    /// <summary>
    /// Runs a single pattern scan for LocalController once the player is in a match.
    /// </summary>
    public static bool ScanLocalControllerOnce(ProcessMemory mem, ulong module, uint modSize)
    {
        if (mem == null || !mem.IsOpen || module == 0 || modSize == 0) return false;

        lock (ResolveLock)
        {
            List<ProcessMemory.CodeRegion> code = mem.GetExecutableRegions(module, modSize);
            ulong foundLc = ScanLocalControllerPattern(mem, module, modSize, code);
            if (foundLc != 0)
            {
                LocalController = foundLc;
                LcValid = true;
                resolvedLcSrc = "sig";
                UpdateResolvedStatus();
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Reads the 32-bit CEntityHandle (m_EHandle) from an entity's CEntityIdentity at +0x10.
    /// </summary>
    public static int ReadEntityHandle(ProcessMemory mem, ulong entityPtr)
    {
        if (mem == null || !ProcessMemory.IsValidUserAddress(entityPtr)) return 0;
        ulong identity = mem.ReadPtr(entityPtr + 0x10);
        if (!ProcessMemory.IsValidUserAddress(identity)) return 0;
        if (mem.ReadPtr(identity) != entityPtr) return 0;
        return mem.ReadInt(identity + 0x10);
    }

    public static bool ValidateEntityList(ProcessMemory mem, ulong module, uint modSize, ulong rva, out int detectedStride)
    {
        detectedStride = 0;
        if (rva == 0 || rva >= modSize)
        {
            RecordEntityListCandidateResult(false, CandidateRejectReason.Chunks);
            return false;
        }

        ulong list = mem.ReadPtr(module + rva);
        return ValidateEntityListPointer(mem, module, modSize, list, out detectedStride);
    }

    /// <summary>
    /// Clears the cached chunk-table layout flag so the next probe evaluates both variants.
    /// </summary>
    public static void ResetChunkLayoutCache()
    {
        lock (ChunkLayoutLock)
        {
            EntityListUsesHolderOffset = false;
            HasEntityListLayout = false;
            _cachedLayoutExpectsSlot0 = false;
            _cachedLayoutValidChunks = MinValidEntityChunks;
        }
    }

    /// <summary>
    /// Computes the chunk table base address from the entity list pointer using the given layout flag.
    /// </summary>
    public static ulong GetChunkArrayFromFlag(ulong listPtr, bool usesHolderOffset)
    {
        if (!ProcessMemory.IsValidUserAddress(listPtr)) return 0;
        return usesHolderOffset ? (listPtr + 0x10UL) : listPtr;
    }

    private static bool ReadU64Fast(ProcessMemory mem, ulong address, byte[] buf8, out ulong value)
    {
        value = 0;
        if (!mem.ReadBytes(address, buf8, 8)) return false;
        value = BitConverter.ToUInt64(buf8, 0);
        return true;
    }

    /// <summary>
    /// Reads an entity chunk buffer cleanly in one call and falls back to 4 KB page reads if trailing slots sit near a guard page.
    /// </summary>
    public static bool ReadChunkBytesSafe(ProcessMemory mem, ulong chunkAddr, byte[] buf, int totalBytes)
    {
        if (mem == null || !mem.IsOpen || !ProcessMemory.IsValidUserAddress(chunkAddr) || buf == null || totalBytes <= 0 || totalBytes > buf.Length)
            return false;

        if (mem.ReadBytes(chunkAddr, buf, totalBytes))
            return true;

        Array.Clear(buf, 0, totalBytes);
        const int PageSize = 0x1000;
        byte[] pageBuf = new byte[PageSize];
        bool anyRead = false;

        for (int off = 0; off < totalBytes; off += PageSize)
        {
            int slice = Math.Min(PageSize, totalBytes - off);
            if (mem.ReadBytes(chunkAddr + (ulong)off, pageBuf, slice))
            {
                Buffer.BlockCopy(pageBuf, 0, buf, off, slice);
                anyRead = true;
            }
        }
        return anyRead;
    }

    private static int DetectStrideForTable(
        ProcessMemory mem,
        byte[] ptrTable,
        int strideHint,
        bool allowStrideDetect,
        byte[] u64Buf)
    {
        int primary = (strideHint > 0 && strideHint <= 0x1000) ? strideHint : Stride;
        if (primary <= 0 || primary > 0x1000) primary = 0x70;
        if (!allowStrideDetect)
            return primary;

        int[] rawCandidates = new int[] { primary, 0x70, 0x78, 0x68, 0x80, 0x60, 0x88, 0x90, 0x98, 0xA0, 0x58, 0x50 };
        int[] uniqueCandidates = new int[rawCandidates.Length];
        int uniqueCount = 0;
        for (int i = 0; i < rawCandidates.Length; i++)
        {
            int st = rawCandidates[i];
            if (st <= 0 || st > 0xA0) continue;
            bool dup = false;
            for (int p = 0; p < uniqueCount; p++)
            {
                if (uniqueCandidates[p] == st) { dup = true; break; }
            }
            if (!dup)
                uniqueCandidates[uniqueCount++] = st;
        }
        if (uniqueCount == 0)
            return 0;

        int[] hits = new int[uniqueCount];
        const int MaxProbeChunks = 6;
        ulong[] seenChunks = new ulong[MaxProbeChunks];
        int probeCount = 0;

        for (int chunkIdx = 0; chunkIdx < 64 && probeCount < MaxProbeChunks; chunkIdx++)
        {
            ulong chunk = BitConverter.ToUInt64(ptrTable, chunkIdx * 8);
            if (!ProcessMemory.IsValidUserAddress(chunk)) continue;

            bool chunkDup = false;
            for (int k = 0; k < probeCount; k++)
            {
                if (seenChunks[k] == chunk) { chunkDup = true; break; }
            }
            if (chunkDup) continue;
            seenChunks[probeCount++] = chunk;

            if (!mem.ReadBytes(chunk, _strideProbeChunkBuf, _strideProbeChunkBuf.Length))
                continue;

            for (int si = 0; si < uniqueCount; si++)
            {
                int st = uniqueCandidates[si];
                for (int slot = 1; slot <= 64; slot++)
                {
                    int off = slot * st;
                    if (off + 8 > _strideProbeChunkBuf.Length) break;
                    ulong ent = BitConverter.ToUInt64(_strideProbeChunkBuf, off);
                    if (!ProcessMemory.IsValidUserAddress(ent)) continue;

                    ulong id;
                    if (!ReadU64Fast(mem, ent + 0x10UL, u64Buf, out id)) continue;
                    if (id == chunk + (ulong)off)
                    {
                        hits[si]++;
                        if (si == 0 && hits[0] >= 4)
                            return st;
                    }
                }
            }
        }

        int bestIdx = -1;
        int bestHits = 0;
        for (int si = 0; si < uniqueCount; si++)
        {
            if (hits[si] > bestHits)
            {
                bestHits = hits[si];
                bestIdx = si;
            }
        }
        return bestIdx >= 0 ? uniqueCandidates[bestIdx] : 0;
    }

    private static bool TryResolveOwnerFromChunkProbe(ProcessMemory mem, int currChunkIdx, int stride, ulong ent)
    {
        if (!mem.ReadBytes(ent + ProbeOwnerHandleOffset, _probeU32Buf, 4))
            return false;

        int ownerHandle = BitConverter.ToInt32(_probeU32Buf, 0);
        if (ownerHandle == 0 || ownerHandle == -1)
            return false;

        int ownerIdx = ownerHandle & 0x7FFF;
        if (ownerIdx <= 0)
            return false;

        int ownerChunkIdx = ownerIdx >> 9;
        if (ownerChunkIdx < 0 || ownerChunkIdx >= 64)
            return false;

        ulong ownerChunk = BitConverter.ToUInt64(_probePtrTable, ownerChunkIdx * 8);
        if (!ProcessMemory.IsValidUserAddress(ownerChunk))
            return false;

        int ownerSlot = ownerIdx & 0x1FF;
        int ownerOffset = ownerSlot * stride;
        ulong ownerSlotAddr = ownerChunk + (ulong)ownerOffset;

        ulong ownerEnt;
        if (ownerChunkIdx == currChunkIdx)
        {
            if (ownerOffset + 8 > _probeChunkBuf.Length)
                return false;
            ownerEnt = BitConverter.ToUInt64(_probeChunkBuf, ownerOffset);
        }
        else if (!ReadU64Fast(mem, ownerSlotAddr, _probeU64Buf, out ownerEnt))
        {
            return false;
        }

        if (!ProcessMemory.IsValidUserAddress(ownerEnt) || ownerEnt == ent)
            return false;

        ulong ownerId;
        return ReadU64Fast(mem, ownerEnt + 0x10UL, _probeU64Buf, out ownerId) && ownerId == ownerSlotAddr;
    }

    private static ChunkLayoutProbeResult EvaluateChunkLayoutVariant(
        ProcessMemory mem,
        ulong listPtr,
        bool usesHolderOffset,
        int strideHint,
        bool allowStrideDetect)
    {
        ChunkLayoutProbeResult res = new ChunkLayoutProbeResult();
        res.UsesHolderOffset = usesHolderOffset;

        ulong candidateBase = GetChunkArrayFromFlag(listPtr, usesHolderOffset);
        if (!ProcessMemory.IsValidUserAddress(candidateBase))
            return res;

        if (!mem.ReadBytes(candidateBase, _probePtrTable, _probePtrTable.Length))
            return res;

        _probeSeenChunks.Clear();
        for (int ci = 0; ci < 64; ci++)
        {
            ulong cptr = BitConverter.ToUInt64(_probePtrTable, ci * 8);
            if (ProcessMemory.IsValidUserAddress(cptr))
                _probeSeenChunks.Add(cptr);
        }
        if (_probeSeenChunks.Count < 1)
            return res;

        int st = DetectStrideForTable(mem, _probePtrTable, strideHint, allowStrideDetect, _probeU64Buf);
        if (st <= 0 || st > 0x1000)
            return res;

        int chunkSize = 512 * st;
        if (_probeChunkBuf == null || _probeChunkBuf.Length != chunkSize)
            _probeChunkBuf = new byte[chunkSize];

        _probeChunkCache.Clear();
        _probeCacheStride = st;

        int validChunks = 0;
        int readableIdentities = 0;
        int playerDesigners = 0;
        int corePlayerDesigners = 0;
        int resolvedOwners = 0;
        bool slot0Valid = false;
        bool capturedFirstDesigner = false;

        _probeSeenChunks.Clear();
        for (int chunkIdx = 0; chunkIdx < 64; chunkIdx++)
        {
            ulong chunk = BitConverter.ToUInt64(_probePtrTable, chunkIdx * 8);
            if (!ProcessMemory.IsValidUserAddress(chunk)) continue;
            if (!_probeSeenChunks.Add(chunk)) continue;

            CachedChunkStats stats;
            if (!_probeChunkCache.TryGetValue(chunk, out stats))
            {
                stats = new CachedChunkStats();
                if (ReadChunkBytesSafe(mem, chunk, _probeChunkBuf, chunkSize))
                {
                    for (int j = 0; j < 512; j++)
                    {
                        int at = j * st;
                        ulong ent = BitConverter.ToUInt64(_probeChunkBuf, at);
                        if (!ProcessMemory.IsValidUserAddress(ent)) continue;

                        ulong id;
                        if (!ReadU64Fast(mem, ent + 0x10UL, _probeU64Buf, out id)) continue;

                        ulong slotAddr = chunk + (ulong)at;
                        if (id != slotAddr) continue;

                        stats.Valid = true;
                        if (Designer >= 0)
                        {
                            ulong dptr = (Designer + 8 <= st)
                                ? BitConverter.ToUInt64(_probeChunkBuf, at + Designer)
                                : 0;
                            if (dptr == 0 && Designer + 8 > st)
                                ReadU64Fast(mem, id + (ulong)Designer, _probeU64Buf, out dptr);

                            if (ProcessMemory.IsValidUserAddress(dptr))
                            {
                                CachedDesignerInfo dInfo;
                                if (!_probeDesignerCache.TryGetValue(dptr, out dInfo))
                                {
                                    string dn = mem.ReadName(dptr, 48);
                                    dInfo.Readable = IsReadableDesignerName(dn);
                                    dInfo.CorePlayerOrNpc = dInfo.Readable && IsCorePlayerOrNpcDesigner(dn);
                                    dInfo.PlayerOrNpc = dInfo.Readable && IsPlayerOrNpcDesigner(dn);
                                    dInfo.Preview = FormatDesignerPreview(dn);
                                    _probeDesignerCache[dptr] = dInfo;
                                }
                                if (!capturedFirstDesigner)
                                {
                                    capturedFirstDesigner = true;
                                    res.FirstDesigner = dInfo.Preview;
                                }
                                if (dInfo.Readable)
                                    stats.ReadableIdentities++;
                                if (dInfo.CorePlayerOrNpc)
                                    stats.CorePlayerDesigners++;
                                if (dInfo.PlayerOrNpc)
                                    stats.PlayerDesigners++;
                            }
                        }

                        if (!stats.HasResolvedOwner && resolvedOwners == 0)
                        {
                            if (TryResolveOwnerFromChunkProbe(mem, chunkIdx, st, ent))
                                stats.HasResolvedOwner = true;
                        }
                    }
                }
                _probeChunkCache[chunk] = stats;
            }

            if (stats.Valid)
            {
                validChunks++;
                readableIdentities += stats.ReadableIdentities;
                playerDesigners += stats.PlayerDesigners;
                corePlayerDesigners += stats.CorePlayerDesigners;
                if (stats.HasResolvedOwner)
                    resolvedOwners++;
                if (chunkIdx == 0)
                    slot0Valid = true;
            }
        }

        res.ChunkArray = candidateBase;
        res.DetectedStride = st;
        res.ValidChunks = validChunks;
        res.ReadableIdentities = readableIdentities;
        res.PlayerDesigners = playerDesigners;
        res.CorePlayerDesigners = corePlayerDesigners;
        res.ResolvedOwners = resolvedOwners;
        res.Slot0Valid = slot0Valid;
        bool enoughChunks = (validChunks >= MinValidEntityChunks)
            || (validChunks >= 1 && readableIdentities >= MinStrongSingleChunkIdentities && corePlayerDesigners >= 1);
        bool ownerOk = (resolvedOwners >= MinResolvedOwners)
            || (readableIdentities >= MinStrongSingleChunkIdentities && corePlayerDesigners >= 2);
        res.IsValid = enoughChunks
            && (readableIdentities >= MinValidIdentities)
            && (playerDesigners >= MinPlayerDesigners)
            && (corePlayerDesigners >= 1)
            && ownerOk;
        return res;
    }

    private static bool IsBetterChunkLayout(ChunkLayoutProbeResult a, ChunkLayoutProbeResult b)
    {
        if (a.IsValid != b.IsValid) return a.IsValid;
        if (a.ValidChunks != b.ValidChunks) return a.ValidChunks > b.ValidChunks;
        if (a.ReadableIdentities != b.ReadableIdentities) return a.ReadableIdentities > b.ReadableIdentities;
        if (a.PlayerDesigners != b.PlayerDesigners) return a.PlayerDesigners > b.PlayerDesigners;
        if (a.CorePlayerDesigners != b.CorePlayerDesigners) return a.CorePlayerDesigners > b.CorePlayerDesigners;
        if (a.ResolvedOwners != b.ResolvedOwners) return a.ResolvedOwners > b.ResolvedOwners;
        if (a.Slot0Valid != b.Slot0Valid) return a.Slot0Valid;
        return a.UsesHolderOffset && !b.UsesHolderOffset;
    }

    private static CandidateRejectReason DetermineRejectReason(ref ChunkLayoutProbeResult best)
    {
        bool enoughChunks = (best.ValidChunks >= MinValidEntityChunks)
            || (best.ValidChunks >= 1 && best.ReadableIdentities >= MinStrongSingleChunkIdentities && best.CorePlayerDesigners >= 1);
        if (!enoughChunks)
            return CandidateRejectReason.Chunks;
        if (best.ReadableIdentities < MinValidIdentities)
            return CandidateRejectReason.Identities;
        if (best.PlayerDesigners < MinPlayerDesigners || best.CorePlayerDesigners < 1)
            return CandidateRejectReason.Designers;
        if (best.ResolvedOwners < MinResolvedOwners && !(best.ReadableIdentities >= MinStrongSingleChunkIdentities && best.CorePlayerDesigners >= 2))
            return CandidateRejectReason.Owner;
        return CandidateRejectReason.None;
    }

    private static ChunkLayoutProbeResult ProbeBothChunkLayoutsLocked(
        ProcessMemory mem,
        ulong listPtr,
        int strideHint,
        bool allowStrideDetect)
    {
        _probeChunkCache.Clear();
        _probeDesignerCache.Clear();
        _probeCacheStride = 0;

        ChunkLayoutProbeResult direct = EvaluateChunkLayoutVariant(mem, listPtr, false, strideHint, allowStrideDetect);
        ChunkLayoutProbeResult holder = EvaluateChunkLayoutVariant(mem, listPtr, true, strideHint, allowStrideDetect);
        ChunkLayoutProbeResult best = IsBetterChunkLayout(holder, direct) ? holder : direct;
        string bestDesigner = !string.IsNullOrEmpty(best.FirstDesigner)
            ? best.FirstDesigner
            : (!string.IsNullOrEmpty(holder.FirstDesigner) ? holder.FirstDesigner : direct.FirstDesigner);
        if (!string.IsNullOrEmpty(bestDesigner))
            RecordFirstChunkDesigner(bestDesigner, true);
        return best;
    }

    private static bool QuickVerifyPointerTableMinChunks(
        ProcessMemory mem,
        ulong chunkArray,
        int minValidChunks)
    {
        if (!ProcessMemory.IsValidUserAddress(chunkArray))
            return false;
        if (!mem.ReadBytes(chunkArray, _probePtrTable, _probePtrTable.Length))
            return false;

        int validChunks = 0;
        for (int chunkIdx = 0; chunkIdx < 64; chunkIdx++)
        {
            ulong chunk = BitConverter.ToUInt64(_probePtrTable, chunkIdx * 8);
            if (!ProcessMemory.IsValidUserAddress(chunk))
                continue;

            validChunks++;
            if (validChunks >= minValidChunks)
                return true;
        }

        return false;
    }

    private static bool QuickVerifyLayoutMinChunks(
        ProcessMemory mem,
        ulong chunkArray,
        int stride,
        int minValidChunks,
        out bool slot0Valid)
    {
        slot0Valid = false;
        if (!ProcessMemory.IsValidUserAddress(chunkArray)) return false;
        if (stride <= 0 || stride > 0x1000) stride = 0x70;
        if (!mem.ReadBytes(chunkArray, _probePtrTable, _probePtrTable.Length))
            return false;

        int chunkSize = 512 * stride;
        if (_probeChunkBuf == null || _probeChunkBuf.Length != chunkSize)
            _probeChunkBuf = new byte[chunkSize];

        int validChunks = 0;
        int readableCount = 0;
        bool hasReadable = (Designer < 0);
        bool capturedFirstDesigner = false;

        for (int chunkIdx = 0; chunkIdx < 64; chunkIdx++)
        {
            ulong chunk = BitConverter.ToUInt64(_probePtrTable, chunkIdx * 8);
            if (!ProcessMemory.IsValidUserAddress(chunk)) continue;
            if (!ReadChunkBytesSafe(mem, chunk, _probeChunkBuf, chunkSize)) continue;

            bool chunkValid = false;
            for (int j = 0; j < 512; j++)
            {
                int at = j * stride;
                ulong ent = BitConverter.ToUInt64(_probeChunkBuf, at);
                if (!ProcessMemory.IsValidUserAddress(ent)) continue;

                ulong id;
                if (!ReadU64Fast(mem, ent + 0x10UL, _probeU64Buf, out id)) continue;

                ulong slotAddr = chunk + (ulong)at;
                if (id != slotAddr) continue;

                chunkValid = true;
                if (Designer >= 0)
                {
                    ulong dptr = (Designer + 8 <= stride)
                        ? BitConverter.ToUInt64(_probeChunkBuf, at + Designer)
                        : 0;
                    if (dptr == 0 && Designer + 8 > stride)
                        ReadU64Fast(mem, id + (ulong)Designer, _probeU64Buf, out dptr);
                    if (ProcessMemory.IsValidUserAddress(dptr))
                    {
                        string dn = mem.ReadName(dptr, 48);
                        if (!capturedFirstDesigner)
                        {
                            capturedFirstDesigner = true;
                            RecordFirstChunkDesigner(dn, false);
                        }
                        if (IsReadableDesignerName(dn))
                        {
                            hasReadable = true;
                            readableCount++;
                        }
                    }
                }

                if (chunkValid && hasReadable && readableCount >= 4)
                    break;
            }

            if (chunkValid)
            {
                validChunks++;
                if (chunkIdx == 0)
                    slot0Valid = true;
            }

            if (validChunks >= minValidChunks && hasReadable && (!_cachedLayoutExpectsSlot0 || slot0Valid))
                return true;
        }

        return hasReadable && (validChunks >= minValidChunks || (validChunks >= 1 && readableCount >= 8 && slot0Valid));
    }

    /// <summary>
    /// Checks cached entity list liveness: reads only the chunk pointer table on normal frames (min 2 valid chunk pointers or 1 on low-entity lobbies),
    /// and runs full chunk content verification/layout fallback only when deep checking is allowed.
    /// </summary>
    public static bool CheckCachedEntityListAlive(
        ProcessMemory mem,
        ulong listPtr,
        int strideHint,
        bool allowDeepCheck,
        out ulong chunkArray,
        out int detectedStride,
        out bool cheapPassed,
        out bool performedDeepScan)
    {
        chunkArray = 0;
        detectedStride = 0;
        cheapPassed = false;
        performedDeepScan = false;
        if (mem == null || !mem.IsOpen || !ProcessMemory.IsValidUserAddress(listPtr))
            return false;

        lock (ChunkLayoutLock)
        {
            if (HasEntityListLayout)
            {
                int st = (strideHint > 0 && strideHint <= 0x1000) ? strideHint : Stride;
                if (st <= 0 || st > 0x1000) st = 0x70;
                ulong fastChunk = GetChunkArrayFromFlag(listPtr, EntityListUsesHolderOffset);
                int requiredCheapChunks = (_cachedLayoutValidChunks <= 1) ? 1 : MinValidEntityChunks;
                cheapPassed = QuickVerifyPointerTableMinChunks(mem, fastChunk, requiredCheapChunks);

                if (!allowDeepCheck)
                {
                    if (!cheapPassed)
                        return false;
                    chunkArray = fastChunk;
                    detectedStride = st;
                    return true;
                }

                performedDeepScan = true;
                bool slot0Valid;
                if (cheapPassed
                    && QuickVerifyLayoutMinChunks(mem, fastChunk, st, MinValidEntityChunks, out slot0Valid))
                {
                    chunkArray = fastChunk;
                    detectedStride = st;
                    return true;
                }
            }
            else if (!allowDeepCheck)
            {
                return false;
            }

            performedDeepScan = true;
            ChunkLayoutProbeResult best = ProbeBothChunkLayoutsLocked(mem, listPtr, strideHint, true);
            if (!best.IsValid)
            {
                HasEntityListLayout = false;
                _cachedLayoutExpectsSlot0 = false;
                _cachedLayoutValidChunks = MinValidEntityChunks;
                cheapPassed = false;
                Interlocked.Exchange(ref _lastRejectReason, (int)DetermineRejectReason(ref best));
                return false;
            }

            EntityListUsesHolderOffset = best.UsesHolderOffset;
            HasEntityListLayout = true;
            _cachedLayoutExpectsSlot0 = best.Slot0Valid;
            _cachedLayoutValidChunks = Math.Max(1, best.ValidChunks);
            chunkArray = best.ChunkArray;
            detectedStride = best.DetectedStride;
            int minCheap = (_cachedLayoutValidChunks <= 1) ? 1 : MinValidEntityChunks;
            cheapPassed = QuickVerifyPointerTableMinChunks(mem, chunkArray, minCheap);
            return true;
        }
    }

    /// <summary>
    /// Resolves and validates the chunk pointer table for a scan pass, testing both layouts when requested or when the cached flag yields insufficient valid chunks.
    /// </summary>
    public static bool ResolveChunkArrayForPass(
        ProcessMemory mem,
        ulong listPtr,
        int strideHint,
        bool forceEvaluateBoth,
        bool allowStrideDetect,
        out ulong chunkArray,
        out int detectedStride,
        out int validChunks,
        out int readableIdentities)
    {
        chunkArray = 0;
        detectedStride = 0;
        validChunks = 0;
        readableIdentities = 0;
        if (mem == null || !mem.IsOpen || !ProcessMemory.IsValidUserAddress(listPtr))
            return false;

        lock (ChunkLayoutLock)
        {
            if (!forceEvaluateBoth && HasEntityListLayout)
            {
                _probeChunkCache.Clear();
                _probeDesignerCache.Clear();
                _probeCacheStride = 0;

                ChunkLayoutProbeResult cachedRes = EvaluateChunkLayoutVariant(
                    mem,
                    listPtr,
                    EntityListUsesHolderOffset,
                    strideHint,
                    false);
                if (cachedRes.IsValid)
                {
                    if (!string.IsNullOrEmpty(cachedRes.FirstDesigner))
                        RecordFirstChunkDesigner(cachedRes.FirstDesigner, true);
                    _cachedLayoutExpectsSlot0 = cachedRes.Slot0Valid;
                    _cachedLayoutValidChunks = Math.Max(1, cachedRes.ValidChunks);
                    chunkArray = cachedRes.ChunkArray;
                    detectedStride = cachedRes.DetectedStride;
                    validChunks = cachedRes.ValidChunks;
                    readableIdentities = cachedRes.ReadableIdentities;
                    return true;
                }
            }

            ChunkLayoutProbeResult best = ProbeBothChunkLayoutsLocked(mem, listPtr, strideHint, allowStrideDetect);
            if (!best.IsValid && !allowStrideDetect)
                best = ProbeBothChunkLayoutsLocked(mem, listPtr, strideHint, true);

            validChunks = best.ValidChunks;
            readableIdentities = best.ReadableIdentities;
            if (!best.IsValid)
            {
                HasEntityListLayout = false;
                _cachedLayoutExpectsSlot0 = false;
                _cachedLayoutValidChunks = MinValidEntityChunks;
                return false;
            }

            EntityListUsesHolderOffset = best.UsesHolderOffset;
            HasEntityListLayout = true;
            _cachedLayoutExpectsSlot0 = best.Slot0Valid;
            _cachedLayoutValidChunks = Math.Max(1, best.ValidChunks);
            chunkArray = best.ChunkArray;
            detectedStride = best.DetectedStride;
            return true;
        }
    }

    public static bool ValidateEntityListPointer(ProcessMemory mem, ulong module, uint modSize, ulong list, out int detectedStride)
    {
        ulong chunkArray;
        return ValidateEntityListPointer(mem, module, modSize, list, true, out detectedStride, out chunkArray);
    }

    public static bool ValidateEntityListPointer(
        ProcessMemory mem,
        ulong module,
        uint modSize,
        ulong list,
        bool commitLayout,
        out int detectedStride,
        out ulong chunkArray)
    {
        detectedStride = 0;
        chunkArray = 0;
        if (mem == null || !mem.IsOpen || !ProcessMemory.IsValidUserAddress(list))
        {
            RecordEntityListCandidateResult(false, CandidateRejectReason.Chunks);
            return false;
        }

        lock (ChunkLayoutLock)
        {
            bool prevUsesHolder = EntityListUsesHolderOffset;
            bool prevHasLayout = HasEntityListLayout;
            bool prevExpectsSlot0 = _cachedLayoutExpectsSlot0;

            ChunkLayoutProbeResult best = ProbeBothChunkLayoutsLocked(mem, list, Stride, true);
            if (!best.IsValid)
            {
                EntityListUsesHolderOffset = prevUsesHolder;
                HasEntityListLayout = prevHasLayout;
                _cachedLayoutExpectsSlot0 = prevExpectsSlot0;
                RecordEntityListCandidateResult(false, DetermineRejectReason(ref best));
                return false;
            }

            chunkArray = best.ChunkArray;
            detectedStride = best.DetectedStride;
            if (commitLayout)
            {
                EntityListUsesHolderOffset = best.UsesHolderOffset;
                HasEntityListLayout = true;
                _cachedLayoutExpectsSlot0 = best.Slot0Valid;
                _cachedLayoutValidChunks = Math.Max(1, best.ValidChunks);
            }
            else
            {
                EntityListUsesHolderOffset = prevUsesHolder;
                HasEntityListLayout = prevHasLayout;
                _cachedLayoutExpectsSlot0 = prevExpectsSlot0;
            }
            RecordEntityListCandidateResult(true, CandidateRejectReason.None);
            return true;
        }
    }

    /// <summary>
    /// Fast check of candidate ViewMatrix RVAs without touching EntityList diagnostics.
    /// </summary>
    public static bool ResolveViewMatrixOnly(ProcessMemory mem, ulong module, uint modSize)
    {
        if (mem == null || !mem.IsOpen || module == 0 || modSize == 0) return false;

        lock (ResolveLock)
        {
            ulong resolvedVm;
            string vmSrc;
            if (TryResolveKnownViewMatrix(mem, module, CfgViewMatrix, RemoteViewMatrix, VmValid ? ViewMatrix : 0, out resolvedVm, out vmSrc))
            {
                ViewMatrix = resolvedVm;
                VmValid = true;
                resolvedVmSrc = vmSrc;
                UpdateResolvedStatus();
                return true;
            }
            return false;
        }
    }

    public static bool IsCorePlayerOrNpcDesigner(string s)
    {
        if (string.IsNullOrEmpty(s))
            return false;
        return s.IndexOf("player", StringComparison.OrdinalIgnoreCase) >= 0
            || s.IndexOf("hero", StringComparison.OrdinalIgnoreCase) >= 0
            || s.IndexOf("citadel_player", StringComparison.OrdinalIgnoreCase) >= 0
            || s.IndexOf("npc", StringComparison.OrdinalIgnoreCase) >= 0
            || s.IndexOf("dummy", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public static bool IsPlayerOrNpcDesigner(string s)
    {
        if (string.IsNullOrEmpty(s))
            return false;
        return IsCorePlayerOrNpcDesigner(s)
            || s.IndexOf("citadel_ability", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public static bool IsReadableDesignerName(string s)
    {
        if (string.IsNullOrEmpty(s) || s.Length < 3 || s.Length > 64) return false;
        int letters = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))
            {
                letters++;
            }
            else if (!((c >= '0' && c <= '9') || c == '_' || c == '.' || c == '/' || c == ':' || c == '-'))
            {
                return false;
            }
        }
        return letters >= 2;
    }

    private static bool ValidateLocalControllerCandidate(ProcessMemory mem, ulong rva, ulong module)
    {
        return ValidateLocalController(mem, rva, module);
    }

    public static bool ValidateLocalController(ProcessMemory mem, ulong rva, ulong module)
    {
        if (rva == 0) return false;
        ulong ctrl = mem.ReadPtr(module + rva);
        if (!ProcessMemory.IsValidUserAddress(ctrl)) return false;
        ulong identity = mem.ReadPtr(ctrl + 0x10);
        if (!ProcessMemory.IsValidUserAddress(identity)) return false;
        if (mem.ReadPtr(identity) != ctrl) return false;
        ulong designerPtr = mem.ReadPtr(identity + (ulong)Designer);
        if (!ProcessMemory.IsValidUserAddress(designerPtr)) return false;
        string designer = mem.ReadName(designerPtr, 48);
        return designer.IndexOf("player_controller", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public static bool IsValidViewMatrixArray(float[] m)
    {
        if (m == null || m.Length < 16) return false;
        int nonZero = 0;
        for (int i = 0; i < 16; i++)
        {
            float v = m[i];
            if (float.IsNaN(v) || float.IsInfinity(v)) return false;
            float av = Math.Abs(v);
            if (av > 200000f) return false;
            if (av > 0f && av < 1e-20f) return false;
            if (av > 1e-5f) nonZero++;
        }
        float wRowSum = Math.Abs(m[12]) + Math.Abs(m[13]) + Math.Abs(m[14]) + Math.Abs(m[15]);
        return nonZero >= 4 && wRowSum > 1e-5f;
    }

    public static bool ValidateViewMatrix(ProcessMemory mem, ulong addr)
    {
        float[] m = mem.ReadMatrix(addr);
        return IsValidViewMatrixArray(m);
    }

    private static ulong ScanEntityListPattern(ProcessMemory mem, ulong module, uint modSize, List<ProcessMemory.CodeRegion> code, out int detectedStride)
    {
        detectedStride = 0;
        string[] patterns = new string[]
        {
            "48 8B 0D ? ? ? ? 48 89 7C 24 ? 8B FA C1 EB",
            "48 8B 1D ? ? ? ? 48 89 1D",
            "48 8B 0D ? ? ? ? 48 8D 94 24 ? ? ? ? 33 DB",
            "48 8B 0D ? ? ? ? 8B D3 E8",
            "48 8B 0D ? ? ? ? 48 85 C9 74 ? 48 8B 01",
            "4C 8B 0D ? ? ? ? 48 85 C9",
            "48 8B 0D ? ? ? ? 48 85 C9 74 ? 48 8B 41",
            "48 8B 05 ? ? ? ? 48 85 C0 74 ? 48 8B 40",
            "48 8B 0D ? ? ? ? 8B D7",
            "48 8B 0D ? ? ? ? 8B D6",
            "48 8B 1D ? ? ? ? 48 85 DB 74",
            "48 8B 05 ? ? ? ? 48 89 7C 24 ? 8B",
            "48 8B 0D ? ? ? ? 48 8B 01 FF 50"
        };

        HashSet<ulong> testedRvas = new HashSet<ulong>();
        HashSet<ulong> testedPtrs = new HashSet<ulong>();
        for (int p = 0; p < patterns.Length; p++)
        {
            List<ulong> hits = mem.FindPattern(code, patterns[p], 64);
            for (int h = 0; h < hits.Count; h++)
            {
                ulong rva = mem.ResolveRipRva(module, modSize, hits[h], 3, 7);
                if (rva == 0 || !testedRvas.Add(rva)) continue;
                ulong ptr = mem.ReadPtr(module + rva);
                if (!ProcessMemory.IsValidUserAddress(ptr) || !testedPtrs.Add(ptr)) continue;
                if (ValidateEntityListPointer(mem, module, modSize, ptr, out detectedStride))
                    return rva;
            }
        }
        return 0;
    }

    private static void CollectControllersFromChunk0(ProcessMemory mem, ulong chunkArray, int st, List<ulong> ctrls)
    {
        if (!ProcessMemory.IsValidUserAddress(chunkArray)) return;
        ulong chunk0 = mem.ReadPtr(chunkArray);
        if (!ProcessMemory.IsValidUserAddress(chunk0)) return;

        if (st <= 0 || st > 0x1000) st = 0x70;
        byte[] buf = new byte[129 * st];
        if (!ReadChunkBytesSafe(mem, chunk0, buf, buf.Length)) return;

        byte[] localU64Buf = new byte[8];
        for (int j = 1; j <= 128; j++)
        {
            int at = j * st;
            ulong ce = BitConverter.ToUInt64(buf, at);
            if (!ProcessMemory.IsValidUserAddress(ce)) continue;

            ulong id;
            if (!ReadU64Fast(mem, ce + 0x10UL, localU64Buf, out id) || id != chunk0 + (ulong)at)
                continue;

            if (Designer >= 0)
            {
                ulong dp = (Designer + 8 <= st)
                    ? BitConverter.ToUInt64(buf, at + Designer)
                    : 0;
                if (dp == 0 && Designer + 8 > st)
                    ReadU64Fast(mem, id + (ulong)Designer, localU64Buf, out dp);
                if (!ProcessMemory.IsValidUserAddress(dp)) continue;
                string dn = mem.ReadName(dp, 48);
                if (dn.IndexOf("player_controller", StringComparison.OrdinalIgnoreCase) >= 0)
                    ctrls.Add(ce);
            }
        }
    }

    public static List<ulong> CollectPlayerControllers(ProcessMemory mem, ulong module, uint modSize)
    {
        return CollectPlayerControllers(mem, module, modSize, 0);
    }

    public static List<ulong> CollectPlayerControllers(ProcessMemory mem, ulong module, uint modSize, ulong chunkArrayHint)
    {
        List<ulong> ctrls = new List<ulong>(16);
        int st = Stride > 0 ? Stride : 0x70;

        if (ProcessMemory.IsValidUserAddress(chunkArrayHint))
        {
            CollectControllersFromChunk0(mem, chunkArrayHint, st, ctrls);
            if (ctrls.Count > 0)
                return ctrls;
        }

        if (EntityList == 0) return ctrls;

        ulong list = mem.ReadPtr(module + EntityList);
        if (!ProcessMemory.IsValidUserAddress(list)) return ctrls;

        ulong chunkArray;
        int detectedStride, validChunks, readable;
        if (!ResolveChunkArrayForPass(mem, list, st, !HasEntityListLayout, false, out chunkArray, out detectedStride, out validChunks, out readable))
            return ctrls;

        if (detectedStride > 0) st = detectedStride;
        CollectControllersFromChunk0(mem, chunkArray, st, ctrls);

        if (ctrls.Count == 0 && ResolveChunkArrayForPass(mem, list, st, true, false, out chunkArray, out detectedStride, out validChunks, out readable))
        {
            if (detectedStride > 0) st = detectedStride;
            CollectControllersFromChunk0(mem, chunkArray, st, ctrls);
        }
        return ctrls;
    }

    public static bool VerifyUniqueLocalController(ProcessMemory mem, ulong candCtrl, List<ulong> allCtrls)
    {
        if (allCtrls == null || allCtrls.Count == 0) return false;
        if (allCtrls.Count == 1) return allCtrls[0] == candCtrl;

        bool inList = false;
        for (int i = 0; i < allCtrls.Count; i++)
        {
            if (allCtrls[i] == candCtrl) { inList = true; break; }
        }
        if (!inList) return false;

        const int startOff = 0x400;
        const int scanLen = 0x600;
        byte[] candBuf = new byte[scanLen];
        if (!mem.ReadBytes(candCtrl + startOff, candBuf, scanLen)) return false;

        List<byte[]> others = new List<byte[]>(allCtrls.Count);
        for (int i = 0; i < allCtrls.Count; i++)
        {
            if (allCtrls[i] == candCtrl) continue;
            byte[] ob = new byte[scanLen];
            if (mem.ReadBytes(allCtrls[i] + startOff, ob, scanLen)) others.Add(ob);
        }
        if (others.Count == 0) return false;

        for (int off = 0; off < scanLen; off++)
        {
            if (candBuf[off] != 1) continue;
            bool unique = true;
            for (int k = 0; k < others.Count; k++)
            {
                if (others[k][off] != 0) { unique = false; break; }
            }
            if (unique) return true;
        }
        return false;
    }

    private static bool TryAcceptLocalControllerCandidate(ProcessMemory mem, ulong module, ulong rva, List<ulong> allCtrls)
    {
        if (!ValidateLocalController(mem, rva, module))
            return false;
        ulong candCtrl = mem.ReadPtr(module + rva);
        return VerifyUniqueLocalController(mem, candCtrl, allCtrls);
    }

    private static ulong ScanLocalControllerPattern(ProcessMemory mem, ulong module, uint modSize, List<ProcessMemory.CodeRegion> code)
    {
        List<ulong> allCtrls = CollectPlayerControllers(mem, module, modSize);
        if (allCtrls.Count == 0) return 0;

        // 1. Fast scan of writable .data sections for global pointers pointing to a player_controller
        HashSet<ulong> ctrlSet = new HashSet<ulong>(allCtrls);
        List<ProcessMemory.CodeRegion> dataRegs = mem.GetWritableDataRegions(module, modSize);
        List<ulong> dataRvas = mem.FindPointerRvas(module, dataRegs, ctrlSet, 64);
        for (int i = 0; i < dataRvas.Count; i++)
        {
            ulong rva = dataRvas[i];
            if (TryAcceptLocalControllerCandidate(mem, module, rva, allCtrls))
                return rva;
        }

        // 2. Specific RIP-relative .text signatures across executable code
        string[] patterns = new string[]
        {
            "48 8B 05 ? ? ? ? 48 85 C0 0F 84 ? ? ? ? 83 FF",
            "48 8B 05 ? ? ? ? 48 85 C0 74 4F",
            "48 8B 05 ? ? ? ? 48 85 C0 74",
            "48 8B 0D ? ? ? ? 48 85 C9 74",
            "48 8B 1D ? ? ? ? 48 85 DB 74",
            "48 8B 05 ? ? ? ? 48 85 C0 0F 84"
        };

        for (int p = 0; p < patterns.Length; p++)
        {
            int limit = p < 2 ? 32 : 256;
            List<ulong> hits = mem.FindPattern(code, patterns[p], limit);
            for (int h = 0; h < hits.Count; h++)
            {
                ulong rva = mem.ResolveRipRva(module, modSize, hits[h], 3, 7);
                if (rva != 0 && TryAcceptLocalControllerCandidate(mem, module, rva, allCtrls))
                    return rva;
            }
        }
        return 0;
    }

    private static ulong ScanViewMatrixPattern(ProcessMemory mem, ulong module, uint modSize, List<ProcessMemory.CodeRegion> code)
    {
        string[] patterns = new string[]
        {
            "48 8D 0D ? ? ? ? 48 C1 E0 06",
            "48 8D 05 ? ? ? ? 48 C1 E0 06",
            "48 8D 05 ? ? ? ? 48 8B D3 4C 8D 05",
            "48 8D 05 ? ? ? ? 48 8D 4D",
            "48 8D 0D ? ? ? ? 48 8B"
        };

        for (int p = 0; p < patterns.Length; p++)
        {
            List<ulong> hits = mem.FindPattern(code, patterns[p], 16);
            for (int h = 0; h < hits.Count; h++)
            {
                ulong rva = mem.ResolveRipRva(module, modSize, hits[h], 3, 7);
                if (rva != 0 && ValidateViewMatrix(mem, module + rva))
                    return rva;
            }
        }
        return 0;
    }

    private static bool IsHexDigit(char c)
    {
        return (c >= '0' && c <= '9')
            || (c >= 'a' && c <= 'f')
            || (c >= 'A' && c <= 'F');
    }

    private static ulong Num(string body, string key, ulong def)
    {
        int p = body.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
        if (p < 0) return def;
        p = body.IndexOf(':', p + key.Length + 2);
        if (p < 0) return def;
        p++;

        while (p < body.Length && (char.IsWhiteSpace(body[p]) || body[p] == '"')) p++;
        if (p >= body.Length) return def;

        bool isHex = false;
        if (p + 1 < body.Length && body[p] == '0' && (body[p + 1] == 'x' || body[p + 1] == 'X'))
        {
            isHex = true;
            p += 2;
        }

        int start = p;
        while (p < body.Length && (isHex ? IsHexDigit(body[p]) : char.IsDigit(body[p]))) p++;
        if (p == start) return def;

        string token = body.Substring(start, p - start);
        ulong v;
        if (isHex)
            return ulong.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) ? v : def;
        return ulong.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : def;
    }

    private static bool Apply(string path, bool isUserCfg)
    {
        bool applied = false;
        try
        {
            if (!File.Exists(path)) return false;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;

                string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                string rawVal = line.Substring(eq + 1).Trim();
                if (rawVal.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                    rawVal = rawVal.Substring(2);

                ulong v;
                if (!ulong.TryParse(rawVal, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) continue;

                switch (k)
                {
                    case "entitylist":
                        if (isUserCfg) CfgEntityList = v;
                        else RemoteEntityList = v;
                        applied = true;
                        break;
                    case "localcontroller":
                        if (isUserCfg) CfgLocalController = v;
                        else RemoteLocalController = v;
                        applied = true;
                        break;
                    case "viewmatrix":
                        if (isUserCfg) CfgViewMatrix = v;
                        else RemoteViewMatrix = v;
                        applied = true;
                        break;
                    case "stride": if (v > 0 && v <= 0x1000) { Stride = (int)v; applied = true; } break;
                    case "health": Health = (int)v; applied = true; break;
                    case "teamnum": TeamNum = (int)v; applied = true; break;
                    case "scenenode": SceneNode = (int)v; applied = true; break;
                    case "absorigin": AbsOrigin = (int)v; applied = true; break;
                    case "controller": Controller = (int)v; applied = true; break;
                    case "designer": Designer = (int)v; applied = true; break;
                    case "viewoffset": ViewOffset = (int)v; applied = true; break;
                }
            }
        }
        catch { }
        return applied;
    }
}
