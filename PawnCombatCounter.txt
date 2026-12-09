using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

/// <summary>
/// Read-only combat tracker:
/// - Own melee: tracks local citadel_ability_hold_melee entity (0x778/0x780/0x77C timestamps & 0x748/0x749/0x74A flags)
/// - Enemy melee: tracks enemy pawn combat state (+0x580)
/// - Own/enemy parry: tracks CModifierProperty (+0x348 -> +0x40/+0x48) parry modifiers
/// </summary>
public sealed class PawnCombatCounter
{
    private const int ChunkCount = 64;
    private const int ChunkSlots = 512;
    private const int DefaultStride = 0x70;

    private const ulong OffIdentity = 0x10UL;
    private const ulong OffIdentityDesigner = 0x20UL;
    private const ulong OffOwnerHandle = 0x51CUL;

    private const ulong OffChanneling = 0x748UL;
    private const ulong OffInCastDelay = 0x749UL;
    private const ulong OffShouldBeExecuted = 0x74AUL;
    private const ulong OffCastCompleted = 0x778UL;
    private const ulong OffChannelStart = 0x77CUL;
    private const ulong OffCastDelayStart = 0x780UL;
    private const int AbilStateBlockSize = (int)(OffCastDelayStart + 4 - OffChanneling); // 0x748..0x784 = 60 bytes

    private const ulong OffCombatState = 0x580UL;
    private const ulong OffAbilitySlot = 0x5ACUL;
    private const ulong OffVelocity = 0x438UL;
    private const int FullPawnWindowEnd = 0x115C;
    private const ulong OffModifierProp = 0x348UL;
    private const ulong OffModVecCount = 0x40UL;
    private const ulong OffModVecPtr = 0x48UL;
    private const ulong OffNodeToWorld = 0x10UL;
    private const int OffAbsOriginAndRotSize = 24;

    private const int ModObjScanSize = 0x100;
    private const int ProbeBufSize = 80;
    private const int MaxModifiers = 128;
    private const int MaxEnemyPawnsPerTick = 12;
    private const double PollIntervalMs = 50.0;
    private const double EventDebounceMs = 400.0;
    private const double ParryMeleeSuppressMs = 200.0;
    private const double ParryPressCooldownMs = 120.0;
    private const double PendingHeavyMaxAgeMs = 300.0;
    private const double PressStatusHoldMs = 180.0;
    private const double OutOfConeStatusHoldMs = 300.0;
    private const double EnemyParryLatchMs = 350.0;
    private const double DefaultHeavyMaxAngleDeg = 60.0;
    private const double HeavyMaxDelayClampMs = 2000.0;
    private const double HeavyAttackerMaxAngleDeg = 95.0;
    private const double HeavyPointBlankAttackerMaxAngleDeg = 120.0;
    private const float HeavyPointBlankAngleDistSq = 120f * 120f;
    private const double DefaultLightDelayMs = 15.0;
    private const double DefaultLightDelayJitterMs = 15.0;
    private const double DefaultLightMaxAngleDeg = 45.0;
    private const float DefaultLightMaxDist = 260f;
    private const float LightMaxDistCap = 265f;
    private const float DefaultLightMaxDistSq = DefaultLightMaxDist * DefaultLightMaxDist;
    private const double LightViewAngleTightnessFactor = 0.75;
    private const double LightAttackerMaxAngleDeg = 75.0;
    private const double LightPointBlankAttackerMaxAngleDeg = 95.0;
    private const float LightPointBlankAngleDistSq = 180f * 180f;
    private const double OwnMeleeRetryInitialMs = 250.0;
    private const double OwnMeleeRetryMaxMs = 2000.0;
    private const double HoldCancelReleaseGraceMs = 150.0;
    private const double OwnHeavyCastDelayConfirmMs = 135.0;
    private const double OwnHeavyChargeCommitFallbackMs = 210.0;
    private const double OwnHeavyLungeWindowMs = 1100.0;
    private const double OwnHeavyLungeMaxMs = 550.0;
    private const float OwnHeavyLungeStartVel = 380f;
    private const float OwnHeavyLungeForwardVel = 240f;
    private const float OwnHeavyLungeKeepVel = 220f;
    private const float FakeMeleeBaseReachDist = 390f;
    private const float FakeMeleeMaxMomentumBonus = 75f;
    private const float FakeMeleeMaxScanDist = FakeMeleeBaseReachDist + FakeMeleeMaxMomentumBonus;
    private const float FakeMeleeMaxScanDistSq = FakeMeleeMaxScanDist * FakeMeleeMaxScanDist;
    private const double FakeMeleeMinForwardDist = -35.0;
    private const double FakeMeleePointBlankForward = 130.0;
    private const double FakeMeleePointBlankLateral = 115.0;
    private const double FakeMeleeLungeLateral = 95.0;
    private const double FakeMeleeMaxVerticalDelta = 145.0;
    private const int MaxFakeCamScanEnemies = 6;
    private const float FallbackOwnHeavyLungeStartVel = 420f;
    private const float FallbackOwnHeavyLungeMaxVel = 850f;
    private const float FallbackOwnHeavyLungePrevMaxVel = 365f;
    private const float FallbackOwnHeavyLungeForwardVel = 340f;
    private const double FallbackOwnHeavyLungeMaxAngleDeg = 28.0;
    private const int MaxFakeCamDiagEvents = 80;
    private const float HeavyHitboxReachDist = 115f;
    private const float HeavyLungeAccel = 1950f;
    private const float HeavyLungeMaxSpeed = 750f;
    private const double BasePreHitboxLeadMs = 75.0;
    private const double HeavyWindupDurationMs = 375.0;
    private const double HeavyWindupMinConfirmMs = 240.0;
    private const double HeavyWindupMaxWaitMs = 650.0;
    private const float HeavyPointBlankMaxDist = 155f;
    private const float HeavyPointBlankTick0MaxDist = 165f;
    private const double LightAttackMaxActiveMs = 185.0;
    private const double LightPendingMaxAgeMs = 140.0;
    private const double LightEdgeDebounceMs = 220.0;
    private const double LightMaxDelayMs = 65.0;
    private const float LightDashMinVelSpeed = 420f;
    private const float LightDashSpikeVelDelta = 175f;
    private const float LightDashSpikeMinVel = 400f;
    private const float LightMinClosingSpeed = -160f;
    private const double EnemyModFlagSafetyMs = 3500.0;
    private const double AttackAngleHoldMs = 450.0;
    private const double DiagOutOfConeCooldownMs = 150.0;
    private const double StateDiagMinIntervalMs = 120.0;
    private const int MaxAngleDiagEvents = 300;
    private const int MaxStateDiagEvents = 80;
    private const int MaxLightDiagEvents = 300;
    private const int ViewOffsetScanMinDelta = -0x40;
    private const int ViewOffsetScanMaxDelta = 0x80;
    private const float TimestampEpsilon = 0.001f;

    private static readonly ulong[] IndirectVDataOffsets = new ulong[] { 0x08, 0x10, 0x18, 0x20, 0x28, 0x30 };

    public enum AutoParryStatus
    {
        Waiting = 0,
        OutOfCone = 1,
        Cooldown = 2,
        Parrying = 3,
        Pressing = 4
    }

    public enum EnemyRecordStatus : byte
    {
        None = 0,
        Off = 1,
        Queued = 2,
        WaitParrying = 3,
        WaitCooldown = 4,
        WaitFocus = 5,
        OutOfCone = 6,
        OutOfRange = 7,
        Latched = 8,
        Stunned = 9,
        EnemyParrying = 10,
        Pressed = 11,
        Expired = 12,
        Dropped = 13
    }

    public struct EnemyTickSnapshot
    {
        public ulong PawnAddr;
        public int Index;
        public bool HasDist;
        public float Dist;
        public int CombatState;
        public bool HasAngle;
        public double AngleDeg;
        public EnemyRecordStatus Status;
    }

    private enum PendingAttackKind : byte
    {
        HeavyCombatState = 0,
        HeavyLunge = 2,
        Light = 3
    }

    private enum ConeGateEval : byte
    {
        Inside = 0,
        PendingOutTick1 = 1,
        OutsideConfirmed = 2
    }

    public struct AutoParryConfig
    {
        public bool Enabled;
        public float MaxDistSq;
        public double DelayMs;
        public double DelayJitterMs;
        public double MaxAngleDeg;

        public bool LightEnabled;
        public float LightMaxDistSq;
        public double LightDelayMs;
        public double LightDelayJitterMs;
        public double LightMaxAngleDeg;
        public bool EnableDiagLog;
    }

    public struct FakeMeleeCameraTarget
    {
        public bool OwnHeavyMeleeActive;
        public bool HasParryingEnemy;
        public ulong EnemyPawn;
        public float EnemyDist;
        public double SignedAngleToEnemyDeg;
        public double ViewFx;
        public double ViewFy;
        public double ViewRx;
        public double ViewRy;
        public bool HasViewBasis;
    }

    private struct PawnWindowData
    {
        public ulong IdentityPtr;
        public ulong SceneNodePtr;
        public ulong ModPropPtr;
        public int Health;
        public float Vx;
        public float Vy;
        public float VelSpeedXY;
        public int CombatState;
        public int AbilitySlot;
    }

    private struct SceneNodeWindowData
    {
        public float Ox;
        public float Oy;
        public float Oz;
        public double Fx;
        public double Fy;
        public bool HasFacing;
        public double NtwFx;
        public double NtwFy;
        public float NtwYawDeg;
        public bool HasNtwFacing;
        public double AbsRotFx;
        public double AbsRotFy;
        public float AbsPitchDeg;
        public float AbsYawDeg;
        public float AbsRollDeg;
        public bool HasAbsRotFacing;
    }

    private struct PawnState
    {
        public ulong IdentityPtr;
        public int EntityHandle;
        public ulong SceneNodePtr;
        public int PrevCombatState;
        public int PrevAbilitySlot;
        public bool PrevHasParry;
        public bool PrevHasStun;
        public float PrevVelSpeedXY;
        public float LastDistSq;
        public DateTime LastMeleeUtc;
        public DateTime LastLightEdgeUtc;
        public DateTime LastParryUtc;
        public DateTime MeleeSuppressUntilUtc;
        public bool InHeavyLunge;
        public DateTime LastModFlagUtc;
        public bool ParryLatched;
        public DateTime ParryLatchUntilUtc;
    }

    private struct PendingHeavyAttack
    {
        public ulong EnemyPawn;
        public DateTime EdgeUtc;
        public DateTime TargetPressUtc;
        public double SampledExtraLeadMs;
        public bool PressReady;
        public PendingAttackKind Kind;
        public bool ConfirmedInViewCone;
        public int OutOfConeStreak;
        public long LastConeEvalTick;
        public double LastViewAngleDeg;
    }

    private struct PendingLightAttack
    {
        public ulong EnemyPawn;
        public DateTime EdgeUtc;
        public DateTime TargetPressUtc;
        public double SampledDelayMs;
        public bool ConfirmedInViewCone;
        public int OutOfConeStreak;
        public long LastConeEvalTick;
        public double LastViewAngleDeg;
    }

    private struct MeleeAbilityTrack
    {
        public bool Initialized;
        public float CastCompleted;
        public float CastDelayStart;
        public float ChannelStart;
        public byte ShouldBeExecuted;
        public byte Channeling;
        public byte InCastDelay;
        public bool PendingCompletion;
        public DateTime HoldEndedUtc;
        public DateTime LastCountUtc;
    }

    private readonly byte[] _ptrTableBuf = new byte[ChunkCount * 8];
    private readonly ulong[] _chunks = new ulong[ChunkCount];
    private byte[] _chunkBuf;
    private readonly byte[] _u64Buf = new byte[8];
    private readonly byte[] _u32Buf = new byte[4];
    private readonly byte[] _u8Buf = new byte[1];
    private readonly byte[] _identityBuf = new byte[20];
    private readonly byte[] _vecHdrBuf = new byte[16];
    private readonly byte[] _modObjBuf = new byte[ModObjScanSize];
    private readonly byte[] _probeBuf = new byte[ProbeBufSize];
    private readonly byte[] _strBuf = new byte[ProbeBufSize];
    private readonly byte[] _abilStateBuf = new byte[AbilStateBlockSize];
    private readonly byte[] _liveVmBuf = new byte[64];
    private readonly float[] _liveVm = new float[16];
    private byte[] _pawnWindowBuf;
    private byte[] _sceneWindowBuf;
    private ulong _lastPawnWinAddr;
    private int _lastPawnWinStart;
    private int _lastPawnWinLen;
    private bool _lastPawnWinHasFull;
    private readonly Random _rng = new Random(Guid.NewGuid().GetHashCode());
    private double _lastSampledJitter = double.NaN;
    private readonly string _angleDiagPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "angle_diag.txt");
    private byte[] _vecBuf = new byte[MaxModifiers * 8];

    private readonly Dictionary<ulong, PawnState> _states = new Dictionary<ulong, PawnState>(16);
    private readonly Dictionary<ulong, bool> _vtableParryCache = new Dictionary<ulong, bool>(64);
    private readonly Dictionary<ulong, int> _meleeDesignerCache = new Dictionary<ulong, int>(128);
    private readonly HashSet<ulong> _seenInDiscover = new HashSet<ulong>();
    private readonly HashSet<ulong> _seenEnemiesThisTick = new HashSet<ulong>(16);
    private readonly List<PendingHeavyAttack> _pendingHeavies = new List<PendingHeavyAttack>(8);
    private readonly List<PendingLightAttack> _pendingLights = new List<PendingLightAttack>(8);
    private readonly List<ulong> _pruneBuf = new List<ulong>(16);
    private readonly EnemyTickSnapshot[] _tickEnemies = new EnemyTickSnapshot[MaxEnemyPawnsPerTick];
    private int _tickEnemyCount;
    private long _coneTickSerial;

    private DateTime _lastPollUtc = DateTime.MinValue;
    private DateTime _lastOwnAbilDiscoverUtc = DateTime.MinValue;
    private double _ownMeleeRetryDelayMs = 0.0;
    private DateTime _lastParryPressUtc = DateTime.MinValue;
    private DateTime _pressingUntilUtc = DateTime.MinValue;
    private DateTime _outOfConeUntilUtc = DateTime.MinValue;
    private DateTime _lastAttackAngleUtc = DateTime.MinValue;
    private DateTime _lastOutOfConeDiagUtc = DateTime.MinValue;
    private DateTime _lastStateDiagUtc = DateTime.MinValue;
    private double _lastAttackAngleDeg;
    private bool _hasAttackAngle;
    private int _diagEventCount;
    private int _stateDiagCount;
    private int _lightDiagCount;
    private int _fakeCamDiagCount;
    private bool _diagFileInitialized;
    private readonly object _diagFileLock = new object();

    private ulong _schemaResolvedModuleBase;
    private int _schemaResolveStarted;
    private volatile int _holdMeleeStateOff = -1;
    private volatile int _holdMeleeTypeOff = -1;
    private volatile int _holdMeleeChargeFxOff = -1;
    private volatile string _pendingSchemaDiagMsg;

    private ulong _ownMeleeAbil;
    private ulong _ownMeleeDesignerPtr;
    private ulong _ownMeleeOwnerPawn;
    private int _ownMeleeOwnerHandle;
    private MeleeAbilityTrack _ownMeleeState;
    private DateTime _ownMeleeStartUtc = DateTime.MinValue;
    private DateTime _ownCastDelayStartUtc = DateTime.MinValue;
    private DateTime _ownHeavyLungeStartUtc = DateTime.MinValue;
    private bool _ownHeavyChargeActive;
    private bool _ownHeavyLungeActive;
    private bool _ownSchemaHeavyLatched;
    private DateTime _ownSchemaHold1StartUtc = DateTime.MinValue;
    private int _ownHoldMeleeAttackState;
    private int _prevSchemaAttackState = -1;
    private int _prevSchemaAttackType = -1;
    private bool _prevOwnHeavyMeleeActive;
    private float _prevLocalVelXY;
    private bool _hasPrevLocalVelXY;

    public int OwnMeleeCount { get; private set; }
    public int OwnParryCount { get; private set; }
    public int OwnCombatStateRaw { get; private set; }
    public bool OwnParryReady { get; private set; }
    public bool OwnParrying { get; private set; }
    public bool OwnHeavyMeleeActive { get; private set; }
    public int OwnHoldMeleeAttackState { get { return Thread.VolatileRead(ref _ownHoldMeleeAttackState); } }
    public bool EnableDiagLog { get; set; }
    public AutoParryStatus ParryStatus { get; private set; }
    public int EnemyMeleeCount { get; private set; }
    public int EnemyParryCount { get; private set; }
    public bool HasNearestEnemyCombatState { get; private set; }
    public int NearestEnemyCombatStateRaw { get; private set; }
    public bool HasAutoParryAngle { get; private set; }
    public double AutoParryAngleDeg { get; private set; }

    /// <summary>
    /// Clears saved states, cached ability references, pending auto-parry queue, and zeroes all counters.
    /// </summary>
    public void Reset()
    {
        _states.Clear();
        _vtableParryCache.Clear();
        _meleeDesignerCache.Clear();
        _seenEnemiesThisTick.Clear();
        _pendingHeavies.Clear();
        _pendingLights.Clear();
        _tickEnemyCount = 0;
        _coneTickSerial = 0;
        _lastPollUtc = DateTime.MinValue;
        _lastOwnAbilDiscoverUtc = DateTime.MinValue;
        _ownMeleeRetryDelayMs = 0.0;
        _lastParryPressUtc = DateTime.MinValue;
        _pressingUntilUtc = DateTime.MinValue;
        _outOfConeUntilUtc = DateTime.MinValue;
        _lastAttackAngleUtc = DateTime.MinValue;
        _lastOutOfConeDiagUtc = DateTime.MinValue;
        _lastStateDiagUtc = DateTime.MinValue;
        _lastAttackAngleDeg = 0.0;
        _hasAttackAngle = false;
        _lastSampledJitter = double.NaN;
        _diagEventCount = 0;
        _stateDiagCount = 0;
        _lightDiagCount = 0;
        _fakeCamDiagCount = 0;
        _diagFileInitialized = false;
        _schemaResolvedModuleBase = 0;
        Interlocked.Exchange(ref _schemaResolveStarted, 0);
        _holdMeleeStateOff = -1;
        _holdMeleeTypeOff = -1;
        _holdMeleeChargeFxOff = -1;
        _pendingSchemaDiagMsg = null;
        _lastPawnWinAddr = 0;
        _lastPawnWinStart = 0;
        _lastPawnWinLen = 0;
        _lastPawnWinHasFull = false;
        _ownMeleeAbil = 0;
        _ownMeleeDesignerPtr = 0;
        _ownMeleeOwnerPawn = 0;
        _ownMeleeOwnerHandle = 0;
        _ownMeleeState = new MeleeAbilityTrack();
        ResetOwnHeavyTracking();
        OwnMeleeCount = 0;
        OwnParryCount = 0;
        OwnCombatStateRaw = 0;
        OwnParryReady = false;
        OwnParrying = false;
        ParryStatus = AutoParryStatus.Waiting;
        EnemyMeleeCount = 0;
        EnemyParryCount = 0;
        HasNearestEnemyCombatState = false;
        NearestEnemyCombatStateRaw = 0;
        HasAutoParryAngle = false;
        AutoParryAngleDeg = 0.0;
        _tickEnemyCount = 0;
    }

    /// <summary>
    /// Returns a snapshot copy of the enemies sampled during the latest tick.
    /// </summary>
    public EnemyTickSnapshot[] CopyTickEnemiesSnapshot()
    {
        if (_tickEnemyCount <= 0)
            return null;
        EnemyTickSnapshot[] copy = new EnemyTickSnapshot[_tickEnemyCount];
        Array.Copy(_tickEnemies, copy, _tickEnemyCount);
        return copy;
    }

    /// <summary>
    /// Returns true when the periodic poll interval has elapsed and a full modifier/ability check should run.
    /// </summary>
    public bool IsPollDue(DateTime nowUtc)
    {
        return _lastPollUtc == DateTime.MinValue || (nowUtc - _lastPollUtc).TotalMilliseconds >= PollIntervalMs;
    }

    /// <summary>
    /// Polls local pawn (with forced modifier/ability refresh) and up to 12 nearby enemy pawns using batched window reads.
    /// </summary>
    public void Update(
        ProcessMemory mem,
        ulong moduleBase,
        uint moduleSize,
        ulong entityListPtr,
        ulong localPawn,
        ulong localController,
        IList<ulong> enemyPawns,
        IList<float> enemyDistSq,
        AutoParryConfig parryConfig,
        bool forcePoll = false,
        float[] viewMatrix = null,
        ulong viewMatrixAddr = 0)
    {
        EnableDiagLog = parryConfig.EnableDiagLog;
        if (!parryConfig.Enabled)
            ClearPendingQueues();
        else if (!parryConfig.LightEnabled && _pendingLights.Count > 0)
            _pendingLights.Clear();

        if (mem == null || !mem.IsOpen)
        {
            _tickEnemyCount = 0;
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;
        if (!forcePoll && !IsPollDue(nowUtc))
            return;
        _lastPollUtc = nowUtc;

        ulong validLocalPawn = 0;
        bool hasLocalScene = false;
        SceneNodeWindowData localScene = new SceneNodeWindowData();
        bool parrySuppressMelee = false;

        PawnWindowData localData = new PawnWindowData();
        if (ProcessMemory.IsValidUserAddress(localPawn) && TryReadPawnWindow(mem, localPawn, out localData))
        {
            int localHandle;
            if (TryResolvePawnIdentityHandle(mem, localPawn, localData.IdentityPtr, localData.SceneNodePtr, out localHandle))
            {
                validLocalPawn = localPawn;
                hasLocalScene = TryReadSceneNodeWindow(mem, localData.SceneNodePtr, out localScene);

                bool parryReady;
                bool parrying;
                int ownCombatRaw;
                UpdateOwnParryAndRawState(
                    mem,
                    moduleBase,
                    moduleSize,
                    localPawn,
                    ref localData,
                    localHandle,
                    nowUtc,
                    out parrySuppressMelee,
                    out parryReady,
                    out parrying,
                    out ownCombatRaw);
                OwnCombatStateRaw = ownCombatRaw;
                OwnParryReady = parryReady;
                OwnParrying = parrying;
            }
            else
            {
                OwnCombatStateRaw = 0;
                OwnParryReady = false;
                OwnParrying = false;
            }
        }
        else
        {
            OwnCombatStateRaw = 0;
            OwnParryReady = false;
            OwnParrying = false;
        }

        RefreshOwnMeleeAbilityIfNeeded(mem, entityListPtr, validLocalPawn, nowUtc);
        if (validLocalPawn != 0)
        {
            EnsureHoldMeleeSchemaResolvedAsync(mem, moduleBase, moduleSize);
            UpdateOwnHeavyTrackingFast(mem, viewMatrixAddr, viewMatrix, ref localScene, hasLocalScene, ref localData, parrySuppressMelee, nowUtc);
        }
        else
        {
            ResetOwnHeavyTracking();
        }

        SampleEnemyRosterTick(
            mem,
            moduleBase,
            moduleSize,
            localPawn,
            validLocalPawn,
            ref localScene,
            hasLocalScene,
            viewMatrix,
            viewMatrixAddr,
            enemyPawns,
            enemyDistSq,
            parryConfig,
            nowUtc);

        PruneStatesAndQueue(validLocalPawn);
    }

    /// <summary>
    /// Fast per-tick (~8 ms) batched sampling of up to 12 nearby enemies (single pawn window + single scene window each).
    /// Synchronizes enemy parry/stun modifiers only when a fresh attack edge fires.
    /// </summary>
    public void SampleEnemiesFast(
        ProcessMemory mem,
        ulong moduleBase,
        uint moduleSize,
        ulong localPawn,
        IList<ulong> enemyPawns,
        IList<float> enemyDistSq,
        AutoParryConfig parryConfig,
        float[] viewMatrix = null,
        ulong viewMatrixAddr = 0)
    {
        EnableDiagLog = parryConfig.EnableDiagLog;
        if (!parryConfig.Enabled)
            ClearPendingQueues();
        else if (!parryConfig.LightEnabled && _pendingLights.Count > 0)
            _pendingLights.Clear();

        if (mem == null || !mem.IsOpen)
        {
            _tickEnemyCount = 0;
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;
        if (enemyPawns == null || enemyPawns.Count == 0)
        {
            _coneTickSerial++;
            _tickEnemyCount = 0;
            HasNearestEnemyCombatState = false;
            NearestEnemyCombatStateRaw = 0;
            UpdateDisplayedParryAngle(nowUtc, false, 0.0);
            return;
        }

        ulong validLocalPawn = 0;
        bool hasLocalScene = false;
        SceneNodeWindowData localScene = new SceneNodeWindowData();
        PawnWindowData localData = new PawnWindowData();
        if (ProcessMemory.IsValidUserAddress(localPawn) && TryReadPawnWindow(mem, localPawn, out localData))
        {
            int localHandle;
            if (TryResolvePawnIdentityHandle(mem, localPawn, localData.IdentityPtr, localData.SceneNodePtr, out localHandle))
            {
                validLocalPawn = localPawn;
                hasLocalScene = TryReadSceneNodeWindow(mem, localData.SceneNodePtr, out localScene);
                UpdateOwnHeavyTrackingFast(mem, viewMatrixAddr, viewMatrix, ref localScene, hasLocalScene, ref localData, OwnParrying, nowUtc);
            }
        }
        if (validLocalPawn == 0)
            ResetOwnHeavyTracking();

        SampleEnemyRosterTick(
            mem,
            moduleBase,
            moduleSize,
            localPawn,
            validLocalPawn,
            ref localScene,
            hasLocalScene,
            viewMatrix,
            viewMatrixAddr,
            enemyPawns,
            enemyDistSq,
            parryConfig,
            nowUtc);
    }

    private void SampleEnemyRosterTick(
        ProcessMemory mem,
        ulong moduleBase,
        uint moduleSize,
        ulong localPawn,
        ulong validLocalPawn,
        ref SceneNodeWindowData localScene,
        bool hasLocalScene,
        float[] viewMatrix,
        ulong viewMatrixAddr,
        IList<ulong> enemyPawns,
        IList<float> enemyDistSq,
        AutoParryConfig parryConfig,
        DateTime nowUtc)
    {
        _coneTickSerial++;
        _seenEnemiesThisTick.Clear();
        _tickEnemyCount = 0;
        bool nearestSet = false;
        int nearestCombatRaw = 0;
        bool nearestAngleSet = false;
        bool nearestHasAngle = false;
        double nearestAngleDeg = 0.0;

        double localViewFx = 0.0;
        double localViewFy = 0.0;
        string viewSourceTag = "none";
        bool hasLocalViewForward = (validLocalPawn != 0) && TryGetLocalViewForward(
            mem,
            viewMatrixAddr,
            viewMatrix,
            ref localScene,
            hasLocalScene,
            out localViewFx,
            out localViewFy,
            out viewSourceTag);

        if (enemyPawns != null && enemyPawns.Count > 0)
        {
            int processed = 0;
            for (int i = 0; i < enemyPawns.Count && processed < MaxEnemyPawnsPerTick; i++)
            {
                ulong p = enemyPawns[i];
                if (!ProcessMemory.IsValidUserAddress(p) || p == localPawn || !_seenEnemiesThisTick.Add(p))
                    continue;

                float distSq = (enemyDistSq != null && i < enemyDistSq.Count) ? enemyDistSq[i] : -1f;
                processed++;
                int enemyCombatRaw;
                bool enemyHasAngle;
                double enemyAngleDeg;
                if (UpdateEnemyPawnCore(
                        mem,
                        moduleBase,
                        moduleSize,
                        validLocalPawn,
                        ref localScene,
                        hasLocalScene,
                        localViewFx,
                        localViewFy,
                        hasLocalViewForward,
                        viewSourceTag,
                        p,
                        distSq,
                        parryConfig,
                        nowUtc,
                        out enemyCombatRaw,
                        out enemyHasAngle,
                        out enemyAngleDeg))
                {
                    if (!nearestSet)
                    {
                        nearestSet = true;
                        nearestCombatRaw = enemyCombatRaw;
                    }
                    if (!nearestAngleSet)
                    {
                        nearestAngleSet = true;
                        nearestHasAngle = enemyHasAngle;
                        nearestAngleDeg = enemyAngleDeg;
                    }
                }
                else
                {
                    _seenEnemiesThisTick.Remove(p);
                }
            }
        }

        HasNearestEnemyCombatState = nearestSet;
        NearestEnemyCombatStateRaw = nearestCombatRaw;
        UpdateDisplayedParryAngle(nowUtc, nearestHasAngle, nearestAngleDeg);
    }

    private void UpdateDisplayedParryAngle(DateTime nowUtc, bool hasNearestAngle, double nearestAngleDeg)
    {
        if (hasNearestAngle)
        {
            HasAutoParryAngle = true;
            AutoParryAngleDeg = nearestAngleDeg;
            return;
        }

        if (_hasAttackAngle)
        {
            if ((nowUtc - _lastAttackAngleUtc).TotalMilliseconds <= AttackAngleHoldMs)
            {
                HasAutoParryAngle = true;
                AutoParryAngleDeg = _lastAttackAngleDeg;
                return;
            }
            _hasAttackAngle = false;
        }

        HasAutoParryAngle = false;
        AutoParryAngleDeg = 0.0;
    }

    private bool TryResolvePawnIdentityHandle(
        ProcessMemory mem,
        ulong pawnAddr,
        ulong identityPtr,
        ulong sceneNodePtr,
        out int entityHandle)
    {
        PawnState prev;
        if (_states.TryGetValue(pawnAddr, out prev)
            && prev.IdentityPtr == identityPtr
            && (prev.SceneNodePtr == 0 || sceneNodePtr == 0 || prev.SceneNodePtr == sceneNodePtr))
        {
            entityHandle = prev.EntityHandle;
            return true;
        }

        return TryReadEntityIdentityHandle(mem, pawnAddr, identityPtr, out entityHandle);
    }

    private bool TryReadEntityIdentityHandle(ProcessMemory mem, ulong pawnAddr, ulong identityPtr, out int entityHandle)
    {
        entityHandle = 0;
        if (!ProcessMemory.IsValidUserAddress(identityPtr))
            return false;
        if (!mem.ReadBytes(identityPtr, _identityBuf, 20))
            return false;
        if (BitConverter.ToUInt64(_identityBuf, 0) != pawnAddr)
            return false;
        entityHandle = BitConverter.ToInt32(_identityBuf, 16);
        return true;
    }

    private bool TryReadPawnWindow(ProcessMemory mem, ulong pawnAddr, out PawnWindowData data)
    {
        data = new PawnWindowData();
        if (mem == null || !ProcessMemory.IsValidUserAddress(pawnAddr))
            return false;

        int winStart = (int)OffIdentity;
        if (Offsets.SceneNode >= 0 && Offsets.SceneNode < winStart) winStart = Offsets.SceneNode;
        if (Offsets.Health >= 0 && Offsets.Health < winStart) winStart = Offsets.Health;
        if ((int)OffModifierProp < winStart) winStart = (int)OffModifierProp;
        if ((int)OffVelocity < winStart) winStart = (int)OffVelocity;
        if ((int)OffCombatState < winStart) winStart = (int)OffCombatState;

        int coreEnd = Math.Max((int)OffAbilitySlot + 4, (int)OffVelocity + 12);
        if (Offsets.SceneNode >= 0 && Offsets.SceneNode + 8 > coreEnd) coreEnd = Offsets.SceneNode + 8;
        if (Offsets.Health >= 0 && Offsets.Health + 4 > coreEnd) coreEnd = Offsets.Health + 4;
        if ((int)OffModifierProp + 8 > coreEnd) coreEnd = (int)OffModifierProp + 8;

        int fullEnd = Math.Max(coreEnd, FullPawnWindowEnd);
        if (Offsets.ViewOffset >= 0 && Offsets.ViewOffset + ViewOffsetScanMaxDelta > fullEnd)
            fullEnd = Offsets.ViewOffset + ViewOffsetScanMaxDelta;
        int coreLen = coreEnd - winStart;
        int fullLen = fullEnd - winStart;
        if (winStart < 0 || coreLen <= 0 || fullLen <= 0 || fullLen > 0x2000)
            return false;

        if (_pawnWindowBuf == null || _pawnWindowBuf.Length < fullLen)
            _pawnWindowBuf = new byte[fullLen];

        bool hasFull = mem.ReadBytes(pawnAddr + (ulong)winStart, _pawnWindowBuf, fullLen);
        if (!hasFull && !mem.ReadBytes(pawnAddr + (ulong)winStart, _pawnWindowBuf, coreLen))
        {
            _lastPawnWinAddr = 0;
            return false;
        }

        _lastPawnWinAddr = pawnAddr;
        _lastPawnWinStart = winStart;
        _lastPawnWinLen = hasFull ? fullLen : coreLen;
        _lastPawnWinHasFull = hasFull;

        data.IdentityPtr = BitConverter.ToUInt64(_pawnWindowBuf, (int)OffIdentity - winStart);
        if (!ProcessMemory.IsValidUserAddress(data.IdentityPtr))
            return false;

        if (Offsets.Health >= 0)
        {
            int hp = BitConverter.ToInt32(_pawnWindowBuf, Offsets.Health - winStart);
            if (hp <= 0 || hp > 100000)
                return false;
            data.Health = hp;
        }

        data.SceneNodePtr = (Offsets.SceneNode >= 0)
            ? BitConverter.ToUInt64(_pawnWindowBuf, Offsets.SceneNode - winStart)
            : 0;
        data.ModPropPtr = BitConverter.ToUInt64(_pawnWindowBuf, (int)OffModifierProp - winStart);

        int velOff = (int)OffVelocity - winStart;
        float rawVx = BitConverter.ToSingle(_pawnWindowBuf, velOff);
        float rawVy = BitConverter.ToSingle(_pawnWindowBuf, velOff + 4);
        float rawVz = BitConverter.ToSingle(_pawnWindowBuf, velOff + 8);
        if (IsFiniteFloat(rawVx) && IsFiniteFloat(rawVy) && IsFiniteFloat(rawVz) &&
            Math.Abs(rawVx) <= 5000f && Math.Abs(rawVy) <= 5000f && Math.Abs(rawVz) <= 5000f)
        {
            data.Vx = rawVx;
            data.Vy = rawVy;
            data.VelSpeedXY = (float)Math.Sqrt((double)rawVx * rawVx + (double)rawVy * rawVy);
        }

        data.CombatState = BitConverter.ToInt32(_pawnWindowBuf, (int)OffCombatState - winStart);
        data.AbilitySlot = BitConverter.ToInt32(_pawnWindowBuf, (int)OffAbilitySlot - winStart);

        return true;
    }

    private bool TryReadSceneNodeWindow(ProcessMemory mem, ulong sceneNodePtr, out SceneNodeWindowData data)
    {
        data = new SceneNodeWindowData();
        if (mem == null || !ProcessMemory.IsValidUserAddress(sceneNodePtr) || Offsets.AbsOrigin < 0)
            return false;

        int sceneStart = Math.Min((int)OffNodeToWorld, Offsets.AbsOrigin);
        int sceneEnd = Math.Max((int)OffNodeToWorld + 32, Offsets.AbsOrigin + OffAbsOriginAndRotSize);
        int sceneLen = sceneEnd - sceneStart;
        if (sceneStart < 0 || sceneLen <= 0 || sceneLen > 0x1000)
            return false;

        if (_sceneWindowBuf == null || _sceneWindowBuf.Length < sceneLen)
            _sceneWindowBuf = new byte[sceneLen];

        if (!mem.ReadBytes(sceneNodePtr + (ulong)sceneStart, _sceneWindowBuf, sceneLen))
            return false;

        int absOff = Offsets.AbsOrigin - sceneStart;
        float ox = BitConverter.ToSingle(_sceneWindowBuf, absOff);
        float oy = BitConverter.ToSingle(_sceneWindowBuf, absOff + 4);
        float oz = BitConverter.ToSingle(_sceneWindowBuf, absOff + 8);
        if (!IsFiniteFloat(ox) || !IsFiniteFloat(oy) || !IsFiniteFloat(oz))
            return false;
        if (Math.Abs(ox) > 30000f || Math.Abs(oy) > 30000f || Math.Abs(oz) > 30000f)
            return false;

        data.Ox = ox;
        data.Oy = oy;
        data.Oz = oz;

        int ntwOff = (int)OffNodeToWorld - sceneStart;
        float nx = BitConverter.ToSingle(_sceneWindowBuf, ntwOff);
        float ny = BitConverter.ToSingle(_sceneWindowBuf, ntwOff + 4);
        float nz = BitConverter.ToSingle(_sceneWindowBuf, ntwOff + 8);
        float qx = BitConverter.ToSingle(_sceneWindowBuf, ntwOff + 16);
        float qy = BitConverter.ToSingle(_sceneWindowBuf, ntwOff + 20);
        float qz = BitConverter.ToSingle(_sceneWindowBuf, ntwOff + 24);
        float qw = BitConverter.ToSingle(_sceneWindowBuf, ntwOff + 28);

        if (IsFiniteFloat(nx) && IsFiniteFloat(ny) && IsFiniteFloat(nz) &&
            IsFiniteFloat(qx) && IsFiniteFloat(qy) && IsFiniteFloat(qz) && IsFiniteFloat(qw) &&
            Math.Abs(nx - ox) <= 10f && Math.Abs(ny - oy) <= 10f && Math.Abs(nz - oz) <= 10f)
        {
            double qLenSq = (double)qx * qx + (double)qy * qy + (double)qz * qz + (double)qw * qw;
            if (qLenSq >= 0.90 && qLenSq <= 1.10)
            {
                double rawFx = 1.0 - 2.0 * ((double)qy * qy + (double)qz * qz);
                double rawFy = 2.0 * ((double)qx * qy + (double)qw * qz);
                double lenSq = rawFx * rawFx + rawFy * rawFy;
                if (lenSq > 1e-6)
                {
                    double invLen = 1.0 / Math.Sqrt(lenSq);
                    data.NtwFx = rawFx * invLen;
                    data.NtwFy = rawFy * invLen;
                    data.NtwYawDeg = (float)(Math.Atan2(data.NtwFy, data.NtwFx) * (180.0 / Math.PI));
                    data.HasNtwFacing = true;
                }
            }
        }

        float pitch = BitConverter.ToSingle(_sceneWindowBuf, absOff + 12);
        float yaw = BitConverter.ToSingle(_sceneWindowBuf, absOff + 16);
        float roll = BitConverter.ToSingle(_sceneWindowBuf, absOff + 20);
        if (IsFiniteFloat(pitch) && IsFiniteFloat(yaw) && IsFiniteFloat(roll) &&
            Math.Abs(pitch) <= 95f && Math.Abs(yaw) <= 360f && Math.Abs(roll) <= 95f)
        {
            double yawRad = (double)yaw * (Math.PI / 180.0);
            data.AbsRotFx = Math.Cos(yawRad);
            data.AbsRotFy = Math.Sin(yawRad);
            data.AbsPitchDeg = pitch;
            data.AbsYawDeg = yaw;
            data.AbsRollDeg = roll;
            data.HasAbsRotFacing = true;
        }

        if (data.HasNtwFacing)
        {
            data.Fx = data.NtwFx;
            data.Fy = data.NtwFy;
            data.HasFacing = true;
        }
        else if (data.HasAbsRotFacing)
        {
            data.Fx = data.AbsRotFx;
            data.Fy = data.AbsRotFy;
            data.HasFacing = true;
        }

        return true;
    }

    private static bool IsSamePawnInstance(PawnState prev, ulong identityPtr, int entityHandle, ulong sceneNodePtr)
    {
        if (prev.IdentityPtr != identityPtr)
            return false;
        if (prev.EntityHandle != 0 && entityHandle != 0 && prev.EntityHandle != entityHandle)
            return false;
        if (prev.SceneNodePtr != 0 && sceneNodePtr != 0 && prev.SceneNodePtr != sceneNodePtr)
            return false;
        return true;
    }

    private static PawnState CreateInitialPawnState(
        ulong identityPtr,
        int entityHandle,
        ulong sceneNodePtr,
        int combatState,
        int abilitySlot,
        bool hasParry,
        bool hasStun,
        float velSpeedXY,
        float distSq,
        DateTime nowUtc)
    {
        PawnState initial;
        initial.IdentityPtr = identityPtr;
        initial.EntityHandle = entityHandle;
        initial.SceneNodePtr = sceneNodePtr;
        initial.PrevCombatState = combatState;
        initial.PrevAbilitySlot = abilitySlot;
        initial.PrevHasParry = hasParry;
        initial.PrevHasStun = hasStun;
        initial.PrevVelSpeedXY = velSpeedXY;
        initial.LastDistSq = distSq;
        initial.LastMeleeUtc = DateTime.MinValue;
        initial.LastLightEdgeUtc = DateTime.MinValue;
        initial.LastParryUtc = DateTime.MinValue;
        initial.MeleeSuppressUntilUtc = hasParry ? nowUtc.AddMilliseconds(ParryMeleeSuppressMs) : DateTime.MinValue;
        initial.InHeavyLunge = false;
        initial.LastModFlagUtc = (hasParry || hasStun) ? nowUtc : DateTime.MinValue;
        initial.ParryLatched = false;
        initial.ParryLatchUntilUtc = DateTime.MinValue;
        return initial;
    }

    private void UpdateOwnParryAndRawState(
        ProcessMemory mem,
        ulong moduleBase,
        uint moduleSize,
        ulong localPawn,
        ref PawnWindowData localData,
        int entityHandle,
        DateTime nowUtc,
        out bool parrySuppressMelee,
        out bool parryReady,
        out bool parrying,
        out int combatStateRaw)
    {
        combatStateRaw = localData.CombatState;

        bool hasParry;
        bool hasParryCooldown;
        bool unusedStun;
        ScanPawnModifiers(mem, moduleBase, moduleSize, localData.ModPropPtr, true, true, false, out hasParry, out hasParryCooldown, out unusedStun);
        parryReady = !hasParryCooldown;
        parrying = hasParry;

        PawnState prev;
        bool hadPrev = _states.TryGetValue(localPawn, out prev);
        if (!hadPrev || !IsSamePawnInstance(prev, localData.IdentityPtr, entityHandle, localData.SceneNodePtr))
        {
            if (hadPrev && localPawn == _ownMeleeOwnerPawn)
            {
                ClearOwnMeleeCache();
                _lastOwnAbilDiscoverUtc = DateTime.MinValue;
                _ownMeleeRetryDelayMs = 0.0;
            }
            _states[localPawn] = CreateInitialPawnState(
                localData.IdentityPtr,
                entityHandle,
                localData.SceneNodePtr,
                combatStateRaw,
                localData.AbilitySlot,
                hasParry,
                false,
                0f,
                0f,
                nowUtc);
            parrySuppressMelee = hasParry;
            return;
        }

        bool parryEdge = !prev.PrevHasParry && hasParry;
        DateTime lastParryUtc = prev.LastParryUtc;
        DateTime meleeSuppressUntil = prev.MeleeSuppressUntilUtc;
        if (parryEdge)
        {
            meleeSuppressUntil = nowUtc.AddMilliseconds(ParryMeleeSuppressMs);
            if (lastParryUtc == DateTime.MinValue || (nowUtc - lastParryUtc).TotalMilliseconds >= EventDebounceMs)
            {
                OwnParryCount++;
                lastParryUtc = nowUtc;
            }
        }

        parrySuppressMelee = parryEdge || hasParry || (meleeSuppressUntil != DateTime.MinValue && nowUtc < meleeSuppressUntil);

        PawnState next;
        next.IdentityPtr = localData.IdentityPtr;
        next.EntityHandle = entityHandle;
        next.SceneNodePtr = localData.SceneNodePtr;
        next.PrevCombatState = combatStateRaw;
        next.PrevAbilitySlot = localData.AbilitySlot;
        next.PrevHasParry = hasParry;
        next.PrevHasStun = false;
        next.PrevVelSpeedXY = 0f;
        next.LastDistSq = 0f;
        next.LastMeleeUtc = DateTime.MinValue;
        next.LastLightEdgeUtc = DateTime.MinValue;
        next.LastParryUtc = lastParryUtc;
        next.MeleeSuppressUntilUtc = meleeSuppressUntil;
        next.InHeavyLunge = false;
        next.LastModFlagUtc = hasParry ? nowUtc : DateTime.MinValue;
        next.ParryLatched = false;
        next.ParryLatchUntilUtc = DateTime.MinValue;
        _states[localPawn] = next;
    }

    private void RefreshOwnMeleeAbilityIfNeeded(
        ProcessMemory mem,
        ulong entityListPtr,
        ulong localPawn,
        DateTime nowUtc)
    {
        if (localPawn != _ownMeleeOwnerPawn)
        {
            ClearOwnMeleeCache();
            _ownMeleeOwnerPawn = localPawn;
            _lastOwnAbilDiscoverUtc = DateTime.MinValue;
            _ownMeleeRetryDelayMs = 0.0;
        }

        if (localPawn == 0)
            return;

        if (_ownMeleeAbil != 0)
        {
            if (VerifyAbilityStillValid(mem, _ownMeleeAbil, _ownMeleeDesignerPtr, _ownMeleeOwnerHandle))
                return;
            ClearOwnMeleeCache();
        }

        if (_lastOwnAbilDiscoverUtc != DateTime.MinValue &&
            (nowUtc - _lastOwnAbilDiscoverUtc).TotalMilliseconds < _ownMeleeRetryDelayMs)
        {
            return;
        }

        _lastOwnAbilDiscoverUtc = nowUtc;

        ulong bestEntity;
        ulong bestDesignerPtr;
        int bestOwnerHandle;
        DiscoverOwnMeleeAbility(
            mem,
            entityListPtr,
            localPawn,
            out bestEntity,
            out bestDesignerPtr,
            out bestOwnerHandle);

        if (bestEntity != 0)
        {
            if (bestEntity != _ownMeleeAbil)
                _ownMeleeState = new MeleeAbilityTrack();
            _ownMeleeAbil = bestEntity;
            _ownMeleeDesignerPtr = bestDesignerPtr;
            _ownMeleeOwnerHandle = bestOwnerHandle;
            _ownMeleeRetryDelayMs = 0.0;
        }
        else
        {
            ClearOwnMeleeCache();
            _ownMeleeRetryDelayMs = (_ownMeleeRetryDelayMs < OwnMeleeRetryInitialMs)
                ? OwnMeleeRetryInitialMs
                : Math.Min(OwnMeleeRetryMaxMs, _ownMeleeRetryDelayMs * 2.0);
        }
    }

    private void UpdateOwnMelee(
        ProcessMemory mem,
        DateTime nowUtc,
        bool parrySuppressMelee)
    {
        if (_ownMeleeAbil == 0)
            return;

        float castCompleted;
        float castDelayStart;
        float channelStart;
        byte shouldBeExecuted;
        byte channeling;
        byte inCastDelay;

        if (!TryReadAbilityBlock(
                mem,
                _ownMeleeAbil,
                out castCompleted,
                out castDelayStart,
                out channelStart,
                out shouldBeExecuted,
                out channeling,
                out inCastDelay))
        {
            ClearOwnMeleeCache();
            return;
        }

        if (!_ownMeleeState.Initialized)
        {
            _ownMeleeState.Initialized = true;
            _ownMeleeState.CastCompleted = SanitizeTimestamp(castCompleted);
            _ownMeleeState.CastDelayStart = SanitizeTimestamp(castDelayStart);
            _ownMeleeState.ChannelStart = SanitizeTimestamp(channelStart);
            _ownMeleeState.ShouldBeExecuted = shouldBeExecuted;
            _ownMeleeState.Channeling = channeling;
            _ownMeleeState.InCastDelay = inCastDelay;
            _ownMeleeState.PendingCompletion = false;
            _ownMeleeState.HoldEndedUtc = DateTime.MinValue;
            _ownMeleeState.LastCountUtc = DateTime.MinValue;
            return;
        }

        bool castCompletedUp = IsTimestampIncreased(_ownMeleeState.CastCompleted, castCompleted);
        bool castDelayStartUp = IsTimestampIncreased(_ownMeleeState.CastDelayStart, castDelayStart);
        bool channelStartUp = IsTimestampIncreased(_ownMeleeState.ChannelStart, channelStart);
        bool inCastDelayEdge = (_ownMeleeState.InCastDelay == 0 && inCastDelay == 1);
        bool channelingEdge = (_ownMeleeState.Channeling == 0 && channeling == 1);
        bool shouldExecEdge = (_ownMeleeState.ShouldBeExecuted == 0 && shouldBeExecuted == 1);

        bool startTriggered = castDelayStartUp || channelStartUp || inCastDelayEdge || channelingEdge || shouldExecEdge;
        bool inHoldNow = (inCastDelay == 1 || channeling == 1);

        if (parrySuppressMelee)
        {
            _ownMeleeStartUtc = DateTime.MinValue;
            _ownCastDelayStartUtc = DateTime.MinValue;
        }
        else
        {
            if (startTriggered)
                _ownMeleeStartUtc = nowUtc;
            if (inCastDelay == 1)
            {
                if (_ownCastDelayStartUtc == DateTime.MinValue)
                    _ownCastDelayStartUtc = nowUtc;
            }
            else
            {
                _ownCastDelayStartUtc = DateTime.MinValue;
            }
        }

        _ownHeavyChargeActive = !parrySuppressMelee && (
            channeling == 1
            || (inCastDelay == 1
                && _ownCastDelayStartUtc != DateTime.MinValue
                && (nowUtc - _ownCastDelayStartUtc).TotalMilliseconds >= OwnHeavyCastDelayConfirmMs));

        DateTime holdEndedUtc = _ownMeleeState.HoldEndedUtc;
        if (inHoldNow)
            holdEndedUtc = DateTime.MinValue;
        else if (_ownMeleeState.PendingCompletion && holdEndedUtc == DateTime.MinValue)
            holdEndedUtc = nowUtc;

        bool pendingCompletion = _ownMeleeState.PendingCompletion;
        if (parrySuppressMelee)
        {
            pendingCompletion = false;
            holdEndedUtc = DateTime.MinValue;
        }
        else if (pendingCompletion && !inHoldNow && holdEndedUtc != DateTime.MinValue &&
            (nowUtc - holdEndedUtc).TotalMilliseconds > HoldCancelReleaseGraceMs)
        {
            pendingCompletion = false;
            holdEndedUtc = DateTime.MinValue;
        }

        DateTime lastCountUtc = _ownMeleeState.LastCountUtc;
        if (!parrySuppressMelee)
        {
            if (startTriggered)
            {
                if (lastCountUtc == DateTime.MinValue || (nowUtc - lastCountUtc).TotalMilliseconds >= EventDebounceMs)
                {
                    OwnMeleeCount++;
                    lastCountUtc = nowUtc;
                    pendingCompletion = !castCompletedUp;
                    holdEndedUtc = (pendingCompletion && !inHoldNow) ? nowUtc : DateTime.MinValue;
                }
            }
            else if (castCompletedUp)
            {
                if (_ownMeleeStartUtc == DateTime.MinValue)
                    _ownMeleeStartUtc = nowUtc;
                if (pendingCompletion)
                {
                    pendingCompletion = false;
                    holdEndedUtc = DateTime.MinValue;
                }
                else if (lastCountUtc == DateTime.MinValue || (nowUtc - lastCountUtc).TotalMilliseconds >= EventDebounceMs)
                {
                    OwnMeleeCount++;
                    lastCountUtc = nowUtc;
                }
            }
        }

        _ownMeleeState.CastCompleted = IsValidPositiveTimestamp(castCompleted) ? castCompleted : _ownMeleeState.CastCompleted;
        _ownMeleeState.CastDelayStart = IsValidPositiveTimestamp(castDelayStart) ? castDelayStart : _ownMeleeState.CastDelayStart;
        _ownMeleeState.ChannelStart = IsValidPositiveTimestamp(channelStart) ? channelStart : _ownMeleeState.ChannelStart;
        _ownMeleeState.ShouldBeExecuted = shouldBeExecuted;
        _ownMeleeState.Channeling = channeling;
        _ownMeleeState.InCastDelay = inCastDelay;
        _ownMeleeState.PendingCompletion = pendingCompletion;
        _ownMeleeState.HoldEndedUtc = holdEndedUtc;
        _ownMeleeState.LastCountUtc = lastCountUtc;
    }

    private void ResetOwnHeavyTracking()
    {
        _ownMeleeStartUtc = DateTime.MinValue;
        _ownCastDelayStartUtc = DateTime.MinValue;
        _ownHeavyLungeStartUtc = DateTime.MinValue;
        _ownHeavyChargeActive = false;
        _ownHeavyLungeActive = false;
        _ownSchemaHeavyLatched = false;
        _ownSchemaHold1StartUtc = DateTime.MinValue;
        Thread.VolatileWrite(ref _ownHoldMeleeAttackState, 0);
        _prevSchemaAttackState = -1;
        _prevSchemaAttackType = -1;
        _prevOwnHeavyMeleeActive = false;
        _prevLocalVelXY = 0f;
        _hasPrevLocalVelXY = false;
        OwnHeavyMeleeActive = false;
    }

    private void UpdateOwnHeavyTrackingFast(
        ProcessMemory mem,
        ulong viewMatrixAddr,
        float[] cachedVm,
        ref SceneNodeWindowData localScene,
        bool hasLocalScene,
        ref PawnWindowData localData,
        bool parrySuppress,
        DateTime nowUtc)
    {
        string schemaMsg = _pendingSchemaDiagMsg;
        if (schemaMsg != null)
        {
            _pendingSchemaDiagMsg = null;
            LogFakeCamDiag(nowUtc, schemaMsg);
        }

        if (_ownMeleeAbil != 0)
            UpdateOwnMelee(mem, nowUtc, parrySuppress);

        double fx, fy;
        string unusedTag;
        bool hasViewFwd = TryGetLocalViewForward(
            mem,
            viewMatrixAddr,
            cachedVm,
            ref localScene,
            hasLocalScene,
            out fx,
            out fy,
            out unusedTag);
        UpdateOwnHeavyLungeAndFlag(mem, ref localData, hasViewFwd, fx, fy, parrySuppress, nowUtc);
    }

    private bool TryReadHoldMeleeHeavyState(
        ProcessMemory mem,
        DateTime nowUtc,
        out bool schemaHeavyActive,
        out int attackState,
        out int attackType,
        out byte chargeFx)
    {
        schemaHeavyActive = false;
        attackState = -1;
        attackType = -1;
        chargeFx = 0;

        int stOff = _holdMeleeStateOff;
        int tyOff = _holdMeleeTypeOff;
        int fxOff = _holdMeleeChargeFxOff;
        if (mem == null || _ownMeleeAbil == 0 || stOff <= 0)
        {
            _ownSchemaHold1StartUtc = DateTime.MinValue;
            Thread.VolatileWrite(ref _ownHoldMeleeAttackState, 0);
            return false;
        }

        if (!mem.ReadBytes(_ownMeleeAbil + (ulong)stOff, _u32Buf, 4))
            return false;

        int rawState = BitConverter.ToInt32(_u32Buf, 0);
        if (rawState < 0 || rawState > 16)
            return false;

        attackState = rawState;
        Thread.VolatileWrite(ref _ownHoldMeleeAttackState, rawState);

        if (tyOff > 0 && mem.ReadBytes(_ownMeleeAbil + (ulong)tyOff, _u32Buf, 4))
            attackType = BitConverter.ToInt32(_u32Buf, 0);

        if (fxOff > 0 && mem.ReadBytes(_ownMeleeAbil + (ulong)fxOff, _u8Buf, 1))
            chargeFx = _u8Buf[0];

        if (attackState == 0)
        {
            _ownSchemaHeavyLatched = false;
            _ownSchemaHold1StartUtc = DateTime.MinValue;
            schemaHeavyActive = false;
            return true;
        }

        if (attackState == 1)
        {
            if (_ownSchemaHold1StartUtc == DateTime.MinValue)
                _ownSchemaHold1StartUtc = nowUtc;
        }
        else
        {
            _ownSchemaHold1StartUtc = DateTime.MinValue;
        }

        bool isLightType = (tyOff > 0 && attackType == 1);
        bool hasFx = (fxOff > 0);
        double hold1Ms = (attackState == 1 && _ownSchemaHold1StartUtc != DateTime.MinValue)
            ? (nowUtc - _ownSchemaHold1StartUtc).TotalMilliseconds
            : 0.0;
        bool hold1Committed = (attackState == 1) && ((hasFx && chargeFx != 0) || hold1Ms >= OwnHeavyChargeCommitFallbackMs);
        bool isHeavyState = hold1Committed || attackState == 2 || attackState == 3 || attackState == 5 || (tyOff > 0 && attackType == 2);
        if (isHeavyState && !isLightType)
            _ownSchemaHeavyLatched = true;
        else if (isLightType)
            _ownSchemaHeavyLatched = false;

        schemaHeavyActive = !isLightType && (isHeavyState || (attackState == 4 && _ownSchemaHeavyLatched));
        return true;
    }

    private void UpdateOwnHeavyLungeAndFlag(
        ProcessMemory mem,
        ref PawnWindowData localData,
        bool hasViewForward,
        double viewFx,
        double viewFy,
        bool parrySuppress,
        DateTime nowUtc)
    {
        if (parrySuppress)
        {
            ResetOwnHeavyTracking();
            return;
        }

        double fwdSpeed = hasViewForward
            ? ((double)localData.Vx * viewFx + (double)localData.Vy * viewFy)
            : (double)localData.VelSpeedXY;

        double velAngDeg = 180.0;
        if (hasViewForward && localData.VelSpeedXY > 1f)
        {
            double vnx, vny;
            if (ComputeHorizontalDirection(localData.Vx, localData.Vy, out vnx, out vny))
            {
                double dot = Math.Max(-1.0, Math.Min(1.0, vnx * viewFx + vny * viewFy));
                velAngDeg = Math.Acos(dot) * (180.0 / Math.PI);
            }
        }

        bool schemaHeavyActive;
        int attackState;
        int attackType;
        byte chargeFx;
        bool hasSchema = TryReadHoldMeleeHeavyState(mem, nowUtc, out schemaHeavyActive, out attackState, out attackType, out chargeFx);

        if (hasSchema)
        {
            _ownHeavyChargeActive = schemaHeavyActive;
            _ownHeavyLungeActive = false;
            OwnHeavyMeleeActive = schemaHeavyActive;
        }
        else
        {
            Thread.VolatileWrite(ref _ownHoldMeleeAttackState, 0);
            if (!_ownHeavyLungeActive)
            {
                bool byStartTrigger = _ownMeleeStartUtc != DateTime.MinValue
                    && (nowUtc - _ownMeleeStartUtc).TotalMilliseconds <= OwnHeavyLungeWindowMs
                    && localData.VelSpeedXY >= OwnHeavyLungeStartVel
                    && (!hasViewForward || fwdSpeed >= OwnHeavyLungeForwardVel);

                bool byVelRamp = _hasPrevLocalVelXY
                    && _prevLocalVelXY < FallbackOwnHeavyLungePrevMaxVel
                    && localData.VelSpeedXY >= FallbackOwnHeavyLungeStartVel
                    && localData.VelSpeedXY <= FallbackOwnHeavyLungeMaxVel
                    && hasViewForward
                    && fwdSpeed >= FallbackOwnHeavyLungeForwardVel
                    && velAngDeg <= FallbackOwnHeavyLungeMaxAngleDeg;

                if (byStartTrigger || byVelRamp)
                {
                    _ownHeavyLungeActive = true;
                    _ownHeavyLungeStartUtc = nowUtc;
                }
            }
            else if (localData.VelSpeedXY < OwnHeavyLungeKeepVel
                || (nowUtc - _ownHeavyLungeStartUtc).TotalMilliseconds > OwnHeavyLungeMaxMs)
            {
                _ownHeavyLungeActive = false;
                _ownHeavyLungeStartUtc = DateTime.MinValue;
            }

            OwnHeavyMeleeActive = _ownHeavyChargeActive || _ownHeavyLungeActive;
        }

        _prevLocalVelXY = localData.VelSpeedXY;
        _hasPrevLocalVelXY = true;

        if (hasSchema && (attackState != _prevSchemaAttackState || attackType != _prevSchemaAttackType))
        {
            if (!(_prevSchemaAttackState == -1 && attackState == 0))
            {
                LogFakeCamDiag(
                    nowUtc,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "FAKE_CAM_STATE st={0}->{1} ty={2}->{3} fx={4} heavy={5}",
                        _prevSchemaAttackState,
                        attackState,
                        _prevSchemaAttackType,
                        attackType,
                        chargeFx,
                        OwnHeavyMeleeActive ? 1 : 0));
            }
            _prevSchemaAttackState = attackState;
            _prevSchemaAttackType = attackType;
        }

        if (OwnHeavyMeleeActive && !_prevOwnHeavyMeleeActive)
        {
            LogFakeCamDiag(
                nowUtc,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "FAKE_CAM_HEAVY_ON schema={0} st={1} ty={2} fx={3} chg={4} lng={5} vel={6:0.0} fwd={7:0.0}",
                    hasSchema ? 1 : 0,
                    attackState,
                    attackType,
                    chargeFx,
                    _ownHeavyChargeActive ? 1 : 0,
                    _ownHeavyLungeActive ? 1 : 0,
                    localData.VelSpeedXY,
                    fwdSpeed));
        }

        _prevOwnHeavyMeleeActive = OwnHeavyMeleeActive;
    }

    private void ClearOwnMeleeCache()
    {
        _ownMeleeAbil = 0;
        _ownMeleeDesignerPtr = 0;
        _ownMeleeOwnerHandle = 0;
        _ownMeleeState = new MeleeAbilityTrack();
        ResetOwnHeavyTracking();
    }

    private bool VerifyAbilityStillValid(ProcessMemory mem, ulong abilEntity, ulong expectedDesignerPtr, int expectedOwnerHandle)
    {
        if (!ProcessMemory.IsValidUserAddress(abilEntity))
            return false;

        ulong identity = ReadPtrFast(mem, abilEntity + OffIdentity);
        if (!ProcessMemory.IsValidUserAddress(identity))
            return false;

        ulong designerPtr = ReadPtrFast(mem, identity + OffIdentityDesigner);
        if (designerPtr == 0 || designerPtr != expectedDesignerPtr)
            return false;

        int ownerHandle = ReadIntFast(mem, abilEntity + OffOwnerHandle);
        return ownerHandle != 0 && ownerHandle == expectedOwnerHandle;
    }

    private void DiscoverOwnMeleeAbility(
        ProcessMemory mem,
        ulong entityListPtr,
        ulong localPawn,
        out ulong bestEntity,
        out ulong bestDesignerPtr,
        out int bestOwnerHandle)
    {
        bestEntity = 0;
        bestDesignerPtr = 0;
        bestOwnerHandle = 0;

        if (!ProcessMemory.IsValidUserAddress(entityListPtr) || !ProcessMemory.IsValidUserAddress(localPawn))
            return;

        int stride = Offsets.Stride;
        if (stride <= 0 || stride > 0x1000) stride = DefaultStride;

        ulong chunkArray = Offsets.HasEntityListLayout
            ? Offsets.GetChunkArrayFromFlag(entityListPtr, Offsets.EntityListUsesHolderOffset)
            : 0UL;
        if (!ProcessMemory.IsValidUserAddress(chunkArray))
        {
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
        }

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

        _seenInDiscover.Clear();
        _meleeDesignerCache.Clear();
        int bestPriority = 0;

        for (int chunkIdx = 0; chunkIdx < ChunkCount; chunkIdx++)
        {
            ulong chunk = _chunks[chunkIdx];
            if (!ProcessMemory.IsValidUserAddress(chunk)) continue;
            if (!Offsets.ReadChunkBytesSafe(mem, chunk, _chunkBuf, chunkSize)) continue;

            for (int slot = 0; slot < ChunkSlots; slot++)
            {
                ulong entity = BitConverter.ToUInt64(_chunkBuf, slot * stride);
                if (!ProcessMemory.IsValidUserAddress(entity) || !_seenInDiscover.Add(entity))
                    continue;

                ulong identity = ReadPtrFast(mem, entity + OffIdentity);
                if (!ProcessMemory.IsValidUserAddress(identity)) continue;

                ulong designerPtr = ReadPtrFast(mem, identity + OffIdentityDesigner);
                if (!ProcessMemory.IsValidUserAddress(designerPtr)) continue;

                int priority;
                if (!_meleeDesignerCache.TryGetValue(designerPtr, out priority))
                {
                    string name = mem.ReadName(designerPtr, 64);
                    priority = ClassifyMeleeAbility(name);
                    _meleeDesignerCache[designerPtr] = priority;
                }

                if (priority <= bestPriority) continue;

                int ownerHandle;
                ulong owner = ResolveOwner(mem, entity, stride, out ownerHandle);
                if (owner != localPawn) continue;

                bestEntity = entity;
                bestDesignerPtr = designerPtr;
                bestOwnerHandle = ownerHandle;
                bestPriority = priority;
                if (bestPriority >= 2)
                    return;
            }
        }
    }

    private static int ClassifyMeleeAbility(string designer)
    {
        if (string.IsNullOrEmpty(designer)) return 0;
        if (designer.IndexOf("parry", StringComparison.OrdinalIgnoreCase) >= 0
            || designer.IndexOf("upgrade", StringComparison.OrdinalIgnoreCase) >= 0
            || designer.IndexOf("item", StringComparison.OrdinalIgnoreCase) >= 0
            || designer.IndexOf("trooper", StringComparison.OrdinalIgnoreCase) >= 0
            || designer.IndexOf("creep", StringComparison.OrdinalIgnoreCase) >= 0
            || designer.IndexOf("modifier", StringComparison.OrdinalIgnoreCase) >= 0
            || designer.IndexOf("projectile", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return 0;
        }
        if (designer.IndexOf("hold_melee", StringComparison.OrdinalIgnoreCase) >= 0)
            return 2;
        if (designer.IndexOf("melee", StringComparison.OrdinalIgnoreCase) >= 0)
            return 1;
        return 0;
    }

    private ulong ResolveOwner(ProcessMemory mem, ulong entity, int stride, out int ownerHandle)
    {
        ownerHandle = ReadIntFast(mem, entity + OffOwnerHandle);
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

    /// <summary>
    /// Refreshes local pawn parry readiness and active parry state every tick regardless of pending queue state.
    /// </summary>
    public void RefreshOwnParryState(
        ProcessMemory mem,
        ulong moduleBase,
        uint moduleSize,
        ulong localPawn)
    {
        PawnWindowData localData;
        bool validLocal;
        bool localParrying;
        bool localCooldown;
        RefreshOwnParryStateCore(mem, moduleBase, moduleSize, localPawn, out localData, out validLocal, out localParrying, out localCooldown);
        ParryStatus = ResolveParryStatus(DateTime.UtcNow, localParrying, localCooldown, false, false);
    }

    private void RefreshOwnParryStateCore(
        ProcessMemory mem,
        ulong moduleBase,
        uint moduleSize,
        ulong localPawn,
        out PawnWindowData localData,
        out bool validLocal,
        out bool localParrying,
        out bool localCooldown)
    {
        localData = new PawnWindowData();
        validLocal = false;
        localParrying = false;
        localCooldown = false;

        if (mem != null && mem.IsOpen &&
            ProcessMemory.IsValidUserAddress(localPawn) &&
            TryReadPawnWindow(mem, localPawn, out localData))
        {
            int localHandle;
            if (TryResolvePawnIdentityHandle(mem, localPawn, localData.IdentityPtr, localData.SceneNodePtr, out localHandle))
            {
                validLocal = true;
                bool unusedStun;
                ScanPawnModifiers(mem, moduleBase, moduleSize, localData.ModPropPtr, true, true, false, out localParrying, out localCooldown, out unusedStun);
            }
        }

        OwnParrying = localParrying;
        OwnParryReady = validLocal && !localCooldown;
    }

    private AutoParryStatus ResolveParryStatus(
        DateTime nowUtc,
        bool localParrying,
        bool localCooldown,
        bool blockedByPressCooldown,
        bool blockedByOutOfCone)
    {
        if (localParrying)
            return AutoParryStatus.Parrying;
        if (_pressingUntilUtc != DateTime.MinValue && nowUtc < _pressingUntilUtc)
            return AutoParryStatus.Pressing;
        if (localCooldown || blockedByPressCooldown)
            return AutoParryStatus.Cooldown;
        if (blockedByOutOfCone || (_outOfConeUntilUtc != DateTime.MinValue && nowUtc < _outOfConeUntilUtc))
            return AutoParryStatus.OutOfCone;
        return AutoParryStatus.Waiting;
    }

    private void ClearPendingQueues()
    {
        if (_pendingHeavies.Count > 0) _pendingHeavies.Clear();
        if (_pendingLights.Count > 0) _pendingLights.Clear();
    }

    private bool HasActivePendingHeavyLunge(ulong enemyPawn)
    {
        for (int i = 0; i < _pendingHeavies.Count; i++)
        {
            PendingHeavyAttack item = _pendingHeavies[i];
            if (item.EnemyPawn == enemyPawn && item.Kind == PendingAttackKind.HeavyLunge)
                return true;
        }
        return false;
    }

    private bool HasActivePendingLight(ulong enemyPawn)
    {
        for (int i = 0; i < _pendingLights.Count; i++)
        {
            if (_pendingLights[i].EnemyPawn == enemyPawn)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Advances queued heavy and light auto-parry timers on every tick, re-validates live player view-cone angle
    /// with 2-tick hysteresis immediately before pressing, and refreshes own readiness and status every tick.
    /// </summary>
    public bool ProcessAutoParry(
        ProcessMemory mem,
        ulong moduleBase,
        uint moduleSize,
        ulong localPawn,
        AutoParryConfig parryConfig,
        bool targetForeground,
        int healthOffset,
        float[] viewMatrix = null,
        ulong viewMatrixAddr = 0)
    {
        DateTime nowUtc = DateTime.UtcNow;
        PawnWindowData localData;
        bool validLocal;
        bool localParrying;
        bool localCooldown;
        RefreshOwnParryStateCore(mem, moduleBase, moduleSize, localPawn, out localData, out validLocal, out localParrying, out localCooldown);

        if (mem == null || !mem.IsOpen || !parryConfig.Enabled)
        {
            ClearPendingQueues();
            _outOfConeUntilUtc = DateTime.MinValue;
            ParryStatus = ResolveParryStatus(nowUtc, localParrying, localCooldown, false, false);
            return false;
        }

        if (!parryConfig.LightEnabled && _pendingLights.Count > 0)
            _pendingLights.Clear();

        if (_pendingHeavies.Count == 0 && _pendingLights.Count == 0)
        {
            ParryStatus = ResolveParryStatus(nowUtc, localParrying, localCooldown, false, false);
            return false;
        }

        SceneNodeWindowData localScene = new SceneNodeWindowData();
        bool hasLocalScene = validLocal && TryReadSceneNodeWindow(mem, localData.SceneNodePtr, out localScene);

        double localViewFx = 0.0;
        double localViewFy = 0.0;
        string viewSourceTag = "none";
        bool hasLocalViewForward = validLocal && TryGetLocalViewForward(
            mem,
            viewMatrixAddr,
            viewMatrix,
            ref localScene,
            hasLocalScene,
            out localViewFx,
            out localViewFy,
            out viewSourceTag);

        bool blockedByPressCooldown = false;
        bool blockedByOutOfCone = false;
        bool pressed = false;

        if (_pendingHeavies.Count > 0)
        {
            ProcessPendingHeavies(
                mem,
                nowUtc,
                ref parryConfig,
                targetForeground,
                validLocal,
                localParrying,
                localCooldown,
                healthOffset,
                ref localScene,
                hasLocalScene,
                localViewFx,
                localViewFy,
                hasLocalViewForward,
                viewSourceTag,
                ref pressed,
                ref blockedByPressCooldown,
                ref blockedByOutOfCone);
        }

        if (_pendingLights.Count > 0)
        {
            ProcessPendingLights(
                mem,
                nowUtc,
                ref parryConfig,
                targetForeground,
                validLocal,
                localParrying,
                localCooldown,
                healthOffset,
                ref localScene,
                hasLocalScene,
                localViewFx,
                localViewFy,
                hasLocalViewForward,
                viewSourceTag,
                ref pressed,
                ref blockedByPressCooldown,
                ref blockedByOutOfCone);
        }

        ParryStatus = ResolveParryStatus(nowUtc, localParrying, localCooldown, blockedByPressCooldown, blockedByOutOfCone);
        return pressed;
    }

    private enum PendingStepAction : byte
    {
        Keep = 0,
        Remove = 1,
        Pressed = 2
    }

    private void ProcessPendingHeavies(
        ProcessMemory mem,
        DateTime nowUtc,
        ref AutoParryConfig parryConfig,
        bool targetForeground,
        bool validLocal,
        bool localParrying,
        bool localCooldown,
        int healthOffset,
        ref SceneNodeWindowData localScene,
        bool hasLocalScene,
        double localViewFx,
        double localViewFy,
        bool hasLocalViewForward,
        string viewSourceTag,
        ref bool pressed,
        ref bool blockedByPressCooldown,
        ref bool blockedByOutOfCone)
    {
        double heavyHalfConeDeg = GetEffectiveViewHalfConeDeg(parryConfig.MaxAngleDeg, false);

        int i = 0;
        while (i < _pendingHeavies.Count)
        {
            PendingHeavyAttack item = _pendingHeavies[i];
            PawnWindowData enemyData;
            PawnState st;
            bool hasState;
            SceneNodeWindowData enemyScene;
            double viewAngleDeg;
            bool hasViewAngle;
            float liveDistSq;
            if (!TryPreparePendingEnemy(
                    mem,
                    item.EnemyPawn,
                    healthOffset,
                    nowUtc,
                    ref localScene,
                    hasLocalScene,
                    localViewFx,
                    localViewFy,
                    hasLocalViewForward,
                    out enemyData,
                    out st,
                    out hasState,
                    out enemyScene,
                    out viewAngleDeg,
                    out hasViewAngle,
                    out liveDistSq))
            {
                _pendingHeavies.RemoveAt(i);
                continue;
            }

            float liveDist = (liveDistSq >= 0f && IsFiniteFloat(liveDistSq)) ? (float)Math.Sqrt(liveDistSq) : 0f;
            float liveClosingSpeed = 0f;
            double liveVelAngleDeg = 180.0;
            bool hasLiveClosing = ComputeClosingMetrics(
                enemyData.Vx,
                enemyData.Vy,
                ref enemyScene,
                ref localScene,
                out liveClosingSpeed,
                out liveVelAngleDeg);

            double liveTtiMs = -1.0;
            double desiredLeadMs = BasePreHitboxLeadMs + item.SampledExtraLeadMs;

            if (item.Kind == PendingAttackKind.HeavyCombatState)
            {
                double elapsedMs = (nowUtc - item.EdgeUtc).TotalMilliseconds;
                if (enemyData.VelSpeedXY >= 380f && hasLiveClosing && liveClosingSpeed >= 240f && liveVelAngleDeg <= 55.0)
                {
                    item.Kind = PendingAttackKind.HeavyLunge;
                    RemovePendingLight(item.EnemyPawn);
                }
                else
                {
                    bool stillWindingUp = (enemyData.CombatState == 1 && elapsedMs <= HeavyWindupMaxWaitMs);
                    if (!stillWindingUp)
                    {
                        UpdateTickEnemyFromQueue(item.EnemyPawn, EnemyRecordStatus.Dropped, hasViewAngle, liveDistSq, viewAngleDeg);
                        _pendingHeavies.RemoveAt(i);
                        continue;
                    }

                    if (!item.PressReady)
                    {
                        if (liveDist > HeavyPointBlankMaxDist)
                        {
                            CommitWaitConeStatus(
                                item.EnemyPawn,
                                heavyHalfConeDeg,
                                hasLocalViewForward && hasViewAngle,
                                viewAngleDeg,
                                liveDistSq,
                                hasViewAngle,
                                ref item.ConfirmedInViewCone,
                                ref item.OutOfConeStreak,
                                ref item.LastConeEvalTick,
                                ref item.LastViewAngleDeg,
                                ref blockedByOutOfCone);
                            _pendingHeavies[i] = item;
                            i++;
                            continue;
                        }

                        double windupRemMs = Math.Max(0.0, HeavyWindupDurationMs - elapsedMs);
                        liveTtiMs = windupRemMs;
                        if (elapsedMs < HeavyWindupMinConfirmMs || windupRemMs > desiredLeadMs)
                        {
                            double waitRem = Math.Max(HeavyWindupMinConfirmMs - elapsedMs, windupRemMs - desiredLeadMs);
                            item.TargetPressUtc = nowUtc.AddMilliseconds(Math.Max(0.0, waitRem));
                            CommitWaitConeStatus(
                                item.EnemyPawn,
                                heavyHalfConeDeg,
                                hasLocalViewForward && hasViewAngle,
                                viewAngleDeg,
                                liveDistSq,
                                hasViewAngle,
                                ref item.ConfirmedInViewCone,
                                ref item.OutOfConeStreak,
                                ref item.LastConeEvalTick,
                                ref item.LastViewAngleDeg,
                                ref blockedByOutOfCone);
                            _pendingHeavies[i] = item;
                            i++;
                            continue;
                        }

                        item.PressReady = true;
                        item.TargetPressUtc = nowUtc;
                    }
                }
            }

            if (item.Kind == PendingAttackKind.HeavyLunge)
            {
                bool stillLunging = (enemyData.VelSpeedXY >= 260f && hasLiveClosing && liveClosingSpeed >= 120f && liveVelAngleDeg <= 55.0);
                if (!stillLunging)
                {
                    UpdateTickEnemyFromQueue(item.EnemyPawn, EnemyRecordStatus.Dropped, hasViewAngle, liveDistSq, viewAngleDeg);
                    _pendingHeavies.RemoveAt(i);
                    continue;
                }

                liveTtiMs = EstimateHeavyLungeTtiMs(liveDist, liveClosingSpeed);
                if (!item.PressReady)
                {
                    if (liveTtiMs > desiredLeadMs)
                    {
                        item.TargetPressUtc = nowUtc.AddMilliseconds(liveTtiMs - desiredLeadMs);
                        CommitWaitConeStatus(
                            item.EnemyPawn,
                            heavyHalfConeDeg,
                            hasLocalViewForward && hasViewAngle,
                            viewAngleDeg,
                            liveDistSq,
                            hasViewAngle,
                            ref item.ConfirmedInViewCone,
                            ref item.OutOfConeStreak,
                            ref item.LastConeEvalTick,
                            ref item.LastViewAngleDeg,
                            ref blockedByOutOfCone);
                        _pendingHeavies[i] = item;
                        i++;
                        continue;
                    }

                    item.PressReady = true;
                    item.TargetPressUtc = nowUtc;
                }
            }

            double bodyAngleDeg;
            float unusedBodyDistSq;
            bool hasBodyAngle = ComputeIncomingAttackAngleDeg(ref enemyScene, ref localScene, out bodyAngleDeg, out unusedBodyDistSq);

            PendingStepAction action = TryExecuteReadyParry(
                nowUtc,
                item.Kind,
                item.EnemyPawn,
                ref enemyData,
                ref enemyScene,
                ref localScene,
                ref st,
                hasState,
                targetForeground,
                validLocal,
                localParrying,
                localCooldown,
                hasLocalViewForward,
                viewSourceTag,
                liveDistSq,
                hasViewAngle,
                viewAngleDeg,
                hasBodyAngle,
                bodyAngleDeg,
                parryConfig.MaxDistSq,
                heavyHalfConeDeg,
                HeavyAttackerMaxAngleDeg,
                HeavyPointBlankAttackerMaxAngleDeg,
                HeavyPointBlankAngleDistSq,
                liveTtiMs,
                desiredLeadMs,
                item.SampledExtraLeadMs,
                (nowUtc - item.TargetPressUtc).TotalMilliseconds,
                PendingHeavyMaxAgeMs,
                ref item.ConfirmedInViewCone,
                ref item.OutOfConeStreak,
                ref item.LastConeEvalTick,
                ref item.LastViewAngleDeg,
                ref pressed,
                ref blockedByPressCooldown,
                ref blockedByOutOfCone);

            if (action == PendingStepAction.Keep)
            {
                _pendingHeavies[i] = item;
                i++;
            }
            else
            {
                if (action == PendingStepAction.Pressed)
                    RemovePendingLight(item.EnemyPawn);
                _pendingHeavies.RemoveAt(i);
            }
        }
    }

    private void ProcessPendingLights(
        ProcessMemory mem,
        DateTime nowUtc,
        ref AutoParryConfig parryConfig,
        bool targetForeground,
        bool validLocal,
        bool localParrying,
        bool localCooldown,
        int healthOffset,
        ref SceneNodeWindowData localScene,
        bool hasLocalScene,
        double localViewFx,
        double localViewFy,
        bool hasLocalViewForward,
        string viewSourceTag,
        ref bool pressed,
        ref bool blockedByPressCooldown,
        ref bool blockedByOutOfCone)
    {
        float lightMaxDistSq = GetEffectiveLightMaxDistSq(ref parryConfig);
        double lightHalfConeDeg = GetEffectiveViewHalfConeDeg(parryConfig.MaxAngleDeg, true);

        int i = 0;
        while (i < _pendingLights.Count)
        {
            PendingLightAttack item = _pendingLights[i];
            PawnWindowData enemyData;
            PawnState st;
            bool hasState;
            SceneNodeWindowData enemyScene;
            double viewAngleDeg;
            bool hasViewAngle;
            float liveDistSq;
            if (!TryPreparePendingEnemy(
                    mem,
                    item.EnemyPawn,
                    healthOffset,
                    nowUtc,
                    ref localScene,
                    hasLocalScene,
                    localViewFx,
                    localViewFy,
                    hasLocalViewForward,
                    out enemyData,
                    out st,
                    out hasState,
                    out enemyScene,
                    out viewAngleDeg,
                    out hasViewAngle,
                    out liveDistSq))
            {
                _pendingLights.RemoveAt(i);
                continue;
            }

            double lightElapsedMs = (nowUtc - item.EdgeUtc).TotalMilliseconds;
            bool stillActiveLight = parryConfig.LightEnabled
                && lightElapsedMs <= LightAttackMaxActiveMs
                && enemyData.CombatState == 1
                && enemyData.VelSpeedXY < LightDashMinVelSpeed
                && !HasActivePendingHeavyLunge(item.EnemyPawn);
            if (!stillActiveLight)
            {
                UpdateTickEnemyFromQueue(item.EnemyPawn, EnemyRecordStatus.Dropped, hasViewAngle, liveDistSq, viewAngleDeg);
                _pendingLights.RemoveAt(i);
                continue;
            }

            if (nowUtc < item.TargetPressUtc)
            {
                CommitWaitConeStatus(
                    item.EnemyPawn,
                    lightHalfConeDeg,
                    hasLocalViewForward && hasViewAngle,
                    viewAngleDeg,
                    liveDistSq,
                    hasViewAngle,
                    ref item.ConfirmedInViewCone,
                    ref item.OutOfConeStreak,
                    ref item.LastConeEvalTick,
                    ref item.LastViewAngleDeg,
                    ref blockedByOutOfCone);
                _pendingLights[i] = item;
                i++;
                continue;
            }

            double bodyAngleDeg;
            float unusedBodyDistSq;
            bool hasBodyAngle = ComputeIncomingAttackAngleDeg(ref enemyScene, ref localScene, out bodyAngleDeg, out unusedBodyDistSq);

            PendingStepAction action = TryExecuteReadyParry(
                nowUtc,
                PendingAttackKind.Light,
                item.EnemyPawn,
                ref enemyData,
                ref enemyScene,
                ref localScene,
                ref st,
                hasState,
                targetForeground,
                validLocal,
                localParrying,
                localCooldown,
                hasLocalViewForward,
                viewSourceTag,
                liveDistSq,
                hasViewAngle,
                viewAngleDeg,
                hasBodyAngle,
                bodyAngleDeg,
                lightMaxDistSq,
                lightHalfConeDeg,
                LightAttackerMaxAngleDeg,
                LightPointBlankAttackerMaxAngleDeg,
                LightPointBlankAngleDistSq,
                0.0,
                item.SampledDelayMs,
                item.SampledDelayMs,
                (nowUtc - item.TargetPressUtc).TotalMilliseconds,
                LightPendingMaxAgeMs,
                ref item.ConfirmedInViewCone,
                ref item.OutOfConeStreak,
                ref item.LastConeEvalTick,
                ref item.LastViewAngleDeg,
                ref pressed,
                ref blockedByPressCooldown,
                ref blockedByOutOfCone);

            if (action == PendingStepAction.Keep)
            {
                _pendingLights[i] = item;
                i++;
            }
            else
            {
                if (action == PendingStepAction.Pressed)
                    RemovePendingHeavy(item.EnemyPawn);
                _pendingLights.RemoveAt(i);
            }
        }
    }

    private bool TryPreparePendingEnemy(
        ProcessMemory mem,
        ulong enemyPawn,
        int healthOffset,
        DateTime nowUtc,
        ref SceneNodeWindowData localScene,
        bool hasLocalScene,
        double localViewFx,
        double localViewFy,
        bool hasLocalViewForward,
        out PawnWindowData enemyData,
        out PawnState st,
        out bool hasState,
        out SceneNodeWindowData enemyScene,
        out double viewAngleDeg,
        out bool hasViewAngle,
        out float liveDistSq)
    {
        enemyData = new PawnWindowData();
        st = new PawnState();
        hasState = false;
        enemyScene = new SceneNodeWindowData();
        viewAngleDeg = 180.0;
        hasViewAngle = false;
        liveDistSq = float.MaxValue;

        if (!ProcessMemory.IsValidUserAddress(enemyPawn) ||
            !TryReadPawnWindow(mem, enemyPawn, out enemyData) ||
            (healthOffset >= 0 && Offsets.Health >= 0 && enemyData.Health <= 0))
        {
            return false;
        }

        hasState = _states.TryGetValue(enemyPawn, out st);
        if (hasState && (st.PrevHasParry || st.PrevHasStun))
        {
            UpdateTickEnemyFromQueue(
                enemyPawn,
                st.PrevHasStun ? EnemyRecordStatus.Stunned : EnemyRecordStatus.EnemyParrying,
                false,
                0f,
                0.0);
            return false;
        }

        if (hasState && st.ParryLatched)
        {
            if (!ShouldReleaseEnemyParryLatch(enemyData.CombatState, st.PrevHasStun, false, st.ParryLatchUntilUtc, nowUtc))
            {
                UpdateTickEnemyFromQueue(enemyPawn, EnemyRecordStatus.Latched, false, 0f, 0.0);
                return false;
            }
            st.ParryLatched = false;
            st.ParryLatchUntilUtc = DateTime.MinValue;
            _states[enemyPawn] = st;
        }

        if (!hasLocalScene || !TryReadSceneNodeWindow(mem, enemyData.SceneNodePtr, out enemyScene))
        {
            UpdateTickEnemyFromQueue(enemyPawn, EnemyRecordStatus.Dropped, false, 0f, 0.0);
            return false;
        }

        if (hasLocalViewForward)
        {
            hasViewAngle = ComputePlayerViewAngleToEnemyDeg(
                localViewFx,
                localViewFy,
                ref localScene,
                ref enemyScene,
                out viewAngleDeg,
                out liveDistSq);
        }
        else
        {
            double dx = (double)enemyScene.Ox - (double)localScene.Ox;
            double dy = (double)enemyScene.Oy - (double)localScene.Oy;
            double dz = (double)enemyScene.Oz - (double)localScene.Oz;
            liveDistSq = (float)(dx * dx + dy * dy + dz * dz);
        }

        return true;
    }

    private void CommitWaitConeStatus(
        ulong enemyPawn,
        double halfConeDeg,
        bool hasValidViewAngle,
        double viewAngleDeg,
        float liveDistSq,
        bool hasViewAngle,
        ref bool confirmedInCone,
        ref int outOfConeStreak,
        ref long lastConeEvalTick,
        ref double lastViewAngleDeg,
        ref bool blockedByOutOfCone)
    {
        ConeGateEval waitCone = UpdateItemConeWhileWaiting(
            halfConeDeg,
            hasValidViewAngle,
            viewAngleDeg,
            ref confirmedInCone,
            ref outOfConeStreak,
            ref lastConeEvalTick,
            ref lastViewAngleDeg);
        if (waitCone == ConeGateEval.OutsideConfirmed)
            blockedByOutOfCone = true;
        UpdateTickEnemyFromQueue(
            enemyPawn,
            waitCone == ConeGateEval.OutsideConfirmed ? EnemyRecordStatus.OutOfCone : EnemyRecordStatus.Queued,
            hasViewAngle,
            liveDistSq,
            viewAngleDeg);
    }

    private ConeGateEval UpdateItemConeWhileWaiting(
        double halfConeDeg,
        bool hasViewAngle,
        double viewAngleDeg,
        ref bool confirmedInCone,
        ref int outOfConeStreak,
        ref long lastConeEvalTick,
        ref double lastViewAngleDeg)
    {
        bool sameTick = (lastConeEvalTick == _coneTickSerial);
        ConeGateEval eval = EvaluateViewConeGate(
            halfConeDeg,
            hasViewAngle,
            viewAngleDeg,
            sameTick,
            ref confirmedInCone,
            ref outOfConeStreak);
        lastConeEvalTick = _coneTickSerial;
        if (hasViewAngle)
            lastViewAngleDeg = viewAngleDeg;
        return eval;
    }

    private PendingStepAction TryExecuteReadyParry(
        DateTime nowUtc,
        PendingAttackKind kind,
        ulong enemyPawn,
        ref PawnWindowData enemyData,
        ref SceneNodeWindowData enemyScene,
        ref SceneNodeWindowData localScene,
        ref PawnState st,
        bool hasState,
        bool targetForeground,
        bool validLocal,
        bool localParrying,
        bool localCooldown,
        bool hasLocalViewForward,
        string viewSourceTag,
        float liveDistSq,
        bool hasViewAngle,
        double viewAngleDeg,
        bool hasBodyAngle,
        double bodyAngleDeg,
        float itemMaxDistSq,
        double itemHalfConeDeg,
        double attackerMaxAngleDeg,
        double attackerPointBlankMaxAngleDeg,
        float pointBlankDistSq,
        double liveTtiMs,
        double desiredLeadMs,
        double sampledExtraLeadMs,
        double pastTargetMs,
        double maxAgeMs,
        ref bool confirmedInCone,
        ref int outOfConeStreak,
        ref long lastConeEvalTick,
        ref double lastViewAngleDeg,
        ref bool pressed,
        ref bool blockedByPressCooldown,
        ref bool blockedByOutOfCone)
    {
        ConeGateEval viewConeEval = UpdateItemConeWhileWaiting(
            itemHalfConeDeg,
            hasLocalViewForward && hasViewAngle,
            viewAngleDeg,
            ref confirmedInCone,
            ref outOfConeStreak,
            ref lastConeEvalTick,
            ref lastViewAngleDeg);

        bool expired = pastTargetMs > maxAgeMs;
        if (viewConeEval == ConeGateEval.PendingOutTick1 && pastTargetMs <= maxAgeMs + 25.0)
            expired = false;

        if (pressed)
        {
            UpdateTickEnemyFromQueue(
                enemyPawn,
                expired ? EnemyRecordStatus.Expired : EnemyRecordStatus.Queued,
                hasViewAngle,
                liveDistSq,
                viewAngleDeg);
            return expired ? PendingStepAction.Remove : PendingStepAction.Keep;
        }

        if (!targetForeground || !validLocal)
        {
            UpdateTickEnemyFromQueue(
                enemyPawn,
                expired ? EnemyRecordStatus.Expired : EnemyRecordStatus.WaitFocus,
                hasViewAngle,
                liveDistSq,
                viewAngleDeg);
            return expired ? PendingStepAction.Remove : PendingStepAction.Keep;
        }

        bool inPressCooldown = _lastParryPressUtc != DateTime.MinValue &&
            (nowUtc - _lastParryPressUtc).TotalMilliseconds < ParryPressCooldownMs;

        if (inPressCooldown)
            blockedByPressCooldown = true;

        if (localParrying)
        {
            UpdateTickEnemyFromQueue(
                enemyPawn,
                expired ? EnemyRecordStatus.Expired : EnemyRecordStatus.WaitParrying,
                hasViewAngle,
                liveDistSq,
                viewAngleDeg);
            return expired ? PendingStepAction.Remove : PendingStepAction.Keep;
        }

        if (localCooldown || inPressCooldown)
        {
            UpdateTickEnemyFromQueue(
                enemyPawn,
                expired ? EnemyRecordStatus.Expired : EnemyRecordStatus.WaitCooldown,
                hasViewAngle,
                liveDistSq,
                viewAngleDeg);
            return expired ? PendingStepAction.Remove : PendingStepAction.Keep;
        }

        if (hasViewAngle)
        {
            _hasAttackAngle = true;
            _lastAttackAngleDeg = viewAngleDeg;
            _lastAttackAngleUtc = nowUtc;
            HasAutoParryAngle = true;
            AutoParryAngleDeg = viewAngleDeg;
        }

        if (liveDistSq > itemMaxDistSq)
        {
            UpdateTickEnemyFromQueue(enemyPawn, EnemyRecordStatus.OutOfRange, hasViewAngle, liveDistSq, viewAngleDeg);
            return PendingStepAction.Remove;
        }

        if (viewConeEval == ConeGateEval.PendingOutTick1)
        {
            // Single stray out-of-cone sample does not cancel or drop; re-evaluate on next tick.
            UpdateTickEnemyFromQueue(enemyPawn, EnemyRecordStatus.Queued, hasViewAngle, liveDistSq, viewAngleDeg);
            return PendingStepAction.Keep;
        }

        if (viewConeEval == ConeGateEval.OutsideConfirmed)
        {
            UpdateTickEnemyFromQueue(
                enemyPawn,
                expired ? EnemyRecordStatus.Expired : EnemyRecordStatus.OutOfCone,
                hasViewAngle,
                liveDistSq,
                viewAngleDeg);
            blockedByOutOfCone = true;
            _outOfConeUntilUtc = nowUtc.AddMilliseconds(OutOfConeStatusHoldMs);
            if (_lastOutOfConeDiagUtc == DateTime.MinValue ||
                (nowUtc - _lastOutOfConeDiagUtc).TotalMilliseconds >= DiagOutOfConeCooldownMs)
            {
                _lastOutOfConeDiagUtc = nowUtc;
                string coneDiag = string.Format(
                    CultureInfo.InvariantCulture,
                    "viewAng={0:0.0}/{1:0.0} src={2} streak={3}",
                    viewAngleDeg,
                    itemHalfConeDeg,
                    viewSourceTag,
                    outOfConeStreak);
                LogAttackAngleDiagnostics(nowUtc, "OUT_OF_CONE", kind, enemyPawn, ref enemyData, ref enemyScene, ref localScene, bodyAngleDeg, liveDistSq, coneDiag);
            }
            return expired ? PendingStepAction.Remove : PendingStepAction.Keep;
        }

        double maxAttackerDeg = (liveDistSq <= pointBlankDistSq) ? attackerPointBlankMaxAngleDeg : attackerMaxAngleDeg;
        if (hasBodyAngle && bodyAngleDeg > maxAttackerDeg)
        {
            UpdateTickEnemyFromQueue(
                enemyPawn,
                expired ? EnemyRecordStatus.Expired : EnemyRecordStatus.OutOfCone,
                hasViewAngle,
                liveDistSq,
                viewAngleDeg);
            return expired ? PendingStepAction.Remove : PendingStepAction.Keep;
        }

        string timingDiag = string.Format(
            CultureInfo.InvariantCulture,
            "tti={0:0.0}ms lead={1:0.0}ms extra={2:0.0}ms viewAng={3:0.0}/{4:0.0} src={5}",
            liveTtiMs >= 0.0 ? liveTtiMs : 0.0,
            desiredLeadMs,
            sampledExtraLeadMs,
            hasViewAngle ? viewAngleDeg : -1.0,
            itemHalfConeDeg,
            viewSourceTag);
        UpdateTickEnemyFromQueue(enemyPawn, EnemyRecordStatus.Pressed, hasViewAngle, liveDistSq, viewAngleDeg);
        LogAttackAngleDiagnostics(nowUtc, "PRESS", kind, enemyPawn, ref enemyData, ref enemyScene, ref localScene, bodyAngleDeg, liveDistSq, timingDiag);

        pressed = true;
        _lastParryPressUtc = nowUtc;
        _pressingUntilUtc = nowUtc.AddMilliseconds(PressStatusHoldMs);
        _outOfConeUntilUtc = DateTime.MinValue;

        if (hasState)
        {
            st.ParryLatched = true;
            st.ParryLatchUntilUtc = nowUtc.AddMilliseconds(EnemyParryLatchMs);
            _states[enemyPawn] = st;
        }

        return PendingStepAction.Pressed;
    }

    private static double EstimateHeavyLungeTtiMs(float dist, float closingSpeed)
    {
        double dRem = (double)dist - HeavyHitboxReachDist;
        if (dRem <= 0.0)
            return 0.0;

        double v = Math.Max(420.0, Math.Min((double)HeavyLungeMaxSpeed, (double)closingSpeed));
        double tRamp = (HeavyLungeMaxSpeed - v) / HeavyLungeAccel;
        double dRamp = v * tRamp + 0.5 * HeavyLungeAccel * tRamp * tRamp;

        double tSec;
        if (dRem <= dRamp)
        {
            double disc = v * v + 2.0 * HeavyLungeAccel * dRem;
            tSec = (-v + Math.Sqrt(disc)) / HeavyLungeAccel;
        }
        else
        {
            tSec = tRamp + (dRem - dRamp) / HeavyLungeMaxSpeed;
        }
        return tSec > 0.0 ? tSec * 1000.0 : 0.0;
    }

    private double SampleRandomizedOffsetMs(double baseDelayMs, double jitterMs, double maxClampMs)
    {
        double safeBase = (double.IsNaN(baseDelayMs) || double.IsInfinity(baseDelayMs) || baseDelayMs < 0.0) ? 0.0 : baseDelayMs;
        double safeJitter = (double.IsNaN(jitterMs) || double.IsInfinity(jitterMs) || jitterMs <= 0.0) ? 0.0 : jitterMs;

        double sampled;
        if (safeJitter <= 0.0)
        {
            sampled = safeBase;
        }
        else
        {
            double lo = (safeBase <= 0.0) ? 0.0 : Math.Max(0.0, safeBase - safeJitter);
            double hi = (safeBase <= 0.0) ? safeJitter : (safeBase + safeJitter);
            double span = hi - lo;
            sampled = lo + _rng.NextDouble() * span;
            if (span >= 10.0 && !double.IsNaN(_lastSampledJitter) && Math.Abs(sampled - _lastSampledJitter) < 2.0)
                sampled = lo + _rng.NextDouble() * span;
            _lastSampledJitter = sampled;
        }

        if (sampled < 0.0) sampled = 0.0;
        if (sampled > maxClampMs) sampled = maxClampMs;
        return sampled;
    }

    private void EnqueueHeavyParry(
        ulong enemyPawn,
        DateTime edgeUtc,
        double delayMs,
        double delayJitterMs,
        PendingAttackKind kind,
        bool confirmedInViewCone,
        int outOfConeStreak,
        double viewAngleDeg)
    {
        for (int i = 0; i < _pendingHeavies.Count; i++)
        {
            if (_pendingHeavies[i].EnemyPawn == enemyPawn)
            {
                PendingHeavyAttack updated = _pendingHeavies[i];
                bool keepExistingSample = (updated.Kind == PendingAttackKind.HeavyCombatState && kind == PendingAttackKind.HeavyLunge);
                double sampled = keepExistingSample
                    ? updated.SampledExtraLeadMs
                    : SampleRandomizedOffsetMs(delayMs, delayJitterMs, HeavyMaxDelayClampMs);
                updated.EdgeUtc = edgeUtc;
                updated.SampledExtraLeadMs = sampled;
                updated.TargetPressUtc = edgeUtc;
                updated.PressReady = false;
                updated.Kind = kind;
                updated.ConfirmedInViewCone = confirmedInViewCone;
                updated.OutOfConeStreak = outOfConeStreak;
                updated.LastConeEvalTick = _coneTickSerial;
                updated.LastViewAngleDeg = viewAngleDeg;
                _pendingHeavies[i] = updated;
                return;
            }
        }

        PendingHeavyAttack added;
        added.EnemyPawn = enemyPawn;
        added.EdgeUtc = edgeUtc;
        added.SampledExtraLeadMs = SampleRandomizedOffsetMs(delayMs, delayJitterMs, HeavyMaxDelayClampMs);
        added.TargetPressUtc = edgeUtc;
        added.PressReady = false;
        added.Kind = kind;
        added.ConfirmedInViewCone = confirmedInViewCone;
        added.OutOfConeStreak = outOfConeStreak;
        added.LastConeEvalTick = _coneTickSerial;
        added.LastViewAngleDeg = viewAngleDeg;
        _pendingHeavies.Add(added);
    }

    private void EnqueueLightParry(
        ulong enemyPawn,
        DateTime edgeUtc,
        double delayMs,
        double delayJitterMs,
        bool confirmedInViewCone,
        int outOfConeStreak,
        double viewAngleDeg)
    {
        for (int i = 0; i < _pendingLights.Count; i++)
        {
            if (_pendingLights[i].EnemyPawn == enemyPawn)
                return;
        }

        double sampled = SampleRandomizedOffsetMs(delayMs, delayJitterMs, LightMaxDelayMs);
        PendingLightAttack added;
        added.EnemyPawn = enemyPawn;
        added.EdgeUtc = edgeUtc;
        added.SampledDelayMs = sampled;
        added.TargetPressUtc = edgeUtc.AddMilliseconds(sampled);
        added.ConfirmedInViewCone = confirmedInViewCone;
        added.OutOfConeStreak = outOfConeStreak;
        added.LastConeEvalTick = _coneTickSerial;
        added.LastViewAngleDeg = viewAngleDeg;
        _pendingLights.Add(added);
    }

    private static bool ShouldReleaseEnemyParryLatch(
        int combatState,
        bool hasStun,
        bool heavyCombatEdge,
        DateTime latchUntilUtc,
        DateTime nowUtc)
    {
        return combatState == 0
            || combatState == 3
            || hasStun
            || heavyCombatEdge
            || latchUntilUtc == DateTime.MinValue
            || nowUtc >= latchUntilUtc;
    }

    private void RemovePendingHeavy(ulong enemyPawn)
    {
        for (int i = _pendingHeavies.Count - 1; i >= 0; i--)
        {
            if (_pendingHeavies[i].EnemyPawn == enemyPawn)
                _pendingHeavies.RemoveAt(i);
        }
    }

    private void RemovePendingLight(ulong enemyPawn)
    {
        for (int i = _pendingLights.Count - 1; i >= 0; i--)
        {
            if (_pendingLights[i].EnemyPawn == enemyPawn)
                _pendingLights.RemoveAt(i);
        }
    }

    private void RemovePendingParry(ulong enemyPawn)
    {
        RemovePendingHeavy(enemyPawn);
        RemovePendingLight(enemyPawn);
    }

    private bool UpdateEnemyPawnCore(
        ProcessMemory mem,
        ulong moduleBase,
        uint moduleSize,
        ulong validLocalPawn,
        ref SceneNodeWindowData localScene,
        bool hasLocalScene,
        double localViewFx,
        double localViewFy,
        bool hasLocalViewForward,
        string viewSourceTag,
        ulong pawnAddr,
        float distSq,
        AutoParryConfig parryConfig,
        DateTime nowUtc,
        out int combatState,
        out bool hasEnemyAngle,
        out double enemyAngleDeg)
    {
        combatState = 0;
        hasEnemyAngle = false;
        enemyAngleDeg = 180.0;

        PawnWindowData pawnData;
        if (!TryReadPawnWindow(mem, pawnAddr, out pawnData))
        {
            _states.Remove(pawnAddr);
            RemovePendingParry(pawnAddr);
            return false;
        }

        SceneNodeWindowData enemyScene;
        if (!TryReadSceneNodeWindow(mem, pawnData.SceneNodePtr, out enemyScene))
            return false;

        combatState = pawnData.CombatState;

        PawnState prev;
        bool hasPrev = _states.TryGetValue(pawnAddr, out prev);
        bool samePtrs = hasPrev
            && prev.IdentityPtr == pawnData.IdentityPtr
            && (prev.SceneNodePtr == 0 || pawnData.SceneNodePtr == 0 || prev.SceneNodePtr == pawnData.SceneNodePtr);

        int entityHandle = samePtrs ? prev.EntityHandle : 0;
        if (!samePtrs)
        {
            if (!TryReadEntityIdentityHandle(mem, pawnAddr, pawnData.IdentityPtr, out entityHandle))
            {
                _states.Remove(pawnAddr);
                RemovePendingParry(pawnAddr);
                return false;
            }
            if (!hasPrev || !IsSamePawnInstance(prev, pawnData.IdentityPtr, entityHandle, pawnData.SceneNodePtr))
                hasPrev = false;
        }

        float effectiveDistSq = distSq;
        float liveDistSq = float.MaxValue;
        double enemyViewAngleDeg = 180.0;
        bool hasEnemyViewAngle = false;
        double enemyBodyAngleDeg = 180.0;
        bool hasEnemyBodyAngle = false;
        if (hasLocalScene)
        {
            double dx = (double)enemyScene.Ox - (double)localScene.Ox;
            double dy = (double)enemyScene.Oy - (double)localScene.Oy;
            double dz = (double)enemyScene.Oz - (double)localScene.Oz;
            liveDistSq = (float)(dx * dx + dy * dy + dz * dz);
            if (IsFiniteFloat(liveDistSq) && liveDistSq >= 0f)
                effectiveDistSq = liveDistSq;

            if (hasLocalViewForward)
            {
                float unusedViewDistSq;
                hasEnemyViewAngle = ComputePlayerViewAngleToEnemyDeg(
                    localViewFx,
                    localViewFy,
                    ref localScene,
                    ref enemyScene,
                    out enemyViewAngleDeg,
                    out unusedViewDistSq);
            }

            float unusedBodyDistSq;
            hasEnemyBodyAngle = ComputeIncomingAttackAngleDeg(ref enemyScene, ref localScene, out enemyBodyAngleDeg, out unusedBodyDistSq);
            hasEnemyAngle = hasEnemyViewAngle;
            enemyAngleDeg = hasEnemyViewAngle ? enemyViewAngleDeg : 180.0;
        }

        float closingSpeed = 0f;
        double velAngleDeg = 180.0;
        bool hasClosingMetrics = hasLocalScene
            && ComputeClosingMetrics(pawnData.Vx, pawnData.Vy, ref enemyScene, ref localScene, out closingSpeed, out velAngleDeg);

        bool fromInitialLunge = false;
        if (!hasPrev)
        {
            bool initialActiveLunge =
                (combatState == 1 && pawnData.VelSpeedXY >= 380f && (!hasClosingMetrics || (closingSpeed >= 260f && velAngleDeg <= 45.0)))
                || (hasClosingMetrics && pawnData.VelSpeedXY >= 480f && closingSpeed >= 360f && velAngleDeg <= 35.0);

            RemovePendingParry(pawnAddr);
            if (!initialActiveLunge)
            {
                _states[pawnAddr] = CreateInitialPawnState(
                    pawnData.IdentityPtr,
                    entityHandle,
                    pawnData.SceneNodePtr,
                    combatState,
                    pawnData.AbilitySlot,
                    false,
                    false,
                    pawnData.VelSpeedXY,
                    effectiveDistSq,
                    nowUtc);
                if (combatState != 0)
                {
                    LogEnemyStateDiag(
                        nowUtc,
                        "STATE_INIT",
                        pawnAddr,
                        -1,
                        combatState,
                        pawnData.AbilitySlot,
                        pawnData.VelSpeedXY,
                        closingSpeed,
                        effectiveDistSq,
                        hasEnemyAngle,
                        enemyAngleDeg,
                        false,
                        false,
                        false,
                        false,
                        false);
                }
                RecordTickEnemy(
                    pawnAddr,
                    effectiveDistSq,
                    combatState,
                    hasEnemyAngle,
                    enemyAngleDeg,
                    parryConfig.Enabled ? EnemyRecordStatus.None : EnemyRecordStatus.Off);
                return true;
            }

            fromInitialLunge = true;
            prev = CreateInitialPawnState(
                pawnData.IdentityPtr,
                entityHandle,
                pawnData.SceneNodePtr,
                combatState,
                pawnData.AbilitySlot,
                false,
                false,
                0f,
                effectiveDistSq,
                nowUtc);
        }

        bool inHeavyLunge = prev.InHeavyLunge;
        if (inHeavyLunge && (pawnData.VelSpeedXY < 260f || (hasClosingMetrics && closingSpeed < 100f)))
            inHeavyLunge = false;

        bool lightCombatEdge = (!fromInitialLunge && prev.PrevCombatState == 0 && combatState == 1);
        bool heavyCombatEdge = lightCombatEdge;

        float velDelta = pawnData.VelSpeedXY - prev.PrevVelSpeedXY;
        bool heavyLungeWhileState1 = !inHeavyLunge && (combatState == 1) && (
            (prev.PrevVelSpeedXY < 360f && pawnData.VelSpeedXY >= 380f)
            || (hasClosingMetrics && pawnData.VelSpeedXY >= 340f && velDelta >= 120f && closingSpeed >= 260f && velAngleDeg <= 45.0)
            || (hasClosingMetrics && pawnData.VelSpeedXY >= 460f && velDelta >= 60f && closingSpeed >= 320f && velAngleDeg <= 45.0)
        );

        float fallbackMaxDistSq = Math.Max(450f * 450f, parryConfig.MaxDistSq);
        bool distShrinking = (prev.LastDistSq < 0f || effectiveDistSq < prev.LastDistSq - 15f);
        bool heavyLungeFallback = !inHeavyLunge
            && (combatState != 1)
            && hasLocalScene
            && hasClosingMetrics
            && effectiveDistSq >= 0f
            && effectiveDistSq <= fallbackMaxDistSq
            && distShrinking
            && closingSpeed >= 340f
            && velAngleDeg <= 35.0
            && ((prev.PrevVelSpeedXY >= 320f && pawnData.VelSpeedXY >= 480f && velDelta > 15f)
                || (pawnData.VelSpeedXY >= 520f && velDelta >= 80f)
                || (effectiveDistSq <= HeavyPointBlankTick0MaxDist * HeavyPointBlankTick0MaxDist && prev.PrevVelSpeedXY < 320f && pawnData.VelSpeedXY >= 410f && velDelta >= 140f)
                || (fromInitialLunge && pawnData.VelSpeedXY >= 480f));

        bool heavyLungeEdge = heavyLungeWhileState1 || heavyLungeFallback;
        if (heavyLungeEdge)
        {
            inHeavyLunge = true;
            RemovePendingLight(pawnAddr);
        }

        bool isHeavySignal = heavyCombatEdge || heavyLungeEdge;

        bool isDashOrLungeSpeed = (pawnData.VelSpeedXY >= LightDashMinVelSpeed)
            || (velDelta >= LightDashSpikeVelDelta && pawnData.VelSpeedXY >= LightDashSpikeMinVel);
        bool isRetreatingFast = hasClosingMetrics && (closingSpeed < LightMinClosingSpeed);
        bool hasHeavyConflict = inHeavyLunge || heavyLungeEdge || HasActivePendingHeavyLunge(pawnAddr);
        bool isLightDebounced = HasActivePendingLight(pawnAddr)
            || (prev.LastLightEdgeUtc != DateTime.MinValue && (nowUtc - prev.LastLightEdgeUtc).TotalMilliseconds < LightEdgeDebounceMs);
        bool lightCandidate = lightCombatEdge
            && !isDashOrLungeSpeed
            && !isRetreatingFast
            && !hasHeavyConflict
            && !isLightDebounced;
        bool isLightSignal = parryConfig.LightEnabled && lightCandidate;

        bool anyMeleeSignal = isHeavySignal || isLightSignal;
        bool hasFreshAttackEdge = anyMeleeSignal;

        bool hasParry = prev.PrevHasParry;
        bool hasStun = prev.PrevHasStun;
        DateTime lastModFlagUtc = prev.LastModFlagUtc;
        if (hasFreshAttackEdge)
        {
            bool unusedCooldown;
            ScanPawnModifiers(mem, moduleBase, moduleSize, pawnData.ModPropPtr, true, false, true, out hasParry, out unusedCooldown, out hasStun);
            lastModFlagUtc = (hasParry || hasStun) ? nowUtc : DateTime.MinValue;
        }
        else if (combatState == 0)
        {
            hasParry = false;
            hasStun = false;
            lastModFlagUtc = DateTime.MinValue;
        }
        else if ((hasParry || hasStun)
            && lastModFlagUtc != DateTime.MinValue
            && (nowUtc - lastModFlagUtc).TotalMilliseconds >= EnemyModFlagSafetyMs)
        {
            hasParry = false;
            hasStun = false;
            lastModFlagUtc = DateTime.MinValue;
        }

        bool parryLatched = prev.ParryLatched;
        DateTime parryLatchUntil = prev.ParryLatchUntilUtc;
        if (parryLatched && ShouldReleaseEnemyParryLatch(combatState, hasStun, heavyCombatEdge, parryLatchUntil, nowUtc))
        {
            parryLatched = false;
            parryLatchUntil = DateTime.MinValue;
        }

        bool parryEdge = !prev.PrevHasParry && hasParry;

        DateTime lastParryUtc = prev.LastParryUtc;
        DateTime lastMeleeUtc = prev.LastMeleeUtc;
        DateTime lastLightEdgeUtc = prev.LastLightEdgeUtc;
        DateTime meleeSuppressUntil = prev.MeleeSuppressUntilUtc;

        if (parryEdge)
        {
            meleeSuppressUntil = nowUtc.AddMilliseconds(ParryMeleeSuppressMs);
            if (lastParryUtc == DateTime.MinValue || (nowUtc - lastParryUtc).TotalMilliseconds >= EventDebounceMs)
            {
                EnemyParryCount++;
                lastParryUtc = nowUtc;
            }
        }

        bool meleeAllowed = anyMeleeSignal && !parryEdge && !hasParry && !hasStun &&
            (meleeSuppressUntil == DateTime.MinValue || nowUtc >= meleeSuppressUntil);

        EnemyRecordStatus edgeStatus = EnemyRecordStatus.None;
        string lightDiagReason = null;
        if (meleeAllowed)
        {
            if (lastMeleeUtc == DateTime.MinValue || (nowUtc - lastMeleeUtc).TotalMilliseconds >= EventDebounceMs)
            {
                EnemyMeleeCount++;
                lastMeleeUtc = nowUtc;
            }

            if (isHeavySignal)
            {
                if (parryConfig.Enabled && !parryLatched && validLocalPawn != 0 && hasLocalScene)
                {
                    PendingAttackKind heavyKind = heavyCombatEdge
                        ? PendingAttackKind.HeavyCombatState
                        : PendingAttackKind.HeavyLunge;
                    double heavyHalfConeDeg = GetEffectiveViewHalfConeDeg(parryConfig.MaxAngleDeg, false);
                    edgeStatus = TryQueueEnemyHeavyAttack(
                        nowUtc,
                        heavyKind,
                        pawnAddr,
                        ref pawnData,
                        ref enemyScene,
                        ref localScene,
                        hasLocalViewForward,
                        viewSourceTag,
                        hasEnemyViewAngle,
                        enemyViewAngleDeg,
                        hasEnemyBodyAngle,
                        enemyBodyAngleDeg,
                        effectiveDistSq,
                        liveDistSq,
                        parryConfig.MaxDistSq,
                        heavyHalfConeDeg,
                        parryConfig.DelayMs,
                        parryConfig.DelayJitterMs);
                }
            }

            if (isLightSignal)
            {
                if (!parryConfig.Enabled)
                {
                    lightDiagReason = "PARRY_OFF";
                }
                else if (parryLatched)
                {
                    lightDiagReason = "LATCHED";
                }
                else if (validLocalPawn == 0 || !hasLocalScene)
                {
                    lightDiagReason = "NO_LOCAL";
                }
                else
                {
                    float lightMaxDistSq = GetEffectiveLightMaxDistSq(ref parryConfig);
                    double lightHalfConeDeg = GetEffectiveViewHalfConeDeg(parryConfig.MaxAngleDeg, true);
                    double lightDelayMs = GetEffectiveLightDelayMs(ref parryConfig);
                    double lightDelayJitterMs = GetEffectiveLightDelayJitterMs(ref parryConfig);
                    EnemyRecordStatus lightEdgeStatus = TryQueueEnemyLightAttack(
                        nowUtc,
                        pawnAddr,
                        ref pawnData,
                        ref enemyScene,
                        ref localScene,
                        hasLocalViewForward,
                        viewSourceTag,
                        hasEnemyViewAngle,
                        enemyViewAngleDeg,
                        hasEnemyBodyAngle,
                        enemyBodyAngleDeg,
                        effectiveDistSq,
                        liveDistSq,
                        lightMaxDistSq,
                        lightHalfConeDeg,
                        lightDelayMs,
                        lightDelayJitterMs,
                        out lightDiagReason);
                    if (lightEdgeStatus == EnemyRecordStatus.Queued || lightEdgeStatus == EnemyRecordStatus.OutOfCone)
                        lastLightEdgeUtc = nowUtc;
                    if (edgeStatus == EnemyRecordStatus.None)
                        edgeStatus = lightEdgeStatus;
                }
            }
        }

        if (!fromInitialLunge && lightCombatEdge)
        {
            if (string.IsNullOrEmpty(lightDiagReason))
            {
                if (!parryConfig.LightEnabled) lightDiagReason = "DISABLED";
                else if (hasHeavyConflict) lightDiagReason = "HEAVY_ACTIVE";
                else if (isDashOrLungeSpeed) lightDiagReason = "DASH_VEL";
                else if (isRetreatingFast) lightDiagReason = "RETREAT";
                else if (isLightDebounced) lightDiagReason = "DEBOUNCED";
                else if (parryEdge || hasParry || hasStun || (meleeSuppressUntil != DateTime.MinValue && nowUtc < meleeSuppressUntil))
                    lightDiagReason = "MOD_BLOCKED";
                else lightDiagReason = "SKIPPED";
            }

            LogLightEdgeDiag(
                nowUtc,
                pawnAddr,
                prev.PrevCombatState,
                combatState,
                prev.PrevAbilitySlot,
                pawnData.AbilitySlot,
                pawnData.VelSpeedXY,
                velDelta,
                closingSpeed,
                effectiveDistSq,
                hasEnemyViewAngle,
                enemyViewAngleDeg,
                hasEnemyBodyAngle,
                enemyBodyAngleDeg,
                parryConfig.LightEnabled,
                hasHeavyConflict,
                isDashOrLungeSpeed,
                parryLatched,
                hasParry || hasStun,
                lightDiagReason);
        }

        if (!fromInitialLunge && combatState != prev.PrevCombatState)
        {
            LogEnemyStateDiag(
                nowUtc,
                "STATE_CHG",
                pawnAddr,
                prev.PrevCombatState,
                combatState,
                pawnData.AbilitySlot,
                pawnData.VelSpeedXY,
                closingSpeed,
                effectiveDistSq,
                hasEnemyAngle,
                enemyAngleDeg,
                inHeavyLunge,
                anyMeleeSignal,
                meleeAllowed,
                parryLatched,
                hasParry || hasStun);
        }
        else if (!fromInitialLunge && !anyMeleeSignal && prev.PrevVelSpeedXY < 250f && pawnData.VelSpeedXY >= 250f)
        {
            LogEnemyStateDiag(
                nowUtc,
                "VEL_SPIKE",
                pawnAddr,
                prev.PrevCombatState,
                combatState,
                pawnData.AbilitySlot,
                pawnData.VelSpeedXY,
                closingSpeed,
                effectiveDistSq,
                hasEnemyAngle,
                enemyAngleDeg,
                inHeavyLunge,
                anyMeleeSignal,
                meleeAllowed,
                parryLatched,
                hasParry || hasStun);
        }

        PawnState next;
        next.IdentityPtr = pawnData.IdentityPtr;
        next.EntityHandle = entityHandle;
        next.SceneNodePtr = pawnData.SceneNodePtr;
        next.PrevCombatState = combatState;
        next.PrevAbilitySlot = pawnData.AbilitySlot;
        next.PrevHasParry = hasParry;
        next.PrevHasStun = hasStun;
        next.PrevVelSpeedXY = pawnData.VelSpeedXY;
        next.LastDistSq = effectiveDistSq >= 0f ? effectiveDistSq : prev.LastDistSq;
        next.LastMeleeUtc = lastMeleeUtc;
        next.LastLightEdgeUtc = lastLightEdgeUtc;
        next.LastParryUtc = lastParryUtc;
        next.MeleeSuppressUntilUtc = meleeSuppressUntil;
        next.InHeavyLunge = inHeavyLunge;
        next.LastModFlagUtc = lastModFlagUtc;
        next.ParryLatched = parryLatched;
        next.ParryLatchUntilUtc = parryLatchUntil;
        _states[pawnAddr] = next;

        EnemyRecordStatus tickStatus;
        if (!parryConfig.Enabled)
            tickStatus = EnemyRecordStatus.Off;
        else if (HasPendingParry(pawnAddr))
            tickStatus = EnemyRecordStatus.Queued;
        else if (edgeStatus != EnemyRecordStatus.None)
            tickStatus = edgeStatus;
        else if (parryLatched)
            tickStatus = EnemyRecordStatus.Latched;
        else if (hasStun)
            tickStatus = EnemyRecordStatus.Stunned;
        else if (hasParry)
            tickStatus = EnemyRecordStatus.EnemyParrying;
        else
            tickStatus = EnemyRecordStatus.None;

        RecordTickEnemy(pawnAddr, effectiveDistSq, combatState, hasEnemyAngle, enemyAngleDeg, tickStatus);
        return true;
    }

    private bool TryPrepareAttackEntry(
        DateTime nowUtc,
        PendingAttackKind kind,
        ulong enemyPawn,
        ref PawnWindowData pawnData,
        ref SceneNodeWindowData enemyScene,
        ref SceneNodeWindowData localScene,
        bool hasLocalViewForward,
        string viewSourceTag,
        bool hasViewAngle,
        double viewAngleDeg,
        bool hasBodyAngle,
        double bodyAngleDeg,
        float effectiveDistSq,
        float liveDistSq,
        float maxDistSq,
        double halfViewConeDeg,
        double attackerMaxAngleDeg,
        double attackerPointBlankMaxAngleDeg,
        float pointBlankDistSq,
        out EnemyRecordStatus rejectStatus,
        out string rejectReason,
        out bool confirmedInViewCone,
        out int outOfConeStreak)
    {
        rejectStatus = EnemyRecordStatus.None;
        rejectReason = null;
        confirmedInViewCone = false;
        outOfConeStreak = 1;

        if (effectiveDistSq < 0f || effectiveDistSq > maxDistSq || liveDistSq > maxDistSq)
        {
            rejectStatus = EnemyRecordStatus.OutOfRange;
            rejectReason = "OUT_OF_RANGE";
            return false;
        }

        double maxAttackerDeg = (liveDistSq <= pointBlankDistSq)
            ? attackerPointBlankMaxAngleDeg
            : attackerMaxAngleDeg;
        if (hasBodyAngle && bodyAngleDeg > maxAttackerDeg)
        {
            rejectStatus = EnemyRecordStatus.OutOfCone;
            rejectReason = "BODY_AWAY";
            LogAttackAngleDiagnostics(
                nowUtc,
                "EDGE_BODY_AWAY",
                kind,
                enemyPawn,
                ref pawnData,
                ref enemyScene,
                ref localScene,
                bodyAngleDeg,
                liveDistSq,
                string.Format(CultureInfo.InvariantCulture, "viewAng={0:0.0}/{1:0.0} src={2}", viewAngleDeg, halfViewConeDeg, viewSourceTag));
            return false;
        }

        if (hasViewAngle)
        {
            _hasAttackAngle = true;
            _lastAttackAngleDeg = viewAngleDeg;
            _lastAttackAngleUtc = nowUtc;
        }

        confirmedInViewCone = (halfViewConeDeg >= 179.9)
            || (halfViewConeDeg > 0.0 && hasLocalViewForward && hasViewAngle && viewAngleDeg <= halfViewConeDeg);
        outOfConeStreak = confirmedInViewCone ? 0 : 1;

        LogAttackAngleDiagnostics(
            nowUtc,
            confirmedInViewCone ? "EDGE_ACCEPT" : "EDGE_OUT_OF_CONE",
            kind,
            enemyPawn,
            ref pawnData,
            ref enemyScene,
            ref localScene,
            bodyAngleDeg,
            liveDistSq,
            string.Format(CultureInfo.InvariantCulture, "viewAng={0:0.0}/{1:0.0} src={2}", viewAngleDeg, halfViewConeDeg, viewSourceTag));

        return true;
    }

    private EnemyRecordStatus TryQueueEnemyHeavyAttack(
        DateTime nowUtc,
        PendingAttackKind kind,
        ulong enemyPawn,
        ref PawnWindowData pawnData,
        ref SceneNodeWindowData enemyScene,
        ref SceneNodeWindowData localScene,
        bool hasLocalViewForward,
        string viewSourceTag,
        bool hasViewAngle,
        double viewAngleDeg,
        bool hasBodyAngle,
        double bodyAngleDeg,
        float effectiveDistSq,
        float liveDistSq,
        float maxDistSq,
        double halfViewConeDeg,
        double delayMs,
        double delayJitterMs)
    {
        EnemyRecordStatus rejectStatus;
        string unusedReason;
        bool confirmedInViewCone;
        int outOfConeStreak;
        if (!TryPrepareAttackEntry(
                nowUtc,
                kind,
                enemyPawn,
                ref pawnData,
                ref enemyScene,
                ref localScene,
                hasLocalViewForward,
                viewSourceTag,
                hasViewAngle,
                viewAngleDeg,
                hasBodyAngle,
                bodyAngleDeg,
                effectiveDistSq,
                liveDistSq,
                maxDistSq,
                halfViewConeDeg,
                HeavyAttackerMaxAngleDeg,
                HeavyPointBlankAttackerMaxAngleDeg,
                HeavyPointBlankAngleDistSq,
                out rejectStatus,
                out unusedReason,
                out confirmedInViewCone,
                out outOfConeStreak))
        {
            return rejectStatus;
        }

        EnqueueHeavyParry(
            enemyPawn,
            nowUtc,
            delayMs,
            delayJitterMs,
            kind,
            confirmedInViewCone,
            outOfConeStreak,
            viewAngleDeg);

        if (!confirmedInViewCone)
        {
            _outOfConeUntilUtc = nowUtc.AddMilliseconds(OutOfConeStatusHoldMs);
            return EnemyRecordStatus.OutOfCone;
        }
        return EnemyRecordStatus.Queued;
    }

    private EnemyRecordStatus TryQueueEnemyLightAttack(
        DateTime nowUtc,
        ulong enemyPawn,
        ref PawnWindowData pawnData,
        ref SceneNodeWindowData enemyScene,
        ref SceneNodeWindowData localScene,
        bool hasLocalViewForward,
        string viewSourceTag,
        bool hasViewAngle,
        double viewAngleDeg,
        bool hasBodyAngle,
        double bodyAngleDeg,
        float effectiveDistSq,
        float liveDistSq,
        float lightMaxDistSq,
        double lightHalfConeDeg,
        double lightDelayMs,
        double lightDelayJitterMs,
        out string diagReason)
    {
        EnemyRecordStatus rejectStatus;
        bool confirmedInViewCone;
        int outOfConeStreak;
        if (!TryPrepareAttackEntry(
                nowUtc,
                PendingAttackKind.Light,
                enemyPawn,
                ref pawnData,
                ref enemyScene,
                ref localScene,
                hasLocalViewForward,
                viewSourceTag,
                hasViewAngle,
                viewAngleDeg,
                hasBodyAngle,
                bodyAngleDeg,
                effectiveDistSq,
                liveDistSq,
                lightMaxDistSq,
                lightHalfConeDeg,
                LightAttackerMaxAngleDeg,
                LightPointBlankAttackerMaxAngleDeg,
                LightPointBlankAngleDistSq,
                out rejectStatus,
                out diagReason,
                out confirmedInViewCone,
                out outOfConeStreak))
        {
            return rejectStatus;
        }

        EnqueueLightParry(
            enemyPawn,
            nowUtc,
            lightDelayMs,
            lightDelayJitterMs,
            confirmedInViewCone,
            outOfConeStreak,
            viewAngleDeg);

        if (!confirmedInViewCone)
        {
            _outOfConeUntilUtc = nowUtc.AddMilliseconds(OutOfConeStatusHoldMs);
            diagReason = "VIEW_OUT_OF_CONE";
            return EnemyRecordStatus.OutOfCone;
        }

        diagReason = "QUEUED";
        return EnemyRecordStatus.Queued;
    }

    private bool HasPendingParry(ulong enemyPawn)
    {
        for (int i = 0; i < _pendingHeavies.Count; i++)
        {
            if (_pendingHeavies[i].EnemyPawn == enemyPawn)
                return true;
        }
        return HasActivePendingLight(enemyPawn);
    }

    private void RecordTickEnemy(
        ulong pawnAddr,
        float effectiveDistSq,
        int combatState,
        bool hasAngle,
        double angleDeg,
        EnemyRecordStatus status)
    {
        if (_tickEnemyCount >= MaxEnemyPawnsPerTick)
            return;

        EnemyTickSnapshot snap;
        snap.PawnAddr = pawnAddr;
        snap.Index = _tickEnemyCount + 1;
        if (effectiveDistSq >= 0f && !float.IsNaN(effectiveDistSq) && !float.IsInfinity(effectiveDistSq))
        {
            snap.HasDist = true;
            snap.Dist = (float)Math.Sqrt(effectiveDistSq);
        }
        else
        {
            snap.HasDist = false;
            snap.Dist = 0f;
        }
        snap.CombatState = combatState;
        snap.HasAngle = hasAngle;
        snap.AngleDeg = hasAngle ? angleDeg : 0.0;
        snap.Status = status;
        _tickEnemies[_tickEnemyCount++] = snap;
    }

    private void UpdateTickEnemyFromQueue(
        ulong pawnAddr,
        EnemyRecordStatus status,
        bool hasLiveMetrics,
        float liveDistSq,
        double angleDeg)
    {
        for (int i = 0; i < _tickEnemyCount; i++)
        {
            if (_tickEnemies[i].PawnAddr == pawnAddr)
            {
                EnemyTickSnapshot snap = _tickEnemies[i];
                snap.Status = status;
                if (hasLiveMetrics)
                {
                    if (liveDistSq >= 0f && !float.IsNaN(liveDistSq) && !float.IsInfinity(liveDistSq))
                    {
                        snap.HasDist = true;
                        snap.Dist = (float)Math.Sqrt(liveDistSq);
                    }
                    snap.HasAngle = true;
                    snap.AngleDeg = angleDeg;
                }
                _tickEnemies[i] = snap;
                return;
            }
        }
    }

    private static float GetEffectiveLightMaxDistSq(ref AutoParryConfig parryConfig)
    {
        double lightDist = (float.IsNaN(parryConfig.LightMaxDistSq) || float.IsInfinity(parryConfig.LightMaxDistSq) || parryConfig.LightMaxDistSq <= 0f)
            ? DefaultLightMaxDist
            : Math.Sqrt(parryConfig.LightMaxDistSq);
        if (lightDist > LightMaxDistCap)
            lightDist = LightMaxDistCap;

        if (!float.IsNaN(parryConfig.MaxDistSq) && !float.IsInfinity(parryConfig.MaxDistSq) && parryConfig.MaxDistSq > 0f)
        {
            double heavyTighterDist = Math.Sqrt(parryConfig.MaxDistSq) * 0.85;
            if (lightDist > heavyTighterDist)
                lightDist = heavyTighterDist;
        }
        return (float)(lightDist * lightDist);
    }

    private static double GetEffectiveLightDelayMs(ref AutoParryConfig parryConfig)
    {
        if (double.IsNaN(parryConfig.LightDelayMs) || double.IsInfinity(parryConfig.LightDelayMs) || parryConfig.LightDelayMs < 0.0)
            return DefaultLightDelayMs;
        return parryConfig.LightDelayMs;
    }

    private static double GetEffectiveLightDelayJitterMs(ref AutoParryConfig parryConfig)
    {
        if (double.IsNaN(parryConfig.LightDelayJitterMs) || double.IsInfinity(parryConfig.LightDelayJitterMs) || parryConfig.LightDelayJitterMs < 0.0)
            return DefaultLightDelayJitterMs;
        return parryConfig.LightDelayJitterMs;
    }

    private static double ClampViewConeDeg(double coneDeg, double defaultDeg)
    {
        if (double.IsNaN(coneDeg) || double.IsInfinity(coneDeg)) return defaultDeg;
        if (coneDeg < 0.0) return 0.0;
        if (coneDeg > 360.0) return 360.0;
        return coneDeg;
    }

    private static double GetEffectiveViewHalfConeDeg(double coneDeg, bool isLight)
    {
        double clamped = ClampViewConeDeg(coneDeg, DefaultHeavyMaxAngleDeg);
        if (clamped <= 0.5)
            return 0.0;
        if (clamped >= 359.5)
            return 180.0;
        double half = clamped * 0.5;
        return isLight ? (half * LightViewAngleTightnessFactor) : half;
    }

    private static ConeGateEval EvaluateViewConeGate(
        double halfConeDeg,
        bool hasViewAngle,
        double viewAngleDeg,
        bool sameTick,
        ref bool confirmedInCone,
        ref int outOfConeStreak)
    {
        if (halfConeDeg >= 179.9)
        {
            confirmedInCone = true;
            outOfConeStreak = 0;
            return ConeGateEval.Inside;
        }

        bool insideNow = (halfConeDeg > 0.0) && hasViewAngle && (viewAngleDeg <= halfConeDeg);
        if (insideNow)
        {
            confirmedInCone = true;
            outOfConeStreak = 0;
            return ConeGateEval.Inside;
        }

        if (!sameTick && outOfConeStreak < 100)
            outOfConeStreak++;

        if (confirmedInCone && outOfConeStreak < 2)
            return ConeGateEval.PendingOutTick1;

        confirmedInCone = false;
        return ConeGateEval.OutsideConfirmed;
    }

    private float[] ResolveLiveOrCachedViewMatrix(ProcessMemory mem, ulong viewMatrixAddr, float[] cachedVm, out bool isLive)
    {
        isLive = false;
        if (mem != null && viewMatrixAddr != 0 &&
            mem.ReadMatrixFast(viewMatrixAddr, _liveVmBuf, _liveVm) &&
            Offsets.IsValidViewMatrixArray(_liveVm))
        {
            isLive = true;
            return _liveVm;
        }
        if (cachedVm != null && Offsets.IsValidViewMatrixArray(cachedVm))
            return cachedVm;
        return null;
    }

    private bool TryGetLocalViewBasis(
        ProcessMemory mem,
        ulong viewMatrixAddr,
        float[] cachedVm,
        out double fx,
        out double fy,
        out double rx,
        out double ry)
    {
        fx = 0.0;
        fy = 0.0;
        rx = 0.0;
        ry = 0.0;

        bool unusedLive;
        float[] m = ResolveLiveOrCachedViewMatrix(mem, viewMatrixAddr, cachedVm, out unusedLive);
        if (m == null)
            return false;

        if (!ComputeHorizontalDirection(m[12], m[13], out fx, out fy))
            return false;

        double rawRx, rawRy;
        if (!ComputeHorizontalDirection(m[0], m[1], out rawRx, out rawRy))
            return false;

        double candRx = -fy;
        double candRy = fx;
        if (candRx * rawRx + candRy * rawRy < 0.0)
        {
            candRx = fy;
            candRy = -fx;
        }
        rx = candRx;
        ry = candRy;
        return true;
    }

    /// <summary>
    /// Returns local camera horizontal basis and nearest parrying enemy in front during local Heavy Melee.
    /// </summary>
    public FakeMeleeCameraTarget EvaluateFakeMeleeCameraTarget(
        ProcessMemory mem,
        ulong moduleBase,
        uint moduleSize,
        ulong localPawn,
        IList<ulong> enemyPawns,
        IList<float> enemyDistSq,
        float[] viewMatrix,
        ulong viewMatrixAddr,
        double targetTiltDeg)
    {
        FakeMeleeCameraTarget result = new FakeMeleeCameraTarget();
        result.OwnHeavyMeleeActive = OwnHeavyMeleeActive;
        result.HasViewBasis = TryGetLocalViewBasis(
            mem,
            viewMatrixAddr,
            viewMatrix,
            out result.ViewFx,
            out result.ViewFy,
            out result.ViewRx,
            out result.ViewRy);

        if (!result.OwnHeavyMeleeActive || !result.HasViewBasis ||
            mem == null || !mem.IsOpen || !ProcessMemory.IsValidUserAddress(localPawn) ||
            enemyPawns == null || enemyPawns.Count == 0)
        {
            return result;
        }

        double maxTriggerDeg = Math.Min(85.0, Math.Max(0.0, targetTiltDeg));
        if (maxTriggerDeg <= 0.5)
            return result;

        PawnWindowData localData;
        SceneNodeWindowData localScene;
        if (!TryReadPawnWindow(mem, localPawn, out localData) ||
            !TryReadSceneNodeWindow(mem, localData.SceneNodePtr, out localScene))
        {
            return result;
        }

        double localFwdSpeed = (double)localData.Vx * result.ViewFx + (double)localData.Vy * result.ViewFy;
        double momentumBonus = (localFwdSpeed > 260.0)
            ? Math.Min((double)FakeMeleeMaxMomentumBonus, (localFwdSpeed - 260.0) * 0.16)
            : 0.0;
        double maxReachDist = (double)FakeMeleeBaseReachDist + momentumBonus;
        double maxReachDistSq = maxReachDist * maxReachDist;

        float bestDistSq = float.MaxValue;
        int scanned = 0;
        for (int i = 0; i < enemyPawns.Count && scanned < MaxFakeCamScanEnemies; i++)
        {
            ulong p = enemyPawns[i];
            if (p == localPawn || !ProcessMemory.IsValidUserAddress(p))
                continue;

            if (enemyDistSq != null && i < enemyDistSq.Count && enemyDistSq[i] > FakeMeleeMaxScanDistSq * 1.15f)
                continue;

            scanned++;
            PawnWindowData enemyData;
            SceneNodeWindowData enemyScene;
            if (!TryReadPawnWindow(mem, p, out enemyData) ||
                !TryReadSceneNodeWindow(mem, enemyData.SceneNodePtr, out enemyScene))
            {
                continue;
            }

            double dx = (double)enemyScene.Ox - (double)localScene.Ox;
            double dy = (double)enemyScene.Oy - (double)localScene.Oy;
            double dz = (double)enemyScene.Oz - (double)localScene.Oz;
            if (Math.Abs(dz) > FakeMeleeMaxVerticalDelta)
                continue;

            double horizDistSq = dx * dx + dy * dy;
            float liveDistSq = (float)(horizDistSq + dz * dz);
            if (!IsFiniteFloat(liveDistSq) || horizDistSq > maxReachDistSq)
                continue;

            double forwardDist = dx * result.ViewFx + dy * result.ViewFy;
            double lateralDist = Math.Abs(dx * result.ViewRx + dy * result.ViewRy);
            if (forwardDist < FakeMeleeMinForwardDist || forwardDist > maxReachDist)
                continue;

            double maxLateral = (forwardDist <= FakeMeleePointBlankForward)
                ? FakeMeleePointBlankLateral
                : FakeMeleeLungeLateral;
            if (lateralDist > maxLateral)
                continue;

            double tx, ty;
            double signedAng;
            if (horizDistSq <= 1.0)
            {
                signedAng = 0.0;
            }
            else if (!ComputeHorizontalDirection(dx, dy, out tx, out ty))
            {
                continue;
            }
            else
            {
                double fDot = result.ViewFx * tx + result.ViewFy * ty;
                double rDot = result.ViewRx * tx + result.ViewRy * ty;
                signedAng = Math.Atan2(rDot, fDot) * (180.0 / Math.PI);
                if (double.IsNaN(signedAng) || double.IsInfinity(signedAng))
                    continue;
            }

            if (Math.Abs(signedAng) >= maxTriggerDeg)
                continue;

            bool hasParry, unusedCd, unusedStun;
            ScanPawnModifiers(mem, moduleBase, moduleSize, enemyData.ModPropPtr, true, false, false, out hasParry, out unusedCd, out unusedStun);
            if (!hasParry)
                continue;

            if (liveDistSq < bestDistSq)
            {
                bestDistSq = liveDistSq;
                result.HasParryingEnemy = true;
                result.EnemyPawn = p;
                result.EnemyDist = (float)Math.Sqrt(liveDistSq);
                result.SignedAngleToEnemyDeg = signedAng;
            }
        }

        return result;
    }

    private bool TryGetLocalViewForward(
        ProcessMemory mem,
        ulong viewMatrixAddr,
        float[] cachedVm,
        ref SceneNodeWindowData localScene,
        bool hasLocalScene,
        out double fx,
        out double fy,
        out string sourceTag)
    {
        fx = 0.0;
        fy = 0.0;
        sourceTag = "none";

        bool isLive;
        float[] m = ResolveLiveOrCachedViewMatrix(mem, viewMatrixAddr, cachedVm, out isLive);
        if (m != null && ComputeHorizontalDirection(m[12], m[13], out fx, out fy))
        {
            sourceTag = isLive ? "vm_live" : "vm_tick";
            return true;
        }

        if (hasLocalScene && localScene.HasFacing &&
            ComputeHorizontalDirection(localScene.Fx, localScene.Fy, out fx, out fy))
        {
            sourceTag = "local_scene";
            return true;
        }

        return false;
    }

    private static bool ComputePlayerViewAngleToEnemyDeg(
        double localViewFx,
        double localViewFy,
        ref SceneNodeWindowData localScene,
        ref SceneNodeWindowData enemyScene,
        out double angleDeg,
        out float currDistSq)
    {
        double dx = (double)enemyScene.Ox - (double)localScene.Ox;
        double dy = (double)enemyScene.Oy - (double)localScene.Oy;
        double dz = (double)enemyScene.Oz - (double)localScene.Oz;
        currDistSq = (float)(dx * dx + dy * dy + dz * dz);
        if (dx * dx + dy * dy <= 1.0)
        {
            angleDeg = 0.0;
            return true;
        }

        return ComputeAngleFromForward2D(
            localViewFx,
            localViewFy,
            localScene.Ox,
            localScene.Oy,
            localScene.Oz,
            enemyScene.Ox,
            enemyScene.Oy,
            enemyScene.Oz,
            out angleDeg,
            out currDistSq);
    }

    private static bool IsFiniteFloat(float v)
    {
        return !float.IsNaN(v) && !float.IsInfinity(v);
    }

    private static bool ComputeHorizontalDirection(double fx, double fy, out double nx, out double ny)
    {
        nx = 0.0;
        ny = 0.0;
        double lenSq = fx * fx + fy * fy;
        if (lenSq <= 1e-12 || double.IsNaN(lenSq) || double.IsInfinity(lenSq))
            return false;
        double invLen = 1.0 / Math.Sqrt(lenSq);
        nx = fx * invLen;
        ny = fy * invLen;
        return true;
    }

    private static bool ComputeAngleFromForward2D(
        double fx,
        double fy,
        float ex,
        float ey,
        float ez,
        float lx,
        float ly,
        float lz,
        out double angleDeg,
        out float currDistSq)
    {
        angleDeg = 180.0;

        double dx = (double)lx - (double)ex;
        double dy = (double)ly - (double)ey;
        double dz = (double)lz - (double)ez;
        currDistSq = (float)(dx * dx + dy * dy + dz * dz);

        double nfx, nfy;
        if (!ComputeHorizontalDirection(fx, fy, out nfx, out nfy))
            return false;

        double ntx, nty;
        if (!ComputeHorizontalDirection(dx, dy, out ntx, out nty))
            return false;

        double dot = nfx * ntx + nfy * nty;
        if (dot > 1.0) dot = 1.0;
        else if (dot < -1.0) dot = -1.0;

        angleDeg = Math.Acos(dot) * (180.0 / Math.PI);
        return !double.IsNaN(angleDeg) && !double.IsInfinity(angleDeg);
    }

    private static bool ComputeIncomingAttackAngleDeg(
        ref SceneNodeWindowData enemyScene,
        ref SceneNodeWindowData localScene,
        out double angleDeg,
        out float currDistSq)
    {
        angleDeg = 180.0;
        currDistSq = float.MaxValue;

        if (!enemyScene.HasFacing)
            return false;

        return ComputeAngleFromForward2D(
            enemyScene.Fx,
            enemyScene.Fy,
            enemyScene.Ox,
            enemyScene.Oy,
            enemyScene.Oz,
            localScene.Ox,
            localScene.Oy,
            localScene.Oz,
            out angleDeg,
            out currDistSq);
    }

    private static bool ComputeClosingMetrics(
        float vx,
        float vy,
        ref SceneNodeWindowData enemyScene,
        ref SceneNodeWindowData localScene,
        out float closingSpeed,
        out double velAngleDeg)
    {
        closingSpeed = 0f;
        velAngleDeg = 180.0;

        double dx = (double)localScene.Ox - (double)enemyScene.Ox;
        double dy = (double)localScene.Oy - (double)enemyScene.Oy;
        double ntx, nty;
        if (!ComputeHorizontalDirection(dx, dy, out ntx, out nty))
            return false;

        double speedSq = (double)vx * vx + (double)vy * vy;
        if (speedSq < 1.0 || double.IsNaN(speedSq) || double.IsInfinity(speedSq))
            return false;

        double nvx, nvy;
        if (!ComputeHorizontalDirection(vx, vy, out nvx, out nvy))
            return false;

        closingSpeed = (float)((double)vx * ntx + (double)vy * nty);
        double dot = nvx * ntx + nvy * nty;
        if (dot > 1.0) dot = 1.0;
        else if (dot < -1.0) dot = -1.0;

        velAngleDeg = Math.Acos(dot) * (180.0 / Math.PI);
        return !double.IsNaN(velAngleDeg) && !double.IsInfinity(velAngleDeg);
    }

    private void LogAttackAngleDiagnostics(
        DateTime nowUtc,
        string stage,
        PendingAttackKind kind,
        ulong enemyPawn,
        ref PawnWindowData enemyPawnData,
        ref SceneNodeWindowData enemyScene,
        ref SceneNodeWindowData localScene,
        double bodyAngleDeg,
        float liveDistSq,
        string timingInfo)
    {
        if (!EnableDiagLog)
            return;
        if (_diagEventCount >= MaxAngleDiagEvents)
            return;
        if (_lastPawnWinAddr != enemyPawn || _pawnWindowBuf == null || _lastPawnWinLen <= 0)
            return;

        try
        {
            double ntwAng = double.NaN;
            float ntwDistSq;
            if (enemyScene.HasNtwFacing)
            {
                ComputeAngleFromForward2D(
                    enemyScene.NtwFx,
                    enemyScene.NtwFy,
                    enemyScene.Ox,
                    enemyScene.Oy,
                    enemyScene.Oz,
                    localScene.Ox,
                    localScene.Oy,
                    localScene.Oz,
                    out ntwAng,
                    out ntwDistSq);
            }

            double absAng = double.NaN;
            float absDistSq;
            if (enemyScene.HasAbsRotFacing)
            {
                ComputeAngleFromForward2D(
                    enemyScene.AbsRotFx,
                    enemyScene.AbsRotFy,
                    enemyScene.Ox,
                    enemyScene.Oy,
                    enemyScene.Oz,
                    localScene.Ox,
                    localScene.Oy,
                    localScene.Oz,
                    out absAng,
                    out absDistSq);
            }

            double refVelAng = double.NaN;
            float velDistSq;
            if (enemyPawnData.VelSpeedXY >= 50f)
            {
                ComputeAngleFromForward2D(
                    enemyPawnData.Vx,
                    enemyPawnData.Vy,
                    enemyScene.Ox,
                    enemyScene.Oy,
                    enemyScene.Oz,
                    localScene.Ox,
                    localScene.Oy,
                    localScene.Oz,
                    out refVelAng,
                    out velDistSq);
            }

            StringBuilder sb = new StringBuilder(512);
            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "[{0:HH:mm:ss.fff}] {1} {2} pawn=0x{3:X} dist={4:0.0} cs={5} slot={6} vel={7:0.0}{8} | bodyAng={9:0.0} ntwAng={10}(yaw={11:0.0}) absAng={12}(p={13:0.0},y={14:0.0},r={15:0.0}) refVelAng={16}",
                nowUtc,
                stage,
                kind,
                enemyPawn,
                Math.Sqrt(liveDistSq >= 0f ? liveDistSq : 0f),
                enemyPawnData.CombatState,
                enemyPawnData.AbilitySlot,
                enemyPawnData.VelSpeedXY,
                string.IsNullOrEmpty(timingInfo) ? string.Empty : (" " + timingInfo),
                bodyAngleDeg,
                double.IsNaN(ntwAng) ? "-" : ntwAng.ToString("0.0", CultureInfo.InvariantCulture),
                enemyScene.HasNtwFacing ? enemyScene.NtwYawDeg : 0f,
                double.IsNaN(absAng) ? "-" : absAng.ToString("0.0", CultureInfo.InvariantCulture),
                enemyScene.HasAbsRotFacing ? enemyScene.AbsPitchDeg : 0f,
                enemyScene.HasAbsRotFacing ? enemyScene.AbsYawDeg : 0f,
                enemyScene.HasAbsRotFacing ? enemyScene.AbsRollDeg : 0f,
                double.IsNaN(refVelAng) ? "-" : refVelAng.ToString("0.0", CultureInfo.InvariantCulture));
            sb.AppendLine();

            if (Offsets.ViewOffset >= 0)
            {
                sb.Append("  VO_CAND:");
                int voCount = 0;
                for (int delta = ViewOffsetScanMinDelta; delta <= ViewOffsetScanMaxDelta; delta += 4)
                {
                    int absOff = Offsets.ViewOffset + delta;
                    int rel = absOff - _lastPawnWinStart;
                    if (rel < 0 || rel + 12 > _lastPawnWinLen)
                        continue;

                    float p = BitConverter.ToSingle(_pawnWindowBuf, rel);
                    float y = BitConverter.ToSingle(_pawnWindowBuf, rel + 4);
                    float r = BitConverter.ToSingle(_pawnWindowBuf, rel + 8);
                    if (!IsFiniteFloat(p) || !IsFiniteFloat(y) || !IsFiniteFloat(r))
                        continue;
                    if (Math.Abs(p) > 89.5f || Math.Abs(y) > 360f || Math.Abs(r) > 15f)
                        continue;
                    if (Math.Abs(p) < 0.01f && Math.Abs(y) < 0.01f)
                        continue;

                    double yRad = (double)y * (Math.PI / 180.0);
                    double voAng;
                    float voDistSq;
                    if (ComputeAngleFromForward2D(
                            Math.Cos(yRad),
                            Math.Sin(yRad),
                            enemyScene.Ox,
                            enemyScene.Oy,
                            enemyScene.Oz,
                            localScene.Ox,
                            localScene.Oy,
                            localScene.Oz,
                            out voAng,
                            out voDistSq))
                    {
                        sb.AppendFormat(
                            CultureInfo.InvariantCulture,
                            " VO{0}0x{1:X}(0x{2:X})[p={3:0.0},y={4:0.0},r={5:0.0}]={6:0.0}deg;",
                            delta >= 0 ? "+" : "-",
                            Math.Abs(delta),
                            absOff,
                            p,
                            y,
                            r,
                            voAng);
                        voCount++;
                    }
                }
                if (voCount == 0)
                    sb.Append(" none");
                sb.AppendLine();
            }

            if (_lastPawnWinHasFull)
            {
                int eyeStart = Math.Max(_lastPawnWinStart, 0x10D0);
                int eyeEnd = Math.Min(_lastPawnWinStart + _lastPawnWinLen - 12, 0x1150);
                if (eyeStart <= eyeEnd)
                {
                    sb.Append("  EYE_AREA:");
                    int eyeCount = 0;
                    for (int absOff = eyeStart; absOff <= eyeEnd; absOff += 4)
                    {
                        int rel = absOff - _lastPawnWinStart;
                        float p = BitConverter.ToSingle(_pawnWindowBuf, rel);
                        float y = BitConverter.ToSingle(_pawnWindowBuf, rel + 4);
                        float r = BitConverter.ToSingle(_pawnWindowBuf, rel + 8);
                        if (!IsFiniteFloat(p) || !IsFiniteFloat(y) || !IsFiniteFloat(r))
                            continue;
                        if (Math.Abs(p) > 89.5f || Math.Abs(y) > 360f || Math.Abs(r) > 5f)
                            continue;
                        if (Math.Abs(y) < 0.01f)
                            continue;

                        double yRad = (double)y * (Math.PI / 180.0);
                        double eyeAng;
                        float eyeDistSq;
                        if (ComputeAngleFromForward2D(
                                Math.Cos(yRad),
                                Math.Sin(yRad),
                                enemyScene.Ox,
                                enemyScene.Oy,
                                enemyScene.Oz,
                                localScene.Ox,
                                localScene.Oy,
                                localScene.Oz,
                                out eyeAng,
                                out eyeDistSq))
                        {
                            sb.AppendFormat(
                                CultureInfo.InvariantCulture,
                                " +0x{0:X}[p={1:0.0},y={2:0.0},r={3:0.0}]={4:0.0}deg;",
                                absOff,
                                p,
                                y,
                                r,
                                eyeAng);
                            eyeCount++;
                        }
                    }
                    if (eyeCount == 0)
                        sb.Append(" none");
                    sb.AppendLine();
                }
            }

            if (!_diagFileInitialized)
            {
                File.WriteAllText(_angleDiagPath, sb.ToString(), Encoding.UTF8);
                _diagFileInitialized = true;
            }
            else
            {
                File.AppendAllText(_angleDiagPath, sb.ToString(), Encoding.UTF8);
            }
            _diagEventCount++;
        }
        catch
        {
        }
    }

    private void LogLightEdgeDiag(
        DateTime nowUtc,
        ulong enemyPawn,
        int prevCombatState,
        int combatState,
        int prevAbilitySlot,
        int abilitySlot,
        float velSpeedXY,
        float velDelta,
        float closingSpeed,
        float effectiveDistSq,
        bool hasViewAngle,
        double viewAngleDeg,
        bool hasBodyAngle,
        double bodyAngleDeg,
        bool lightEnabled,
        bool heavyConflict,
        bool dashVel,
        bool latched,
        bool blockedByMod,
        string reason)
    {
        if (!EnableDiagLog)
            return;
        if (_lightDiagCount >= MaxLightDiagEvents)
            return;

        try
        {
            string distStr = (effectiveDistSq >= 0f && IsFiniteFloat(effectiveDistSq))
                ? Math.Sqrt(effectiveDistSq).ToString("0.0", CultureInfo.InvariantCulture)
                : "-";
            string viewAngStr = hasViewAngle
                ? viewAngleDeg.ToString("0.0", CultureInfo.InvariantCulture)
                : "-";
            string bodyAngStr = hasBodyAngle
                ? bodyAngleDeg.ToString("0.0", CultureInfo.InvariantCulture)
                : "-";

            string line = string.Format(
                CultureInfo.InvariantCulture,
                "[{0:HH:mm:ss.fff}] LIGHT_EDGE pawn=0x{1:X} cs={2}->{3} slot={4}->{5} vel={6:0.0} dvel={7:0.0} close={8:0.0} dist={9} viewAng={10} bodyAng={11} lightEn={12} heavy={13} dash={14} latch={15} mod={16} res={17}",
                nowUtc,
                enemyPawn,
                prevCombatState,
                combatState,
                prevAbilitySlot,
                abilitySlot,
                velSpeedXY,
                velDelta,
                closingSpeed,
                distStr,
                viewAngStr,
                bodyAngStr,
                lightEnabled ? 1 : 0,
                heavyConflict ? 1 : 0,
                dashVel ? 1 : 0,
                latched ? 1 : 0,
                blockedByMod ? 1 : 0,
                string.IsNullOrEmpty(reason) ? "-" : reason) + Environment.NewLine;

            if (!_diagFileInitialized)
            {
                File.WriteAllText(_angleDiagPath, line, Encoding.UTF8);
                _diagFileInitialized = true;
            }
            else
            {
                File.AppendAllText(_angleDiagPath, line, Encoding.UTF8);
            }
            _lightDiagCount++;
        }
        catch
        {
        }
    }

    private void EnsureHoldMeleeSchemaResolvedAsync(ProcessMemory mem, ulong moduleBase, uint moduleSize)
    {
        if (mem == null || !mem.IsOpen || moduleBase == 0 || moduleSize == 0)
            return;

        if (_schemaResolvedModuleBase == moduleBase && Thread.VolatileRead(ref _schemaResolveStarted) != 0)
            return;

        if (_schemaResolvedModuleBase != moduleBase)
        {
            _schemaResolvedModuleBase = moduleBase;
            _holdMeleeStateOff = -1;
            _holdMeleeTypeOff = -1;
            _holdMeleeChargeFxOff = -1;
            Interlocked.Exchange(ref _schemaResolveStarted, 0);
        }

        if (Interlocked.CompareExchange(ref _schemaResolveStarted, 1, 0) != 0)
            return;

        Thread t = new Thread(delegate()
        {
            try
            {
                ResolveHoldMeleeSchemaWorker(mem, moduleBase, moduleSize);
            }
            catch
            {
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    private static bool IsAsciiIdentByte(byte b)
    {
        return (b >= (byte)'a' && b <= (byte)'z')
            || (b >= (byte)'A' && b <= (byte)'Z')
            || (b >= (byte)'0' && b <= (byte)'9')
            || b == (byte)'_';
    }

    private static void ScanChunkForExactStrings(
        byte[] buf,
        int validLen,
        ulong regionStart,
        int baseOffset,
        byte[][] needles,
        List<ulong>[] hitLists)
    {
        for (int k = 0; k < needles.Length; k++)
        {
            byte[] needle = needles[k];
            int nLen = needle.Length;
            int limit = validLen - nLen - 1;
            if (limit < 0) continue;

            byte first = needle[0];
            for (int i = 0; i <= limit; i++)
            {
                if (buf[i] != first) continue;
                if (i > 0 && IsAsciiIdentByte(buf[i - 1])) continue;
                if (buf[i + nLen] != 0) continue;

                bool eq = true;
                for (int j = 1; j < nLen; j++)
                {
                    if (buf[i + j] != needle[j]) { eq = false; break; }
                }
                if (!eq) continue;

                ulong va = regionStart + (ulong)(baseOffset + i);
                if (!hitLists[k].Contains(va))
                    hitLists[k].Add(va);
            }
        }
    }

    private static int PickClusteredOffset(List<int> candidates, int anchorA, int anchorB, int minOff, int maxOff, bool wordAligned)
    {
        int bestOff = -1;
        int bestScore = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            int off = candidates[i];
            if (off < minOff || off > maxOff) continue;
            if (wordAligned && (off & 3) != 0) continue;

            int score = 0;
            if (anchorA > 0 && Math.Abs(off - anchorA) <= 0x100) score += 2;
            if (anchorB > 0 && Math.Abs(off - anchorB) <= 0x100) score += 2;
            if (score > bestScore)
            {
                bestScore = score;
                bestOff = off;
            }
        }
        return bestOff;
    }

    private void ResolveHoldMeleeSchemaWorker(ProcessMemory mem, ulong moduleBase, uint moduleSize)
    {
        List<ProcessMemory.CodeRegion> regions = mem.GetReadableDataRegions(moduleBase, moduleSize);
        if (regions == null || regions.Count == 0)
            return;

        byte[][] needles = new byte[][]
        {
            Encoding.ASCII.GetBytes("m_iHealth"),
            Encoding.ASCII.GetBytes("m_iTeamNum"),
            Encoding.ASCII.GetBytes("m_eCurrentAttackState"),
            Encoding.ASCII.GetBytes("m_eCurrentAttackType"),
            Encoding.ASCII.GetBytes("m_bCreatedChargeEffects")
        };
        List<ulong>[] hitLists = new List<ulong>[]
        {
            new List<ulong>(8),
            new List<ulong>(8),
            new List<ulong>(4),
            new List<ulong>(4),
            new List<ulong>(4)
        };

        const int ChunkSize = 0x100000;
        const int StrOverlap = 64;
        const int PtrOverlap = 32;
        byte[] buf = new byte[ChunkSize];

        for (int r = 0; r < regions.Count; r++)
        {
            ProcessMemory.CodeRegion reg = regions[r];
            uint regSize = reg.Size;
            uint pos = 0;
            while (pos < regSize)
            {
                int toRead = (int)Math.Min((uint)ChunkSize, regSize - pos);
                if (mem.ReadBytes(reg.Start + pos, buf, toRead))
                    ScanChunkForExactStrings(buf, toRead, reg.Start, (int)pos, needles, hitLists);

                if (pos + (uint)toRead >= regSize)
                    break;
                uint adv = (uint)(toRead - StrOverlap);
                pos += adv > 0 ? adv : (uint)toRead;
            }
        }

        if (hitLists[2].Count == 0 && hitLists[4].Count == 0)
        {
            _pendingSchemaDiagMsg = string.Format(
                CultureInfo.InvariantCulture,
                "SCHEMA_HOLD_MELEE no_strings h={0} t={1}",
                hitLists[0].Count,
                hitLists[1].Count);
            return;
        }

        HashSet<ulong> healthSet = new HashSet<ulong>(hitLists[0]);
        HashSet<ulong> teamSet = new HashSet<ulong>(hitLists[1]);
        HashSet<ulong> stateSet = new HashSet<ulong>(hitLists[2]);
        HashSet<ulong> typeSet = new HashSet<ulong>(hitLists[3]);
        HashSet<ulong> fxSet = new HashSet<ulong>(hitLists[4]);

        HashSet<ulong> allTargets = new HashSet<ulong>();
        for (int k = 0; k < hitLists.Length; k++)
        {
            for (int j = 0; j < hitLists[k].Count; j++)
                allTargets.Add(hitLists[k][j]);
        }

        int[] candidateDeltas = new int[] { 0x10, 0x0C, 0x14, 0x18, 0x08 };
        int[] deltaVotes = new int[candidateDeltas.Length];
        List<byte[]> stateRecs = new List<byte[]>(8);
        List<byte[]> typeRecs = new List<byte[]>(8);
        List<byte[]> fxRecs = new List<byte[]>(8);
        byte[] tailRec = new byte[32];

        for (int r = 0; r < regions.Count; r++)
        {
            ProcessMemory.CodeRegion reg = regions[r];
            uint regSize = reg.Size;
            uint pos = 0;
            while (pos < regSize)
            {
                int toRead = (int)Math.Min((uint)ChunkSize, regSize - pos);
                if (mem.ReadBytes(reg.Start + pos, buf, toRead))
                {
                    ulong chunkAddr = reg.Start + pos;
                    int startMisalign = (int)(chunkAddr & 7UL);
                    int scanPos = startMisalign == 0 ? 0 : (8 - startMisalign);
                    int scanLimit = toRead - 8;
                    for (int i = scanPos; i <= scanLimit; i += 8)
                    {
                        ulong ptr = BitConverter.ToUInt64(buf, i);
                        if (!allTargets.Contains(ptr))
                            continue;

                        byte[] rec;
                        int recOff;
                        if (i + 32 <= toRead)
                        {
                            rec = buf;
                            recOff = i;
                        }
                        else
                        {
                            if (!mem.ReadBytes(chunkAddr + (ulong)i, tailRec, 32))
                                continue;
                            rec = tailRec;
                            recOff = 0;
                        }

                        ulong typePtr = BitConverter.ToUInt64(rec, recOff + 8);
                        if (typePtr != 0 && !ProcessMemory.IsValidUserAddress(typePtr))
                            continue;

                        if (healthSet.Contains(ptr))
                        {
                            for (int d = 0; d < candidateDeltas.Length; d++)
                            {
                                int offVal = BitConverter.ToInt32(rec, recOff + candidateDeltas[d]) & 0xFFFF;
                                if (offVal == Offsets.Health)
                                    deltaVotes[d]++;
                            }
                        }
                        if (teamSet.Contains(ptr))
                        {
                            for (int d = 0; d < candidateDeltas.Length; d++)
                            {
                                int offVal = BitConverter.ToInt32(rec, recOff + candidateDeltas[d]) & 0xFFFF;
                                if (offVal == Offsets.TeamNum)
                                    deltaVotes[d]++;
                            }
                        }
                        if (stateSet.Contains(ptr))
                        {
                            byte[] copy = new byte[32];
                            Buffer.BlockCopy(rec, recOff, copy, 0, 32);
                            stateRecs.Add(copy);
                        }
                        if (typeSet.Contains(ptr))
                        {
                            byte[] copy = new byte[32];
                            Buffer.BlockCopy(rec, recOff, copy, 0, 32);
                            typeRecs.Add(copy);
                        }
                        if (fxSet.Contains(ptr))
                        {
                            byte[] copy = new byte[32];
                            Buffer.BlockCopy(rec, recOff, copy, 0, 32);
                            fxRecs.Add(copy);
                        }
                    }
                }

                if (pos + (uint)toRead >= regSize)
                    break;
                uint adv = (uint)(toRead - PtrOverlap);
                pos += adv > 0 ? adv : (uint)toRead;
            }
        }

        int bestDelta = 0x10;
        int bestVotes = deltaVotes[0];
        for (int d = 1; d < candidateDeltas.Length; d++)
        {
            if (deltaVotes[d] > bestVotes)
            {
                bestVotes = deltaVotes[d];
                bestDelta = candidateDeltas[d];
            }
        }

        List<int> stateCands = new List<int>(stateRecs.Count);
        for (int i = 0; i < stateRecs.Count; i++)
            stateCands.Add(BitConverter.ToInt32(stateRecs[i], bestDelta) & 0xFFFF);

        List<int> typeCands = new List<int>(typeRecs.Count);
        for (int i = 0; i < typeRecs.Count; i++)
            typeCands.Add(BitConverter.ToInt32(typeRecs[i], bestDelta) & 0xFFFF);

        List<int> fxCands = new List<int>(fxRecs.Count);
        for (int i = 0; i < fxRecs.Count; i++)
            fxCands.Add(BitConverter.ToInt32(fxRecs[i], bestDelta) & 0xFFFF);

        int bestState = -1;
        int bestType = -1;
        int bestFx = -1;
        int bestPairScore = -1;
        for (int si = 0; si < stateCands.Count; si++)
        {
            int sOff = stateCands[si];
            if (sOff < 0x500 || sOff > 0x2800 || (sOff & 3) != 0) continue;
            for (int fi = 0; fi < fxCands.Count; fi++)
            {
                int fOff = fxCands[fi];
                if (fOff < 0x500 || fOff > 0x2800) continue;
                int score = (Math.Abs(sOff - fOff) <= 0x100) ? 10 : 1;
                if (score > bestPairScore)
                {
                    bestPairScore = score;
                    bestState = sOff;
                    bestFx = fOff;
                }
            }
        }

        if (bestState <= 0)
            bestState = PickClusteredOffset(stateCands, -1, -1, 0x500, 0x2800, true);
        if (bestFx <= 0)
            bestFx = PickClusteredOffset(fxCands, bestState, -1, 0x500, 0x2800, false);
        bestType = PickClusteredOffset(typeCands, bestState, bestFx, 0x500, 0x2800, true);

        _holdMeleeStateOff = bestState;
        _holdMeleeTypeOff = bestType;
        _holdMeleeChargeFxOff = bestFx;

        _pendingSchemaDiagMsg = string.Format(
            CultureInfo.InvariantCulture,
            "SCHEMA_HOLD_MELEE delta=0x{0:X} state=0x{1:X} type=0x{2:X} fx=0x{3:X} strs={4}/{5}/{6} votes={7}",
            bestDelta,
            bestState >= 0 ? bestState : 0,
            bestType >= 0 ? bestType : 0,
            bestFx >= 0 ? bestFx : 0,
            hitLists[2].Count,
            hitLists[3].Count,
            hitLists[4].Count,
            bestVotes);
    }

    public void LogFakeCamEvent(string message)
    {
        if (string.IsNullOrEmpty(message))
            return;
        LogFakeCamDiag(DateTime.UtcNow, message);
    }

    private void LogFakeCamDiag(DateTime nowUtc, string message)
    {
        if (!EnableDiagLog || _fakeCamDiagCount >= MaxFakeCamDiagEvents || string.IsNullOrEmpty(message))
            return;

        try
        {
            string line = string.Format(
                CultureInfo.InvariantCulture,
                "[{0:HH:mm:ss.fff}] {1}",
                nowUtc,
                message) + Environment.NewLine;

            lock (_diagFileLock)
            {
                if (!_diagFileInitialized)
                {
                    File.WriteAllText(_angleDiagPath, line, Encoding.UTF8);
                    _diagFileInitialized = true;
                }
                else
                {
                    File.AppendAllText(_angleDiagPath, line, Encoding.UTF8);
                }
                _fakeCamDiagCount++;
            }
        }
        catch
        {
        }
    }

    private void LogEnemyStateDiag(
        DateTime nowUtc,
        string stage,
        ulong enemyPawn,
        int prevCombatState,
        int combatState,
        int abilitySlot,
        float velSpeedXY,
        float closingSpeed,
        float effectiveDistSq,
        bool hasEnemyAngle,
        double enemyAngleDeg,
        bool inHeavyLunge,
        bool signalFired,
        bool meleeAllowed,
        bool latched,
        bool blockedByMod)
    {
        if (!EnableDiagLog)
            return;
        if (_stateDiagCount >= MaxStateDiagEvents)
            return;

        bool isImmediateStage = string.Equals(stage, "STATE_INIT", StringComparison.Ordinal)
            || string.Equals(stage, "STATE_CHG", StringComparison.Ordinal);
        if (!isImmediateStage
            && _lastStateDiagUtc != DateTime.MinValue
            && (nowUtc - _lastStateDiagUtc).TotalMilliseconds < StateDiagMinIntervalMs)
        {
            return;
        }

        _lastStateDiagUtc = nowUtc;
        try
        {
            string distStr = (effectiveDistSq >= 0f && IsFiniteFloat(effectiveDistSq))
                ? Math.Sqrt(effectiveDistSq).ToString("0.0", CultureInfo.InvariantCulture)
                : "-";
            string angStr = hasEnemyAngle
                ? enemyAngleDeg.ToString("0.0", CultureInfo.InvariantCulture)
                : "-";
            string line = string.Format(
                CultureInfo.InvariantCulture,
                "[{0:HH:mm:ss.fff}] {1} pawn=0x{2:X} cs={3}->{4} slot={5} vel={6:0.0} close={7:0.0} dist={8} ang={9} lunge={10} sig={11} allow={12} latch={13} mod={14}",
                nowUtc,
                stage,
                enemyPawn,
                prevCombatState,
                combatState,
                abilitySlot,
                velSpeedXY,
                closingSpeed,
                distStr,
                angStr,
                inHeavyLunge ? 1 : 0,
                signalFired ? 1 : 0,
                meleeAllowed ? 1 : 0,
                latched ? 1 : 0,
                blockedByMod ? 1 : 0) + Environment.NewLine;

            if (!_diagFileInitialized)
            {
                File.WriteAllText(_angleDiagPath, line, Encoding.UTF8);
                _diagFileInitialized = true;
            }
            else
            {
                File.AppendAllText(_angleDiagPath, line, Encoding.UTF8);
            }
            _stateDiagCount++;
        }
        catch
        {
        }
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
        if (mem.ReadBytes(entity + OffChanneling, _abilStateBuf, AbilStateBlockSize))
        {
            channeling = _abilStateBuf[0];
            inCastDelay = _abilStateBuf[(int)(OffInCastDelay - OffChanneling)];
            shouldBeExecuted = _abilStateBuf[(int)(OffShouldBeExecuted - OffChanneling)];
            castCompleted = BitConverter.ToSingle(_abilStateBuf, (int)(OffCastCompleted - OffChanneling));
            channelStart = BitConverter.ToSingle(_abilStateBuf, (int)(OffChannelStart - OffChanneling));
            castDelayStart = BitConverter.ToSingle(_abilStateBuf, (int)(OffCastDelayStart - OffChanneling));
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

    private void ScanPawnModifiers(
        ProcessMemory mem,
        ulong moduleBase,
        uint moduleSize,
        ulong modProp,
        bool checkParry,
        bool checkCooldown,
        bool checkStun,
        out bool hasParry,
        out bool hasCooldown,
        out bool hasStun)
    {
        hasParry = false;
        hasCooldown = false;
        hasStun = false;

        if (!ProcessMemory.IsValidUserAddress(modProp))
            return;

        if (!mem.ReadBytes(modProp + OffModVecCount, _vecHdrBuf, _vecHdrBuf.Length))
            return;

        int count = BitConverter.ToInt32(_vecHdrBuf, 0);
        ulong vecPtr = BitConverter.ToUInt64(_vecHdrBuf, (int)(OffModVecPtr - OffModVecCount));
        if (count <= 0 || count > MaxModifiers || !ProcessMemory.IsValidUserAddress(vecPtr))
            return;

        int bytesNeeded = count * 8;
        if (_vecBuf.Length < bytesNeeded)
            _vecBuf = new byte[bytesNeeded];
        if (!mem.ReadBytes(vecPtr, _vecBuf, bytesNeeded))
            return;

        for (int i = 0; i < count; i++)
        {
            ulong modAddr = BitConverter.ToUInt64(_vecBuf, i * 8);
            if (!ProcessMemory.IsValidUserAddress(modAddr))
                continue;

            bool modParry = false;
            bool modCooldown = false;
            bool modStun = false;

            if (checkParry && !hasParry && IsParryVTable(mem, moduleBase, moduleSize, modAddr))
            {
                modParry = true;
                hasParry = true;
                if ((!checkCooldown || hasCooldown) && (!checkStun || hasStun))
                    return;
            }

            if (!mem.ReadBytes(modAddr, _modObjBuf, ModObjScanSize))
                continue;

            for (int off = 8; off <= ModObjScanSize - 8; off += 8)
            {
                ulong ptr = BitConverter.ToUInt64(_modObjBuf, off);
                if (!ProcessMemory.IsValidUserAddress(ptr))
                    continue;

                ScanModifierPointerStrings(
                    mem,
                    ptr,
                    checkParry && !hasParry,
                    checkCooldown && !hasCooldown,
                    checkStun && !hasStun,
                    ref modParry,
                    ref modCooldown,
                    ref modStun);

                if (modParry) hasParry = true;
                if (modCooldown) hasCooldown = true;
                if (modStun) hasStun = true;

                if ((!checkParry || hasParry) && (!checkCooldown || hasCooldown) && (!checkStun || hasStun))
                    return;

                if (modParry || modCooldown || modStun)
                    break;
            }
        }
    }

    private void ScanModifierPointerStrings(
        ProcessMemory mem,
        ulong ptr,
        bool checkParry,
        bool checkCooldown,
        bool checkStun,
        ref bool modParry,
        ref bool modCooldown,
        ref bool modStun)
    {
        if (!checkParry && !checkCooldown && !checkStun)
            return;

        if (mem.ReadBytes(ptr, _probeBuf, ProbeBufSize))
        {
            ClassifyAsciiBuffer(_probeBuf, ProbeBufSize, checkParry, checkCooldown, checkStun, ref modParry, ref modCooldown, ref modStun);
            if ((!checkParry || modParry) && (!checkCooldown || modCooldown) && (!checkStun || modStun))
                return;

            for (int v = 0; v < IndirectVDataOffsets.Length; v++)
            {
                ulong ip = BitConverter.ToUInt64(_probeBuf, (int)IndirectVDataOffsets[v]);
                if (!ProcessMemory.IsValidUserAddress(ip))
                    continue;

                ReadAndClassifyString(mem, ip, checkParry, checkCooldown, checkStun, ref modParry, ref modCooldown, ref modStun);
                if ((!checkParry || modParry) && (!checkCooldown || modCooldown) && (!checkStun || modStun))
                    return;
            }
            return;
        }

        ReadAndClassifyString(mem, ptr, checkParry, checkCooldown, checkStun, ref modParry, ref modCooldown, ref modStun);
        if ((!checkParry || modParry) && (!checkCooldown || modCooldown) && (!checkStun || modStun))
            return;

        for (int v = 0; v < IndirectVDataOffsets.Length; v++)
        {
            ulong ip = ReadPtrFast(mem, ptr + IndirectVDataOffsets[v]);
            if (!ProcessMemory.IsValidUserAddress(ip))
                continue;

            ReadAndClassifyString(mem, ip, checkParry, checkCooldown, checkStun, ref modParry, ref modCooldown, ref modStun);
            if ((!checkParry || modParry) && (!checkCooldown || modCooldown) && (!checkStun || modStun))
                return;
        }
    }

    private void ReadAndClassifyString(
        ProcessMemory mem,
        ulong addr,
        bool checkParry,
        bool checkCooldown,
        bool checkStun,
        ref bool modParry,
        ref bool modCooldown,
        ref bool modStun)
    {
        if (mem.ReadBytes(addr, _strBuf, ProbeBufSize))
        {
            ClassifyAsciiBuffer(_strBuf, ProbeBufSize, checkParry, checkCooldown, checkStun, ref modParry, ref modCooldown, ref modStun);
            return;
        }

        string s = mem.ReadName(addr, ProbeBufSize);
        if (string.IsNullOrEmpty(s))
            return;

        if (checkParry && !modParry && IsParryModifierName(s))
            modParry = true;
        if (checkCooldown && !modCooldown && IsParryCooldownName(s))
            modCooldown = true;
        if (checkStun && !modStun && IsParryStunName(s))
            modStun = true;
    }

    private static void ClassifyAsciiBuffer(
        byte[] buf,
        int maxLen,
        bool checkParry,
        bool checkCooldown,
        bool checkStun,
        ref bool modParry,
        ref bool modCooldown,
        ref bool modStun)
    {
        int len = 0;
        while (len < maxLen)
        {
            byte b = buf[len];
            if (b == 0) break;
            if (b < 0x20 || b >= 0x7F) return;
            len++;
        }

        if (len < 10) return;
        if (checkParry && !modParry && ContainsAsciiIgnoreCase(buf, len, "modifier_citadel_parry"))
            modParry = true;
        if (checkCooldown && !modCooldown && ContainsAsciiIgnoreCase(buf, len, "parry_cooldown_display"))
            modCooldown = true;
        if (checkStun && !modStun &&
            (ContainsAsciiIgnoreCase(buf, len, "parried_stun") || ContainsAsciiIgnoreCase(buf, len, "parry_stun")))
            modStun = true;
    }

    private static bool ContainsAsciiIgnoreCase(byte[] buf, int len, string lowerNeedle)
    {
        int nLen = lowerNeedle.Length;
        if (len < nLen) return false;
        int limit = len - nLen;
        for (int i = 0; i <= limit; i++)
        {
            int j = 0;
            for (; j < nLen; j++)
            {
                byte b = buf[i + j];
                if (b >= (byte)'A' && b <= (byte)'Z')
                    b = (byte)(b + 32);
                if (b != (byte)lowerNeedle[j])
                    break;
            }
            if (j == nLen)
                return true;
        }
        return false;
    }

    private bool IsParryVTable(ProcessMemory mem, ulong moduleBase, uint moduleSize, ulong objAddr)
    {
        if (moduleBase == 0 || moduleSize == 0)
            return false;

        ulong vtable = ReadPtrFast(mem, objAddr);
        if (vtable < 8 || vtable < moduleBase || vtable >= moduleBase + moduleSize)
            return false;

        bool cached;
        if (_vtableParryCache.TryGetValue(vtable, out cached))
            return cached;

        bool isParry = false;
        ulong col = ReadPtrFast(mem, vtable - 8UL);
        if (ProcessMemory.IsValidUserAddress(col) && ReadIntFast(mem, col) == 1)
        {
            uint tdRva = (uint)ReadIntFast(mem, col + 0x0CUL);
            if (tdRva > 0 && tdRva < moduleSize)
            {
                string raw = mem.ReadName(moduleBase + tdRva + 0x10UL, 96);
                if (!string.IsNullOrEmpty(raw) && raw.IndexOf("Modifier_Parry", StringComparison.OrdinalIgnoreCase) >= 0)
                    isParry = true;
            }
        }

        _vtableParryCache[vtable] = isParry;
        return isParry;
    }

    private static bool IsParryModifierName(string s)
    {
        return !string.IsNullOrEmpty(s)
            && s.IndexOf("modifier_citadel_parry", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool IsParryCooldownName(string s)
    {
        return !string.IsNullOrEmpty(s)
            && s.IndexOf("parry_cooldown_display", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool IsParryStunName(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        return s.IndexOf("parried_stun", StringComparison.OrdinalIgnoreCase) >= 0
            || s.IndexOf("parry_stun", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void PruneStatesAndQueue(ulong validLocalPawn)
    {
        if (_states.Count > 0)
        {
            _pruneBuf.Clear();
            foreach (KeyValuePair<ulong, PawnState> kv in _states)
            {
                bool isLocal = (validLocalPawn != 0 && kv.Key == validLocalPawn);
                if (!isLocal && !_seenEnemiesThisTick.Contains(kv.Key))
                    _pruneBuf.Add(kv.Key);
            }

            for (int i = 0; i < _pruneBuf.Count; i++)
                _states.Remove(_pruneBuf[i]);
        }

        for (int i = _pendingHeavies.Count - 1; i >= 0; i--)
        {
            ulong ep = _pendingHeavies[i].EnemyPawn;
            if (!_seenEnemiesThisTick.Contains(ep) || !_states.ContainsKey(ep))
                _pendingHeavies.RemoveAt(i);
        }

        for (int i = _pendingLights.Count - 1; i >= 0; i--)
        {
            ulong ep = _pendingLights[i].EnemyPawn;
            if (!_seenEnemiesThisTick.Contains(ep) || !_states.ContainsKey(ep))
                _pendingLights.RemoveAt(i);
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
