#pragma warning disable CS0579
using System;
using System.Buffers.Binary;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
#pragma warning restore CS0579

namespace LocalExile.Mods.ZenExile;

/// <summary>
/// ZenExile — unified server-side QoL mod for LocalExile 0.10.0.
/// All features run through GameEvents hooks and public server APIs; no client half (LECE) is required.
/// Settings are declared in settings.json and edited through Waypoint's settings editor.
/// </summary>
public sealed class ZenExileMod : IMod, IDisposable
{
    // ====================================================================================
    // Settings model — nested records match grouped settings.json
    // ====================================================================================

    public sealed partial record SettingsModel(
        AutoOpenGroup AutoOpen,
        CharacterVisualsGroup CharacterVisuals,
        LootVacuumGroup LootVacuum,
        MapVacuumFiltersGroup MapVacuumFilters,
        HeadhunterFilterGroup HeadhunterFilter
    );

    public sealed partial record AutoOpenGroup(
        bool AutoOpenEnabled = false,
        int AutoOpenRadius = 45,
        bool AutoOpenStrongboxes = false,
        bool AutoOpenEssences = false
    );

    public sealed partial record CharacterVisualsGroup(
        bool FixedCharSize = false
    );

    public sealed partial record LootVacuumGroup(
        bool CurrencyVacuumEnabled = false,
        bool ModdedCurrencyToExpandedStash = false,
        int CurrencyVacuumRadius = 60,
        bool EssenceVacuum = false,
        bool FragmentVacuum = false,
        bool DelveVacuum = false,
        bool BlightVacuum = false,
        bool DeliriumVacuum = false,
        bool BreachVacuum = false,
        bool UltimatumVacuum = false,
        bool DivinationCardVacuum = false
    );

    public sealed partial record MapVacuumFiltersGroup(
        bool MapVacuumEnabled = false,
        int MapVacuumRadius = 60,
        int MapVacuumMinTier = 1,
        bool VacuumNormalMaps = false,
        bool VacuumCorruptedNormalMaps = false,
        bool VacuumMagicMaps = false,
        bool VacuumCorruptedMagicMaps = false,
        bool VacuumRareMaps = false,
        bool VacuumCorruptedRareMaps = false,
        bool VacuumUniqueMaps = false,
        bool VacuumCorruptedUniqueMaps = false,
        bool VacuumNightmareMaps = false,
        bool VacuumCorruptedNightmareMaps = false,
        bool VacuumGuardianMaps = false,
        bool VacuumCorruptedGuardianMaps = false,
        bool VacuumExpeditionLogbooks = false,
        bool VacuumHeistContracts = false,
        bool VacuumHeistBlueprints = false,
        bool VacuumDeepwaterCharts = false
    );

    public sealed partial record HeadhunterFilterGroup(
        bool HhNoShroudWalker = false,
        bool HhNoIcePrison = false,
        bool HhNoTemporalBubble = false,
        bool HhNoEchoist = false,
        bool HhNoManaSiphoner = false,
        bool HhNoMagmaBarrier = false,
        bool HhNoTrickster = false
    );

    // ====================================================================================
    // Per-player runtime state
    // ====================================================================================

    readonly record struct AutoOpenCandidate(uint Id, string MetadataPath, int X, int Y, string Category, object? Source = null);

    sealed class PlayerState
    {
        // Object ids already opened this area (prevents re-opening).
        public readonly HashSet<uint> OpenedObjects = [];
        // Server-side area objects collected on AreaGenerated, checked by proximity on AreaTick.
        public readonly List<AutoOpenCandidate> AutoOpenCandidates = [];
        public string? AutoOpenAreaId;
        // Ground item entity ids already processed by vacuum this area (prevents double pickup).
        public readonly HashSet<uint> HandledGroundIds = [];
        // Ground ids known to be non-vacuum gear/flasks/skill gems (never currency/cards/etc.).
        public readonly HashSet<uint> NonLootGroundIds = [];
        public long PerfTickTicks;
        public long PerfAutoOpenTicks;
        public long PerfScanTicks;
        public long PerfVacuumTicks;
        public int PerfGround;
        public int PerfPicked;
        public int PerfSkipped;
        public long PerfTickGapTicks;
        public long PerfLastTickEndTs;
        public long PerfCollectTicks;
        public long PerfFilterTicks;
        public long PerfPickupTicks;
        public long PerfStashTicks;
        public long PerfRemoveTicks;
        public int PerfNetCalls;
        public double HhSafetyNextTick;
        public double AutoOpenRefreshNext;
        public double AutoOpenActionNext;
        public double ChestsOpenNext;
        public double StrongboxActionNext;
        public double EssenceActionNext;
        public bool NativeChestsLogged;
        public bool MapObjectsLogged;
        public double MapObjectsLogAt;
        public readonly HashSet<string> VacuumStashedLogged = [];
        public readonly Dictionary<uint, double> AutoOpenRetryAt = [];
        public readonly HashSet<uint> AutoOpenInFlight = [];
        // Per-zone dedup for debug log messages.
        public readonly HashSet<string> DebugDedup = [];
        public readonly HashSet<string> VacuumSkipDedup = [];
        public int AreaPicked;
        public int AreaLockers;
        public int AreaSkippedFull;
        public int AreaOpenedReported;
        public string? LastAreaId;
        public object? AreaInstance;
        public bool FixedCharSizeLogged;
        public bool AutoOpenLogged;
    }

    // ====================================================================================
    // Reflection: access to server's per-area object collections
    // ====================================================================================

    // CampaignChests.Areas -> Area has List<PlacedChest>? Chests (Id, Type, X, Y)
    static StoreRef? _chestsStore;
    // CampaignDoors.Areas -> Area has List<Door>? Doors (Id, Type, X, Y)
    static StoreRef? _doorsStore;
    static MethodInfo? _campaignDoorOpenLocked;
    static System.Collections.IDictionary? _campaignDoorSupported;
    // Type #2 entity doors: object-type hash catalog + positioned hashes for Area.Entities scanning.
    static Dictionary<uint, string>? _objectTypeByHash;
    static HashSet<uint>? _positionedTypeHashes;
    // MapStrongboxes.Areas -> Area has List<Box>? Boxes (Id, Type, X, Y)
    static StoreRef? _strongboxesStore;
    // MapEssences.Areas -> Area has List<Monolith>? Monoliths (Id, Variety, X, Y)
    static StoreRef? _essencesStore;

    // Cached direct area-action methods (strongboxes/essences) to avoid Use/walk-up.
    static bool _areaActionMethodsResolved;
    static MethodInfo? _strongboxCanUseMethod;
    static MethodInfo? _strongboxOpenMethod;
    static MethodInfo? _strongboxOpenNearMethod;
    static MethodInfo? _essenceKeepMethod;
    static MethodInfo? _essencePresentMethod;
    static MethodInfo? _essenceReleaseMethod;
    static MethodInfo? _essenceReleaseBossMethod;
    static MethodInfo? _essenceEnsureMethod;
    static bool _essenceEnsureResolved;

    // Cached native Abyss / Blight / Legion chest auto-open bindings.
    static bool _mechanicAutoOpenResolved;
    static long _mechanicBindRetryAt;
    static Type? _abyssType, _blightType, _blightChestsType, _legionType, _legionOutputType;
    static MethodInfo? _abyssOpenNearMethod, _abyssAllOfMethod;
    static MethodInfo? _abyssChestClickMethod, _abyssChestOpenedMethod, _abyssDropRewardMethod, _abyssSaveMethod, _abyssSendMethod;
    static MethodInfo? _blightOfMethod, _blightAreaStatsMethod, _blightSharedMethod, _blightMembersMethod;
    static MethodInfo? _blightSaveMethod, _blightHudSnapshotMethod, _blightResolveChestInfoMethod;
    static MethodInfo? _blightRollChestLootMethod, _blightPlaceItemsMethod, _blightBuildChestObjectMethod;
    static int _blightClusterRadius = 15, _blightMaxReopens = 5;
    static MethodInfo? _legionAllOfMethod, _legionKeepMethod, _legionResolveChestInfoMethod, _legionPlaceBoxMethod;
    static MethodInfo? _legionOutputToAreaMethod, _legionOutputRemoveMethod, _legionBuildChestObjectMethod;
    static Type? _expeditionType;
    static FieldInfo? _expeditionStatesField;
    static MethodInfo? _expeditionStatesTryGetMethod, _expeditionRollChestRewardsMethod, _expeditionAwardArtifactsMethod;
    static MethodInfo? _expeditionDropRewardMethod, _expeditionPersistMethod;
    static MethodInfo? _expeditionFactionFromChestMethod, _expeditionRngMethod, _expeditionAreaLevelMethod, _expeditionFloorMethod;
    static MethodInfo? _chestOpenMethod, _chestPlayOpenMethod, _chestDropAfterOpenMethod;
    static double _chestDropDelaySeconds = 0.25;
    static object? _abyssEncounter, _blightEncounter, _legionModule, _expeditionEncounter;
    // Cached Heist Smuggler's Cache / Mirage Djinn's Cache / Settlers Lost Shipment / Breach Grasping Coffer bindings.
    static bool _extendedAutoOpenResolved;
    static long _extendedBindRetryAt;
    static Type? _heistType, _mirageRealmType, _mirageCachesType, _settlersOreType, _breachType, _breachTablesType;
    static MethodInfo? _heistForMethod, _heistOpenMethod;
    static object? _heistEncounter, _settlersEncounter, _breachEncounter;
    static FieldInfo? _mirageStatesField;
    static MethodInfo? _mirageStatesTryGetMethod, _mirageOpenMethod, _mirageSaveMethod;
    static MethodInfo? _settlersOfMethod, _settlersDropLootMethod, _settlersOpenLostShipmentMethod;
    static MethodInfo? _breachOfMethod, _breachAtlasMethod, _breachRngMethod, _breachAreaLevelMethod;
    static MethodInfo? _breachShowChestMethod, _breachDropRewardsMethod, _breachSaveMethod, _breachSetObjectTransitionMethod;
    static string _mechanicBindLineLogged = "";

    // ====================================================================================
    // Reflection: access to StolenMods internals for Headhunter mod blocking
    // ====================================================================================

    static FieldInfo? _stolenStacksField;
    static FieldInfo? _stolenLockField;
    static FieldInfo? _stolenChangedField;
    static MethodInfo? _stolenStatsMethod;
    static bool _hhReflectionResolved;
    static bool _hhHashesBound;
    static string? _hhBoundLine;

    // Blocked Headhunter mod Ids -> resolved Mods.dat hashes (filled on first use).
    static readonly Dictionary<string, List<ushort>> BlockedHhModHashes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MonsterModShroudWalker"] = [],
        ["MonsterModIcePrison"] = [],
        ["MonsterModTemporalAura"] = [],
        ["MonsterModEchoist"] = [],
        ["MonsterModManaSiphonAura"] = [],
        ["MonsterModMagmaBarrier"] = [],
        ["MonsterModTrickster"] = [],
    };

    // Alternate Mods.dat names for HH mods whose exact ids differ locally.
    // Echoist ("Repeating Skills") is MonsterModSkillRepeat in Mods.dat (per headhunterqol Labels table).
    static readonly Dictionary<string, string[]> BlockedHhModAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MonsterModEchoist"] = ["MonsterModSkillRepeat", "SkillRepeat", "Echoist", "Repeater", "SpellEcho"],
        ["MonsterModTrickster"] = ["Trickster", "Flee", "SmokeMine"],
    };

    // ====================================================================================
    // Metadata paths that must NEVER be auto-opened
    // ====================================================================================

    static readonly string[] IgnoredObjectPathPrefixes =
    {
        "Metadata/Terrain/Heist/",
        "Metadata/Heist/",
        "Metadata/Terrain/Incursion/",
        "Metadata/Terrain/Temple/",
        "Metadata/Incursion/",
        "Metadata/Terrain/Labyrinth/Objects/GoldenDoor",
        "Metadata/Terrain/Labyrinth/Objects/SilverDoor",
        "Metadata/Labyrinth/",
        "Metadata/MiscellaneousObjects/AreaTransition",
        "Metadata/MiscellaneousObjects/Portal",
        "Metadata/QuestObjects/Waypoint",
        "Metadata/Shrines/Shrine",
        "Metadata/Shrines/Darkshrine",
        "Metadata/Terrain/Atlas/Exarch/",
        "Metadata/Terrain/Atlas/Eater/",
        "Metadata/Terrain/Atlas/Maven/",
        "Metadata/Terrain/Atlas/Shaper/",
        "Metadata/Terrain/Atlas/Elder/",
        "Metadata/Terrain/Blight/",
        "Metadata/Terrain/Ritual/",
        "Metadata/Terrain/Ultimatum/",
        "Metadata/Terrain/Metamorph/",
        "Metadata/Terrain/Expedition/",
    };

    // Metadata paths that ARE auto-opened when Auto-Open Doors & Chests is ON.
    static readonly string[] AutoOpenPathPrefixes =
    {
        "Metadata/MiscellaneousObjects/Chest",
        "Metadata/MiscellaneousObjects/Door",
        "Metadata/MiscellaneousObjects/Barrel",
        "Metadata/MiscellaneousObjects/Urn",
        "Metadata/MiscellaneousObjects/Cocoon",
    };

    // Strict guard for auto-openable doors: keyed/locked, puzzle/mechanism, quest-gate, boss, league and transition doors are never auto-opened.
    static readonly string[] ForbiddenAutoOpenDoorTokens =
    {
        "GoldenDoor", "Golden_Door", "Golden Door", "SilverDoor", "Silver_Door", "Silver Door",
        "Puzzle", "Switch", "Lever", "Plate", "CounterDoor", "Locked",
        "BlackCore", "CoreTransition", "Malachai", "BellyArenaDoor", "HarvestBlocker", "ArenaDoor",
        "Gate", "Portal", "Transition", "Heist", "Incursion", "Betrayal", "Safehouse", "Catarina",
        "Bestiary", "Menagerie", "Vinktar", "Sewer", "Vault", "Memory", "Boss", "Spawner",
        "Abyss", "Blight", "Legion", "Expedition", "Breach", "Delirium", "Ritual", "Sanctum",
        "Deepwater", "Settlers", "Ultimatum", "Delve", "Darkshrine", "Plaque"
    };

    // Strongboxes (separate toggle, default OFF).
    static readonly string[] StrongboxPathPrefixes =
    {
        "Metadata/MiscellaneousObjects/Strongbox",
    };

    // Essence monoliths (separate toggle, default OFF; 3 sequential activations).
    static readonly string[] EssencePathPrefixes =
    {
        "Metadata/MiscellaneousObjects/EssenceMonolith",
    };

    // ====================================================================================
    // AtlasCatalog for real map tier detection (lazy, created on first vacuum tick)
    // ====================================================================================

    static AtlasCatalog? _atlasCatalog;
    static readonly object _atlasLock = new();

    // ====================================================================================
    // Soft integration with Expanded Currencies mod (no hard reference, no depends).
    // expandedcurrencies.dll publishes AppDomain delegates; the one we use deposits a bare
    // Item into the Expanded Currency stash: "localexile.expandedcurrencies.tryDepositItem".
    // ====================================================================================

    static Func<Player, Item, Task<bool>>? _expandedTryDepositItem;

    // Soft integration with native Expedition / Heist locker APIs (loaded module assemblies).
    const byte ExpeditionLockerAffinity = 23;
    const byte HeistLockerAffinity = 22;
    const byte DeepwaterLockerAffinity = 28;
    static Type? _expeditionLockerType, _heistLockerType, _deepwaterLockerType;
    static MethodInfo? _expeditionLockerRegionOf, _expeditionLockerStoreAffinity, _expeditionLockerLoadGameData, _expeditionLockerDirectStore;
    static MethodInfo? _heistLockerRegionOf, _heistLockerStoreAffinity, _heistLockerLoadGameData, _heistLockerDirectStore;
    static MethodInfo? _deepwaterLockerRegionOf, _deepwaterLockerStoreAffinity, _deepwaterLockerLoadGameData, _deepwaterLockerDirectStore;
    static PropertyInfo? _expeditionLockerRegions, _heistLockerRegions, _deepwaterLockerRegions;
    static bool _expeditionLockerDataLoaded, _heistLockerDataLoaded, _deepwaterLockerDataLoaded;
    static string? _expeditionLockerLoadError, _heistLockerLoadError, _deepwaterLockerLoadError;
    static long _expeditionLockerNextLoadTick, _heistLockerNextLoadTick, _deepwaterLockerNextLoadTick;
    static MethodInfo? _inventoryAccessorMethod;
    static bool _inventoryAccessorScanned;
    static readonly HashSet<string> _lockerFailureLogged = new(StringComparer.OrdinalIgnoreCase);
    static readonly object _lockerFailureLogLock = new();
    static int _areaTickInFlight;

    // ====================================================================================
    // Debug log (portable, no hardcoded paths)
    // ====================================================================================

    static string? _debugLogPath;
    static readonly object _debugLogLock = new();
    ZenLogger? _logger;
    Player? _lastPlayer;
    bool _stashProfileLogged;

    // ====================================================================================
    // Reentrancy guard for Stats hook (prevents StackOverflow via CharacterPlayerStats)
    // ====================================================================================

    [ThreadStatic] private static bool _inOnStats = false;

    // ====================================================================================
    // Fields
    // ====================================================================================

    IModContext _mod = null!;
    SettingsModel _settings = new(
        new AutoOpenGroup(),
        new CharacterVisualsGroup(),
        new LootVacuumGroup(),
        new MapVacuumFiltersGroup(),
        new HeadhunterFilterGroup()
    );
    readonly object _settingsLock = new();
    readonly ConditionalWeakTable<Player, PlayerState> _states = new();
    readonly List<IDisposable> _subscriptions = [];
    bool _disposed;
    bool _settingsSyncLogged;

    // ====================================================================================
    // Lifecycle
    // ====================================================================================

    public void Load(IModContext mod)
    {
        _mod = mod;
        try
        {
            _settings = mod.Settings<SettingsModel>() ?? _settings;
        }
        catch (Exception e)
        {
            mod.Log($"ZenExile settings load failed; using defaults: {e.Message}");
        }
        _settings = ZenExileServerSync.LoadOrSeedLiveSettings(_mod, _settings);
        _subscriptions.Add(Client.OnRuleset(_mod.Manifest.Id, Client.DefaultRulesetId, OnSettingsSyncAsync));

        // Initialize portable debug log path from context.Folder (never from mod's binaries folder).
        // context.Folder is Mods/Binaries/<id>, so the server root (which holds data/mods/) is three levels up.
        _debugLogPath = Path.GetFullPath(Path.Combine(_mod.Folder, "..", "..", "..", "data", "mods", _mod.Manifest.Id, _mod.Manifest.Id + "_debug.log"));
        try
        {
            var logDir = Path.GetDirectoryName(_debugLogPath);
            if (logDir is not null) Directory.CreateDirectory(logDir);
            _lastLoggedAreaId = null;
            _logger?.Dispose();
            _stashProfileLogged = false;
            _lastPlayer = null;
            string version = _mod.Manifest.Version;
            var loadedMods = DiscoverNeighborMods();
            _logger = new ZenLogger(_debugLogPath, version,
                [$"[INFO] SessionStart: version=v{version}, loadedMods=[{string.Join(",", loadedMods)}]"]);
            _logger.Start();
        }
        catch { _logger = null; _debugLogPath = null; }

        // Remove the legacy AI repair guide if present; it is no longer generated.
        try
        {
            var logDir = Path.GetDirectoryName(_debugLogPath);
            var oldGuidePath = Path.Combine(logDir ?? ".", $"{_mod.Manifest.Id}_ai_repair_guide.txt");
            if (File.Exists(oldGuidePath)) File.Delete(oldGuidePath);
        }
        catch { }

        DebugLog($"[INFO] Loaded version=v{_mod.Manifest.Version}");
        DebugLog(_hhBoundLine ?? "[HH] Bound 0/7 blocked mod hashes: pending player catalog");

        string id = _mod.Manifest.Id;

        // --- Fixed character size: cancel scale bonuses on every stat rebuild ---
        _subscriptions.Add(GameEvents.Stats.Add(id, OnStats));
        InstallFixedCharSizeHook();

        // --- Area tick: proximity auto-open + HH safety net + vacuum ---
        _subscriptions.Add(GameEvents.AreaTick.Add(id, GameEvents.Always(OnAreaTick)));
        // --- Loot vacuum: exact cyvsterrules tick scheme (0.5 s, ConditionalWeakTable<Player, Box>) ---
        _subscriptions.Add(GameEvents.AreaTick.Add(id, GameEvents.Always(VacuumTick)));

        // --- Kill: strip blocked Headhunter stolen modifiers from StolenMods ---
        _subscriptions.Add(GameEvents.Kill.Add(id, OnKillStripHh));

        // --- Area generated: build object cache from server collections ---
        _subscriptions.Add(GameEvents.AreaGenerated.Add(id, OnAreaGeneratedCacheObjects));

        // --- Object use: handle manual clicks on auto-openable objects ---
        _subscriptions.Add(GameEvents.ObjectUse.Add(id, OnObjectUseAutoOpen));

        // --- Player leaving: clean per-player state ---
        _subscriptions.Add(GameEvents.PlayerLeaving.Add(id, OnPlayerLeaving));

        _mod.Log($"ZenExile loaded (v{_mod.Manifest.Version}): auto-open={_settings.AutoOpen.AutoOpenEnabled}, fixed-size={_settings.CharacterVisuals.FixedCharSize}, currency-vacuum={_settings.LootVacuum.CurrencyVacuumEnabled}, map-vacuum={_settings.MapVacuumFilters.MapVacuumEnabled}, hh-filter={_settings.HeadhunterFilter.HhNoShroudWalker || _settings.HeadhunterFilter.HhNoIcePrison || _settings.HeadhunterFilter.HhNoTemporalBubble || _settings.HeadhunterFilter.HhNoEchoist || _settings.HeadhunterFilter.HhNoManaSiphoner || _settings.HeadhunterFilter.HhNoMagmaBarrier || _settings.HeadhunterFilter.HhNoTrickster}.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var sub in _subscriptions)
            sub.Dispose();
        _subscriptions.Clear();

        foreach (var kv in _states.ToArray())
        {
            try { EmitAreaSummary(kv.Key, kv.Value, kv.Value.LastAreaId); } catch { }
            RemovePlayerState(kv.Key);
        }
        _states.Clear();
        _logger?.Dispose();
        _logger = null;
    }

    bool RemovePlayerState(Player player) => _states.Remove(player);

    // ====================================================================================
    // Debug log: non-blocking, two-section pinned + 5-session ring (anonymous, no character names)
    // ====================================================================================

    sealed class ZenLogger : IDisposable
    {
        const int PinnedCapBytes = 32 * 1024;
        const int SessionCapBytes = 128 * 1024;
        const int MaxPreviousSessions = 4;
        const int FlushIntervalMs = 500;
        const string TruncationMarker = "--- Session log truncated (128 KB cap) ---";
        const string PinnedHeader = "=== PINNED CRITICAL / LAST ERRORS ===";
        const string PinnedFooter = "=== END PINNED ===";
        const string SessionFooter = "=== END SESSION ===";
        static readonly UTF8Encoding Utf8NoBom = new(false);

        sealed class PinnedEntry
        {
            public string Message = "";
            public int Count;
            public string LastUtc = "";
        }

        sealed class SessionEntry
        {
            public string Header = "";
            public readonly List<string> Lines = [];
            public bool Truncated;
        }

        readonly ConcurrentQueue<string> _queue = new();
        readonly object _gate = new();
        readonly string _path;
        readonly List<PinnedEntry> _pinned = [];
        readonly List<SessionEntry> _previous = [];
        readonly SessionEntry _current = new();
        readonly CancellationTokenSource _cts = new();
        Thread? _thread;
        bool _disposed;

        public ZenLogger(string path, string version, IEnumerable<string> initialLines)
        {
            _path = path;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            LoadExisting();
            _current.Header = $"=== SESSION {DateTime.UtcNow:O} | v{version} ===";
            string ts = UtcStamp();
            foreach (string line in initialLines)
                AddCurrentLineLocked($"[{ts}] {Sanitize(line)}");
            WriteSnapshotLocked();
        }

        public void Start()
        {
            if (_thread is not null || _disposed) return;
            _thread = new Thread(Run) { IsBackground = true, Name = "ZenExileDebugLog" };
            _thread.Start();
        }

        public void Enqueue(string message)
        {
            if (_disposed || string.IsNullOrWhiteSpace(message)) return;
            _queue.Enqueue($"[{UtcStamp()}] {Sanitize(message)}");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts.Cancel(); } catch { }
            try { _thread?.Join(2000); } catch { }
            Flush();
            try { _cts.Dispose(); } catch { }
        }

        void Run()
        {
            try
            {
                while (!_cts.Token.WaitHandle.WaitOne(FlushIntervalMs)) Flush();
            }
            catch { }
            Flush();
        }

        void Flush()
        {
            try
            {
                lock (_gate)
                {
                    bool changed = false;
                    while (_queue.TryDequeue(out string? line))
                    {
                        ApplyLineLocked(line);
                        changed = true;
                    }
                    if (changed) WriteSnapshotLocked();
                }
            }
            catch { }
        }

        void ApplyLineLocked(string line)
        {
            string trimmed = line.TrimEnd('\r', '\n');
            if (trimmed.Length == 0) return;
            string timestamp = UtcStamp();
            string message = trimmed;
            if (trimmed[0] == '[')
            {
                int close = trimmed.IndexOf(']');
                if (close > 1)
                {
                    timestamp = trimmed.Substring(1, close - 1);
                    message = trimmed.Substring(close + 1).TrimStart();
                }
            }
            if (IsPinnedMessage(message))
                AddOrUpdatePinnedLocked(new PinnedEntry { Message = message, Count = 1, LastUtc = timestamp });
            AddCurrentLineLocked($"[{timestamp}] {message}");
        }

        static bool IsPinnedMessage(string message)
        {
            if (message.StartsWith("[SKIP]", StringComparison.Ordinal)
                || message.StartsWith("[AREA_SUMMARY]", StringComparison.Ordinal)) return false;
            return message.Contains("[ERROR]", StringComparison.OrdinalIgnoreCase)
                || message.Contains("[Vacuum:Locker]", StringComparison.OrdinalIgnoreCase)
                || message.Contains("Missing server method", StringComparison.OrdinalIgnoreCase)
                || message.Contains("exception", StringComparison.OrdinalIgnoreCase)
                || message.Contains("error", StringComparison.OrdinalIgnoreCase)
                || message.Contains("failed", StringComparison.OrdinalIgnoreCase);
        }

        void AddOrUpdatePinnedLocked(PinnedEntry incoming)
        {
            incoming.Message = Sanitize(incoming.Message);
            if (incoming.Message.Length > 2000) incoming.Message = incoming.Message.Substring(0, 2000);
            int found = _pinned.FindIndex(e => string.Equals(e.Message, incoming.Message, StringComparison.Ordinal));
            if (found >= 0)
            {
                PinnedEntry existing = _pinned[found];
                existing.Count = Math.Max(1, existing.Count + Math.Max(1, incoming.Count));
                existing.LastUtc = incoming.LastUtc;
                _pinned.RemoveAt(found);
                _pinned.Add(existing);
            }
            else _pinned.Add(incoming);
            EnforcePinnedCapLocked();
        }

        void EnforcePinnedCapLocked()
        {
            while (_pinned.Count > 0 && Utf8NoBom.GetByteCount(RenderPinned()) > PinnedCapBytes)
                _pinned.RemoveAt(0);
        }

        string RenderPinned()
        {
            var sb = new StringBuilder();
            sb.Append(PinnedHeader).Append('\n');
            foreach (PinnedEntry e in _pinned)
            {
                sb.Append('[').Append(e.LastUtc).Append("] ").Append(e.Message)
                    .Append(" (x").Append(e.Count.ToString(CultureInfo.InvariantCulture))
                    .Append("; last=").Append(e.LastUtc).Append(")\n");
            }
            sb.Append(PinnedFooter).Append('\n');
            return sb.ToString();
        }

        static string RenderSession(SessionEntry s)
        {
            var sb = new StringBuilder();
            sb.Append(s.Header).Append('\n');
            foreach (string line in s.Lines) sb.Append(line).Append('\n');
            if (s.Truncated) sb.Append(TruncationMarker).Append('\n');
            sb.Append(SessionFooter).Append('\n');
            return sb.ToString();
        }

        void AddCurrentLineLocked(string line)
        {
            _current.Lines.Add(line);
            if (Utf8NoBom.GetByteCount(RenderSession(_current)) <= SessionCapBytes) return;
            _current.Truncated = true;
            while (_current.Lines.Count > 0 && Utf8NoBom.GetByteCount(RenderSession(_current)) > SessionCapBytes)
                _current.Lines.RemoveAt(0);
        }

        static void CapSession(SessionEntry s)
        {
            if (Utf8NoBom.GetByteCount(RenderSession(s)) <= SessionCapBytes) return;
            s.Truncated = true;
            while (s.Lines.Count > 0 && Utf8NoBom.GetByteCount(RenderSession(s)) > SessionCapBytes)
                s.Lines.RemoveAt(0);
        }

        void LoadExisting()
        {
            if (!File.Exists(_path)) return;
            string[] lines;
            try { lines = File.ReadAllLines(_path, Utf8NoBom); } catch { return; }
            bool inPinned = false;
            SessionEntry? session = null;
            var parsed = new List<SessionEntry>();
            foreach (string raw in lines)
            {
                string line = raw.TrimEnd('\r');
                if (line == PinnedHeader) { inPinned = true; continue; }
                if (line == PinnedFooter) { inPinned = false; continue; }
                if (inPinned)
                {
                    if (TryParsePinned(line, out PinnedEntry? entry) && entry is not null)
                        AddOrUpdatePinnedLocked(entry);
                    continue;
                }
                if (line.StartsWith("=== SESSION ", StringComparison.Ordinal))
                {
                    session = new SessionEntry { Header = line };
                    parsed.Add(session);
                    continue;
                }
                if (line == SessionFooter) { session = null; continue; }
                if (session is null || line.Length == 0) continue;
                if (line == TruncationMarker) { session.Truncated = true; continue; }
                session.Lines.Add(line);
            }
            int start = Math.Max(0, parsed.Count - MaxPreviousSessions);
            for (int i = start; i < parsed.Count; i++)
            {
                CapSession(parsed[i]);
                _previous.Add(parsed[i]);
            }
            EnforcePinnedCapLocked();
        }

        static bool TryParsePinned(string line, out PinnedEntry? entry)
        {
            entry = null;
            if (line.Length < 4 || line[0] != '[') return false;
            int close = line.IndexOf(']');
            if (close < 2) return false;
            string timestamp = line.Substring(1, close - 1);
            string rest = line.Substring(close + 1).TrimStart();
            string message = rest;
            string last = timestamp;
            int count = 1;
            int suffix = rest.LastIndexOf(" (x", StringComparison.Ordinal);
            if (suffix > 0 && rest.EndsWith(")", StringComparison.Ordinal))
            {
                string inner = rest.Substring(suffix + 3, rest.Length - suffix - 4);
                int sep = inner.IndexOf("; last=", StringComparison.Ordinal);
                if (sep > 0
                    && int.TryParse(inner.AsSpan(0, sep), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedCount))
                {
                    count = Math.Max(1, parsedCount);
                    last = inner.Substring(sep + 7);
                    message = rest.Substring(0, suffix);
                }
            }
            if (message.Length == 0) return false;
            entry = new PinnedEntry { Message = message, Count = count, LastUtc = last };
            return true;
        }

        void WriteSnapshotLocked()
        {
            var sb = new StringBuilder(RenderPinned());
            foreach (SessionEntry s in _previous) sb.Append(RenderSession(s));
            sb.Append(RenderSession(_current));
            try { File.WriteAllBytes(_path, Utf8NoBom.GetBytes(sb.ToString())); } catch { }
        }

        static string UtcStamp() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        static string Sanitize(string message) =>
            message.Replace("\r\n", " | ").Replace('\r', ' ').Replace('\n', ' ');
    }

    List<string> DiscoverNeighborMods()
    {
        var mods = new List<string>();
        try
        {
            var root = new DirectoryInfo(Path.GetFullPath(_mod.Folder)).Parent;
            if (root is not null && root.Exists)
            {
                foreach (DirectoryInfo dir in root.GetDirectories())
                {
                    if (string.Equals(dir.Name, _mod.Manifest.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    if (File.Exists(Path.Combine(dir.FullName, "mod.json"))) mods.Add(dir.Name);
                }
            }
        }
        catch { }
        mods.Sort(StringComparer.OrdinalIgnoreCase);
        return mods;
    }

    void DebugLog(string message) => _logger?.Enqueue(message);

    int CountFreeInvSlots(Player? player)
    {
        if (player is null) return -1;
        try
        {
            PlayerInventories? inv = FindPlayerInventories(player);
            if (inv is null) return -1;
            int used = 0;
            foreach (InventoryItem it in inv.Items(PlayerInventories.MainInventory))
            {
                if (Game.ShapeOf(it.Item) is { } shape)
                    used += Math.Max(1, (int)shape.Width) * Math.Max(1, (int)shape.Height);
            }
            return Math.Max(0, 60 - used);
        }
        catch { return -1; }
    }

    void EnsureStashProfileLogged()
    {
        if (_stashProfileLogged) return;
        _stashProfileLogged = true;
        bool currency = false, map = false, div = false, ess = false, frag = false;
        bool expanded = ResolveExpandedDeposit();
        try
        {
            Player? player = _lastPlayer;
            AccountStash? stash = player is null ? null : Game.PersonalStashOf(player);
            if (stash is not null)
            {
                for (int i = 0; i < stash.Count; i++)
                {
                    if (!stash.IsShownTab(i)) continue;
                    string name = stash.NameOf(i) ?? "";
                    byte? kind = stash.TabType(i);
                    string kindName = kind is byte k ? ResolveTabKindName(k) ?? "" : "";
                    string text = name + "|" + kindName;
                    if ((kind is byte kk && IsMapTabKind(kk)) || text.Contains("map", StringComparison.OrdinalIgnoreCase)) map = true;
                    if (text.Contains("currency", StringComparison.OrdinalIgnoreCase)) currency = true;
                    if (text.Contains("divination", StringComparison.OrdinalIgnoreCase) || text.Contains("card", StringComparison.OrdinalIgnoreCase)) div = true;
                    if (text.Contains("essence", StringComparison.OrdinalIgnoreCase)) ess = true;
                    if (text.Contains("fragment", StringComparison.OrdinalIgnoreCase) || text.Contains("scarab", StringComparison.OrdinalIgnoreCase)) frag = true;
                }
            }
        }
        catch { }
        DebugLog(FormattableString.Invariant(
            $"[INFO] StashProfile: Currency={currency},Map={map},Div={div},Ess={ess},Frag={frag},Expanded={expanded}"));
    }

    void EmitAreaSummary(Player player, PlayerState state, string? areaId)
    {
        int opened = Math.Max(0, state.OpenedObjects.Count - state.AreaOpenedReported);
        if (state.AreaPicked == 0 && state.AreaLockers == 0 && state.AreaSkippedFull == 0 && opened == 0) return;
        string id = string.IsNullOrEmpty(areaId) ? "unknown" : areaId!;
        DebugLog(FormattableString.Invariant(
            $"[AREA_SUMMARY] AreaSummary[{id}]: picked={state.AreaPicked}, lockers={state.AreaLockers}, opened={opened}, skippedFull={state.AreaSkippedFull}, freeInv={CountFreeInvSlots(player)}"));
        state.AreaPicked = 0;
        state.AreaLockers = 0;
        state.AreaSkippedFull = 0;
        state.AreaOpenedReported = state.OpenedObjects.Count;
    }
    void LogPerfSpike(PlayerState state, long totalTicks)
    {
        double freq = System.Diagnostics.Stopwatch.Frequency;
        double totalMs = totalTicks * 1000.0 / freq;
        double gapMs = state.PerfTickGapTicks * 1000.0 / freq;
        if (totalMs < 45.0) return;
        double openMs = state.PerfAutoOpenTicks * 1000.0 / freq;
        double collectMs = state.PerfCollectTicks * 1000.0 / freq;
        double filterMs = state.PerfFilterTicks * 1000.0 / freq;
        double pickupMs = state.PerfPickupTicks * 1000.0 / freq;
        double stashMs = state.PerfStashTicks * 1000.0 / freq;
        double removeMs = state.PerfRemoveTicks * 1000.0 / freq;
        double vacMs = (state.PerfScanTicks + state.PerfVacuumTicks) * 1000.0 / freq;
        string reason;
        if (gapMs >= 65.0) reason = "Mixed";
        else if (openMs >= 10.0 && vacMs >= 10.0) reason = "Mixed";
        else if (openMs > vacMs) reason = "AutoOpenBurst";
        else reason = "VacuumBurst";
        DebugLog($"[PerfSpike] Reason={reason} Total={totalMs:F1}ms TickGap={gapMs:F1}ms | AutoOpen={openMs:F1}ms Collect={collectMs:F1}ms Filter={filterMs:F1}ms Pickup={pickupMs:F1}ms Stash={stashMs:F1}ms Remove={removeMs:F1}ms | Ground={state.PerfGround} Picked={state.PerfPicked} Skipped={state.PerfSkipped} NetCalls={state.PerfNetCalls}");
    }

    string BuildInitLine()
    {
        ResolveAreaActionMethods();
        ResolveObjectStores();
        ResolveExpandedDeposit();
        ResolveLockerApis();
        ResolveMechanicAutoOpen();
        bool runChests = false, runBreakables = false;
        try
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            runChests = typeof(GameEvents).GetMethod("RunChestsOpened", flags) is not null;
            runBreakables = typeof(GameEvents).GetMethod("RunBreakablesHit", flags) is not null;
        }
        catch { }
        var unbound = BlockedHhModHashes.Where(kv => kv.Value.Count == 0).Select(kv => kv.Key).ToList();
        int bound = BlockedHhModHashes.Count - unbound.Count;
        string hh = unbound.Count > 0
            ? $"HH={bound}/7, unbound=[{string.Join(",", unbound)}]"
            : $"HH={bound}/7";
        static string St(bool ok) => ok ? "bound" : "missing";
        MechanicBindingStatus(out string abyss, out string blight, out string legion, out string expedition);
        string expLocker = LockerBindingStatus(expedition: true);
        string heistLocker = LockerBindingStatus(expedition: false);
        return $"[Init] RunChestsOpened={St(runChests)}, RunBreakablesHit={St(runBreakables)}, OpenNear={St(_strongboxOpenNearMethod is not null)}, MapEssences.Areas={St(_essencesStore is not null)}, ExpandedCurrencies={St(_expandedTryDepositItem is not null)}, Abyss={abyss}, Blight={blight}, Legion={legion}, Expedition={expedition}, ExpLocker={expLocker}, HeistLocker={heistLocker}, {hh}";
    }

    static string? _lastLoggedAreaId;
    void ResetDebugLogForArea(string areaId)
    {
        if (_debugLogPath is null) return;
        try
        {
            if (string.Equals(_lastLoggedAreaId, areaId, StringComparison.Ordinal)) return;
            _lastLoggedAreaId = areaId;
            DebugLog($"[Area] Entered {areaId}");
            if (_hhBoundLine is not null) DebugLog(_hhBoundLine);
            DebugLog(BuildInitLine());
        }
        catch { }
    }

    void UpdateGuideHhLine(string line)
    {
        try
        {
            if (_debugLogPath is null) return;
            var logDir = Path.GetDirectoryName(_debugLogPath);
            var aiPath = Path.Combine(logDir ?? ".", $"{_mod.Manifest.Id}_ai_repair_guide.txt");
            if (!File.Exists(aiPath)) return;
            var lines = File.ReadAllText(aiPath).Replace("\r\n", "\n").Split('\n').ToList();
            int idx = lines.FindIndex(l => l.StartsWith("[HH] Bound ", StringComparison.Ordinal));
            if (idx >= 0) lines[idx] = line;
            else
            {
                int at = lines.FindIndex(l => l.StartsWith("LOADED ASSEMBLIES", StringComparison.Ordinal));
                lines.Insert(at >= 0 ? at : Math.Max(0, lines.Count - 1), line);
            }
            File.WriteAllText(aiPath, string.Join(Environment.NewLine, lines));
        }
        catch { }
    }

    // ====================================================================================
    // Write AI repair guide (portable, no hardcoded paths)
    // ====================================================================================

    void WriteAiRepairGuide(string aiPath)
    {
        try
        {
            var s = Settings();
            var sb = new StringBuilder();
            sb.AppendLine("ZenExile AI Repair Guide");
            sb.AppendLine("========================");
            sb.AppendLine($"Generated: {DateTime.UtcNow:O}");
            sb.AppendLine($"Mod: ZenExile v{_mod.Manifest.Version}");
            sb.AppendLine("v1.0 (1.0.0): native in-place auto-open for Abyssal Troves (Abyss), Blight chests, Legion War Chests / War Hoards, and dug Expedition chests; chests open at their location with no walk-up, and dug Expedition chests open without touching the Expedition Detonator");
            sb.AppendLine("v1.0 (1.0.0) fixes: mechanic modules bound from abyss/blight/legion/expedition assemblies via all-GameEvents delegate/closure scan with lazy retry; Abyssal Trove auto-open runs before RunChestsOpened and replicates manual click (0x1bd ChestClick -> ChestOpened state updates -> DropReward -> Save) with no walk-up");
            sb.AppendLine("v1.0 (1.0.0) fixes (Blight/Legion): Blight open replicates BlightChests.UseChest exactly in place (gate, cluster state roll/commit/save, RemoveBlocker, HideMinimapIcon 0x02bc, native ChestAnimations.Open 0x01bd, PlaceItemsAround, DropAfterOpen, HUD snapshot) with no entity removal/recreation; Legion opens ALL unopened boxes of every encounter (all 5 factions + War Hoards) in place via native ChestAnimations.Open 0x01bd with no entity removal/recreation; ChestAnimations methods are bound with optional parameters; opened logs include items=N.");
            sb.AppendLine("LocalExile: 0.10.0-beta");
            sb.AppendLine($"Runtime data folder: {Path.GetDirectoryName(aiPath)}");
            sb.AppendLine();
            sb.AppendLine("ARCHITECTURE:");
            sb.AppendLine("  - IMod implementation (ZenExileMod) driven by GameEvents hooks; no client half required");
            sb.AppendLine("  - Settings: settings.json with 4 groups (AutoOpen, CharacterVisuals, LootVacuum, HeadhunterFilter)");
            sb.AppendLine("  - Portable source: Source/ZenExileMod.cs + Source/ZenExile.csproj (relative references)");
            sb.AppendLine();
            sb.AppendLine("GAME EVENTS USED:");
            sb.AppendLine("  - GameEvents.Stats: FixedCharSize (zeroes scale totals from sheet.Added; never calls CharacterPlayerStats)");
            sb.AppendLine("  - GameEvents.AreaTick (OnAreaTick): [Tick] Alive pulse, radius auto-open at full AutoOpenRadius (5..200): essences 0.10 s (cloned MapEssences+Monolith Keep/Present/Release*), strongboxes 0.20 s (MapStrongboxes.OpenNear), Abyss/Blight/Legion/Expedition mechanic chests 0.20 s (native in-place openers, all ready chests per pass, strictly before RunChestsOpened), chests/barrels 0.85 s (RunChestsOpened + RunBreakablesHit), HH safety net every 0.25 s");
            sb.AppendLine("  - GameEvents.AreaTick (VacuumTick): vacuum sweep every 0.5 s (ConditionalWeakTable<Player, VacuumBox>); disabled in Town and Hideout areas");
            sb.AppendLine("  - GameEvents.Kill: strip blocked Headhunter stolen mods from StolenMods._stacks");
            sb.AppendLine("  - GameEvents.AreaGenerated: collect server-side area objects for proximity auto-open");
            sb.AppendLine("  - GameEvents.ObjectUse: manual-click fallback for auto-open");
            sb.AppendLine("  - GameEvents.PlayerLeaving: clean per-player state");
            sb.AppendLine();
            sb.AppendLine("REFLECTION MAP (System.Reflection, cached):");
            sb.AppendLine("  - CampaignChests.Areas -> Area.Chests (field, List<PlacedChest>: Id, Index, Type, X, Y, ...)");
            sb.AppendLine("  - CampaignDoors.Areas -> Area.Doors (field, List<Door>: Id, Type, Model, X, Y, ...)");
            sb.AppendLine("  - MapStrongboxes.Areas -> Area.Boxes (field, List<Box>: Id, Index, X, Y, Type, ...)");
            sb.AppendLine("  - MapEssences.Areas -> Area.Monoliths (field, List<Monolith>: Id, Index, X, Y, Variety, ...)");
            sb.AppendLine("    Access: static field 'Areas' on each server class, then TryGetValue(player.Instance, out area).");
            sb.AppendLine("  - player.StolenMods._stacks (Dictionary<ushort, Stack>): key = Mods.dat hash");
            sb.AppendLine("  - player.StolenMods._lock (System.Threading.Lock), _changed (bool)");
            sb.AppendLine("  - StolenMods.Stats(StolenMods? other = null) is a METHOD returning IReadOnlyDictionary<uint, int>;");
            sb.AppendLine("    invoked via reflection with one null argument.");
            sb.AppendLine("  - Object opening: Abyss/Blight/Legion/Expedition mechanic openers on a 0.20 s tick (all ready chests in radius per pass, strictly before RunChestsOpened);");
            sb.AppendLine("    GameEvents.RunChestsOpened and RunBreakablesHit on a 0.85 s tick for ordinary chests/barrels/doors;");
            sb.AppendLine("    MapStrongboxes.OpenNear on a 0.20 s tick and cloned MapEssences+Monolith Keep/Present/Release* on a 0.10 s tick,");
            sb.AppendLine("    all at full AutoOpenRadius (5..200 cells); essences advance Stage 0->1->2->3 (~100 ms per stage), then Release/ReleaseBoss.");
            sb.AppendLine("  - v1.0 (1.0.0) mechanic chests (also under AutoOpenEnabled, full AutoOpenRadius, direct remote opens, no walk-up; dug Expedition chests open without touching the detonator):");
            sb.AppendLine("    Abyss trove: replicated manual click without walk (state.Gate + state.ChestOpened=true + AbyssWire.ChestClick 0x1bd + ChestOpened + DropReward + Save);");
            sb.AppendLine("    runs strictly BEFORE GameEvents.RunChestsOpened so native OpenNear (no 0x1bd) cannot open the trove first and leave its clickable stub;");
            sb.AppendLine("    Blight direct opener: exact BlightChests.UseChest server cycle (ChestOpenGate, cluster BlightChestState copy/Opened/ReopenCount, RollChestLoot, atomic commit + Save with rollback, PlaceItemsAround, RemoveBlocker, HideMinimapIcon, ChestAnimations.Open/PlayOpen, DropAfterOpen, BroadcastHudSnapshot); the opened chest stays in place (native 0x01bd chest update, no 0x02bd removal / 0x02bb recreation);");
            sb.AppendLine("    Legion direct opener: every unopened Box of every Encounter is eligible with NO AutoOpenRadius cutoff and NO Faction/Tier/Hoard filter (all Karui/Vaal/Eternal Empire/Maraketh/Templar chests + War Hoards), opened in place (Box copy Opened=true/SymbolIds=null, Keep, remove symbols, ChestAnimations.Open, PlaceBox loot); no object removal/recreation (native 0x01bd chest update only);");
            sb.AppendLine("    Loot: ChestAnimations.DropAfterOpen when available, else/on failure the module's area sender (Shared/ToArea) and finally direct Game.SendGroundItem to the opener; opened ids are cached only after open + client sync + loot all succeed;");
            sb.AppendLine("    Expedition chests: bound strictly from loaded 'expedition' assembly (ExpeditionEncounter instance via GameEvents closure scan, _states ConditionalWeakTable, native RollChestRewards/AwardArtifactsToPartyAsync/FactionIdFromChest/Rng/AreaLevel/Floor + ChestAnimations.Open); only Ready unopened dug chests in AutoOpenRadius, never the detonator/buried markers; opened in place via 0x01bd + native loot pipeline with no Drop/Keep and no 0x02bd;");
            sb.AppendLine("    Binding: types strictly from loaded 'abyss'/'blight'/'legion'/'expedition' assemblies; instances found via static fields/properties of the module types and by scanning ALL static GameEvents hooks with GetInvocationList + closure fields; ChestAnimations searched across loaded game/GameServer.Core/blight/legion assemblies; lazy retry on AreaGenerated/AreaTick; [Init]/[Bind] show missing(no-type|no-instance|no-method|no-click).");
            sb.AppendLine("    No TryBeginObjectWalk / WalkUpTo / ActionStarted for Abyss/Blight/Legion/Expedition; Blight and Expedition chests open within AutoOpenRadius, Legion opens every released Box of the monolith regardless of distance (all 5 Legion factions + War Hoards);");
            sb.AppendLine("    opened ids are cached only once the server open + client object sync + ground loot all succeeded; failed opens are left uncached for retry;");
            sb.AppendLine("    absent mechanics are skipped silently. Opened chests log [AutoOpen] <Mechanic> 0x<id> opened in-place at (x,y), items=N [loot list]; essence stage spam is omitted, only [AutoOpen] Essence released at (x,y) is logged.");
            sb.AppendLine();
            sb.AppendLine("STASH VACUUM SCHEME (matches cyvsterrules/Vacuum.cs):");
            sb.AppendLine("  - Ground.Within -> Ground.Take -> AccountStash.AddStacked -> Game.KeepOnGroundIfNotSaved ->");
            sb.AppendLine("    Game.SendTabChange -> Game.SendWorldRemoval.");
            sb.AppendLine("  - Gold: Game.IsGold -> Game.PickUpGold. Remainder: Ground.Add + Game.SendWorldCreate.");
            sb.AppendLine("  - No room: Ground.Restore with the original id; that stack is not retried.");
            sb.AppendLine("  - Tabs: special affinity tabs first, then general tabs [0, 1, 7]; maps go strictly to Map Tab child sub-tabs via");
            sb.AppendLine("    AccountStash.MapDestination / MapChildren / DepositTabsFor (never Normal/Quad/general tabs).");
            sb.AppendLine("  - Excluded: Blighted/Blight-ravaged/Delirious maps and skill gems (Active/Support Skill Gem, Metadata/Items/Gems/*);");
            sb.AppendLine("    vacuum is disabled in Town and Hideout areas.");
            sb.AppendLine("  - 11 affinity categories: currency, map, essence, fragment, delve, blight, delirium,");
            sb.AppendLine("    breach, ultimatum, divination card; modded/overflow currency goes to ExpandedCurrencies (tryDepositItem).");
            sb.AppendLine();
            sb.AppendLine("ACTIVE SETTINGS:");
            sb.AppendLine($"  AutoOpen.Enabled={s.AutoOpen.AutoOpenEnabled}, AutoOpen.Radius={s.AutoOpen.AutoOpenRadius}, Strongboxes={s.AutoOpen.AutoOpenStrongboxes}, Essences={s.AutoOpen.AutoOpenEssences}");
            sb.AppendLine($"  CharacterVisuals.FixedCharSize={s.CharacterVisuals.FixedCharSize}");
            sb.AppendLine($"  LootVacuum.Currency={s.LootVacuum.CurrencyVacuumEnabled} (radius {s.LootVacuum.CurrencyVacuumRadius}), Map={s.MapVacuumFilters.MapVacuumEnabled} (radius {s.MapVacuumFilters.MapVacuumRadius}, minTier={s.MapVacuumFilters.MapVacuumMinTier}, normal={s.MapVacuumFilters.VacuumNormalMaps}/{s.MapVacuumFilters.VacuumCorruptedNormalMaps}, magic={s.MapVacuumFilters.VacuumMagicMaps}/{s.MapVacuumFilters.VacuumCorruptedMagicMaps}, rare={s.MapVacuumFilters.VacuumRareMaps}/{s.MapVacuumFilters.VacuumCorruptedRareMaps}, unique={s.MapVacuumFilters.VacuumUniqueMaps}/{s.MapVacuumFilters.VacuumCorruptedUniqueMaps}, nightmare={s.MapVacuumFilters.VacuumNightmareMaps}/{s.MapVacuumFilters.VacuumCorruptedNightmareMaps}, guardian={s.MapVacuumFilters.VacuumGuardianMaps}/{s.MapVacuumFilters.VacuumCorruptedGuardianMaps})");
            sb.AppendLine($"  LootVacuum.Essence={s.LootVacuum.EssenceVacuum}, Fragment={s.LootVacuum.FragmentVacuum}, Delve={s.LootVacuum.DelveVacuum}, Blight={s.LootVacuum.BlightVacuum}, Delirium={s.LootVacuum.DeliriumVacuum}, Breach={s.LootVacuum.BreachVacuum}, Ultimatum={s.LootVacuum.UltimatumVacuum}, DivinationCard={s.LootVacuum.DivinationCardVacuum}");
            sb.AppendLine($"  LootVacuum.ModdedCurrencyToExpandedStash={s.LootVacuum.ModdedCurrencyToExpandedStash}");
            sb.AppendLine($"  HeadhunterFilter: ShroudWalker={s.HeadhunterFilter.HhNoShroudWalker}, IcePrison={s.HeadhunterFilter.HhNoIcePrison}, TemporalBubble={s.HeadhunterFilter.HhNoTemporalBubble}, Echoist={s.HeadhunterFilter.HhNoEchoist}, ManaSiphoner={s.HeadhunterFilter.HhNoManaSiphoner}, MagmaBarrier={s.HeadhunterFilter.HhNoMagmaBarrier}, Trickster={s.HeadhunterFilter.HhNoTrickster}");
            sb.AppendLine(_hhBoundLine ?? "[HH] Bound 7/7 blocked mod hashes: MonsterModShroudWalker=0x543b, MonsterModIcePrison=0x90ad, MonsterModTemporalAura=0x9b12, MonsterModEchoist=0x0831, MonsterModManaSiphonAura=0xcd0e, MonsterModMagmaBarrier=0xc75f, MonsterModTrickster=0x3a15");
            sb.AppendLine();
            sb.AppendLine("LOADED ASSEMBLIES (at guide generation):");
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies().OrderBy(a => a.GetName().Name, StringComparer.OrdinalIgnoreCase))
                sb.AppendLine($"  - {asm.GetName().Name} {asm.GetName().Version}");
            sb.AppendLine();
            sb.AppendLine("RUNTIME FILES (under the server root, resolved from context.Folder):");
            sb.AppendLine($"  - {_debugLogPath}: session log, cleared only on OnLoad; max 1000 lines (first 30 startup + last 970 events); area headers appended without clearing");
            sb.AppendLine($"  - {aiPath}: this file (rewritten at mod load)");
            sb.AppendLine();
            sb.AppendLine("TO REBUILD:");
            sb.AppendLine("  1. Open a shell in Source/ and adjust the relative references only if your folder layout differs.");
            sb.AppendLine("  2. dotnet build --no-restore -c Release (or dotnet build -c Release), offline; no NuGet packages.");
            sb.AppendLine("  3. Copy zenexile.dll, zenexile.pdb, mod.json, settings.json, README.md to Mods/Binaries/ZenExile/.");
            sb.AppendLine("  4. In the Gateway run /mod_reload ZenExile (or restart the Gateway).");
            File.WriteAllText(aiPath, sb.ToString());
        }
        catch { }
    }

    // ====================================================================================
    // Settings helpers
    // ====================================================================================

    SettingsModel Settings()
    {
        lock (_settingsLock) return _settings;
    }

    void SetSettings(SettingsModel next)
    {
        lock (_settingsLock) { _settings = next; }
        try { _mod.SaveSettings(next); }
        catch (Exception e) when (e is ArgumentException or FormatException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            _mod.Log($"ZenExile settings save failed: {e.Message}");
        }
    }

    async Task<bool> OnSettingsSyncAsync(IClientChannel channel, ReadOnlyMemory<byte> payload)
    {
        bool firstSync = !_settingsSyncLogged;
        SettingsModel before = Settings();
        bool handled = await ZenExileServerSync.HandleSyncAsync(
            _mod,
            channel,
            payload,
            Settings,
            ApplyLiveSettings).ConfigureAwait(false);
        if (handled)
        {
            SettingsModel applied = Settings();
            if (firstSync || !Equals(before, applied))
            {
                _settingsSyncLogged = true;
                var l = applied.LootVacuum;
                var m = applied.MapVacuumFilters;
                var a = applied.AutoOpen;
                var cv = applied.CharacterVisuals;
                var h = applied.HeadhunterFilter;
                DebugLog(FormattableString.Invariant(
                    $"[INFO] SettingsSynced: Cur={l.CurrencyVacuumEnabled},Map={m.MapVacuumEnabled},Div={l.DivinationCardVacuum},Ess={l.EssenceVacuum},Frag={l.FragmentVacuum},Exp={l.ModdedCurrencyToExpandedStash},Delve={l.DelveVacuum},Blight={l.BlightVacuum},Delirium={l.DeliriumVacuum},Breach={l.BreachVacuum},Ult={l.UltimatumVacuum},HeistC={m.VacuumHeistContracts},HeistB={m.VacuumHeistBlueprints},ExpLog={m.VacuumExpeditionLogbooks},DwChart={m.VacuumDeepwaterCharts},AutoOpen={a.AutoOpenEnabled},Strongboxes={a.AutoOpenStrongboxes},Essences={a.AutoOpenEssences},FixedSize={cv.FixedCharSize},MapN={m.VacuumNormalMaps},MapCorN={m.VacuumCorruptedNormalMaps},MapM={m.VacuumMagicMaps},MapCorM={m.VacuumCorruptedMagicMaps},MapR={m.VacuumRareMaps},MapCorR={m.VacuumCorruptedRareMaps},MapU={m.VacuumUniqueMaps},MapCorU={m.VacuumCorruptedUniqueMaps},MapNgt={m.VacuumNightmareMaps},MapCorNgt={m.VacuumCorruptedNightmareMaps},MapG={m.VacuumGuardianMaps},MapCorG={m.VacuumCorruptedGuardianMaps},HH_Shroud={h.HhNoShroudWalker},HH_Ice={h.HhNoIcePrison},HH_Bubble={h.HhNoTemporalBubble},HH_Echoist={h.HhNoEchoist},HH_Mana={h.HhNoManaSiphoner},HH_Magma={h.HhNoMagmaBarrier},HH_Trickster={h.HhNoTrickster},CurRad={l.CurrencyVacuumRadius},MapRad={m.MapVacuumRadius},MinTier={m.MapVacuumMinTier},FreeInvSlots={CountFreeInvSlots(_lastPlayer)}"));
            }
        }
        return handled;
    }

    SettingsModel ApplyLiveSettings(SettingsModel next)
    {
        lock (_settingsLock) { _settings = next; }
        try { _mod.SaveSettings(next); }
        catch (Exception e) when (e is ArgumentException or FormatException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            _mod.Log($"ZenExile settings save failed: {e.Message}");
        }
        return next;
    }

    // ====================================================================================
    // Stats hook: fixed character size only (Headhunter mods are stripped from StolenMods)
    // ====================================================================================

    void OnStats(StatSheet sheet)
    {
        if (_disposed || _inOnStats) return;
        _inOnStats = true;
        try { ApplyStats(sheet); }
        finally { _inOnStats = false; }
    }

    void ApplyStats(StatSheet sheet)
    {
        var s = Settings();
        var player = sheet.Player;
        if (player is null || player.Closed || player.LeavingArea) return;
        if (!s.CharacterVisuals.FixedCharSize) return;

        // Zero the ActorScale limit so the final projection never clamps to the +100 default.
        // The net scale itself (base/capped/permyriad/final) is zeroed AFTER the ActorScale stat
        // step in InstallFixedCharSizeHook, which covers items, shrines, buffs and Headhunter
        // without ever calling Game.CharacterPlayerStats or touching aura/AoE radius stats.
        sheet.Add(Stat.ActorScalePlusPctLimit, -100);

        // Headhunter safety net: cancel stolen scale mods from StolenMods via reflection
        // (redundant with the step wrapper, kept as a second line of defence).
        ResolveHhReflection();
        var stolen = player.StolenMods;
        if (_stolenStacksField?.GetValue(stolen) is not null
            && _stolenLockField?.GetValue(stolen) is Lock gate)
        {
            lock (gate)
            {
                var statsDict = GetStolenStats(stolen);
                if (statsDict is not null)
                {
                    if (statsDict.TryGetValue(Stat.BaseActorScalePlusPct, out int hsBase) && hsBase != 0)
                        sheet.Add(Stat.BaseActorScalePlusPct, -hsBase);
                    if (statsDict.TryGetValue(Stat.ActorScalePlusPct, out int hsScale) && hsScale != 0)
                        sheet.Add(Stat.ActorScalePlusPct, -hsScale);
                    if (statsDict.TryGetValue(Stat.CappedActorScalePlusPct, out int hsCap) && hsCap != 0)
                        sheet.Add(Stat.CappedActorScalePlusPct, -hsCap);
                }
            }
        }
    }

    // ====================================================================================
    // Fixed character size: wrap the ActorScale stat step (Game.PlayerSteps index 29) so the
    // final scale is zeroed AFTER projection. This is the reliable fix (mirrors fixed-char-size.dll);
    // sheet.Added totals are always empty for item/shrine/buff scale, so reading them is useless.
    // ====================================================================================

    const int ActorScaleStepIndex = 29; // PlayerStatStep.ActorScale

    void InstallFixedCharSizeHook()
    {
        try
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            foreach (var field in typeof(Game).GetFields(flags))
            {
                if (field.GetValue(null) is not Array steps || steps.Length <= ActorScaleStepIndex) continue;
                var elem = field.FieldType.GetElementType();
                if (elem is null || !elem.IsGenericType || elem.GetGenericTypeDefinition() != typeof(Action<,,>)) continue;
                var args = elem.GetGenericArguments();
                if (args.Length != 3 || !args[1].Name.Contains("StatMap", StringComparison.OrdinalIgnoreCase)) continue;
                if (steps.GetValue(ActorScaleStepIndex) is not Delegate orig) continue;

                                var wrap = typeof(ZenExileMod).GetMethod(nameof(WrapScaleStep), BindingFlags.Static | BindingFlags.NonPublic)!
                    .MakeGenericMethod(args[0], args[1], args[2]);
                Func<bool> enabled = () => Settings().CharacterVisuals.FixedCharSize;
                steps.SetValue((Delegate)wrap.Invoke(null, new object[] { orig, enabled })!, ActorScaleStepIndex);
                _mod.Log("ZenExile FixedCharSize: wrapped Game.PlayerSteps[ActorScale] to zero final scale.");
                return;
            }
            _mod.Log("ZenExile FixedCharSize: Game.PlayerSteps ActorScale step not found.");
        }
        catch (Exception e)
        {
            _mod.Log($"ZenExile FixedCharSize: hook install failed: {e.Message}");
        }
    }

        static Action<TPlayer, TStats, TOutputs> WrapScaleStep<TPlayer, TStats, TOutputs>(
        Action<TPlayer, TStats, TOutputs> orig, Func<bool> enabled)
        where TPlayer : class where TStats : class where TOutputs : class
    {
        return (player, stats, outputs) =>
        {
            orig(player, stats, outputs);
            if (!enabled()) return;
            if (stats is IDictionary<uint, int> map)
            {
                map[Stat.BaseActorScalePlusPct] = 0;                       // 720  base_actor_scale_+%
                map[Stat.CappedActorScalePlusPct] = 0;                     // 1974 capped_actor_scale_+%
                map[Stat.MetamorphosisBossActorScalePlusPctPermyriad] = 0; // 10778 permyriad
                map[Stat.ActorScalePlusPct] = 0;                           // 1973 actor_scale_+% (final)
            }
        };
    }

    // ====================================================================================
    // Area tick: proximity auto-open + HH safety net + vacuum
    // ====================================================================================

    async Task OnAreaTick(Player player, double seconds)
    {
        if (Interlocked.CompareExchange(ref _areaTickInFlight, 1, 0) != 0) return;
        try { await OnAreaTickCore(player, seconds); }
        finally { Interlocked.Exchange(ref _areaTickInFlight, 0); }
    }

    async Task OnAreaTickCore(Player player, double seconds)
    {
        if (_disposed || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0
            || !player.Connection.PlayerSent || !Game.CurrentGameRules)
        {
            _states.GetOrCreateValue(player).PerfLastTickEndTs = 0;
            return;
        }

        long perfStart = System.Diagnostics.Stopwatch.GetTimestamp();
        var state = _states.GetOrCreateValue(player);
        _lastPlayer = player;
        long tickGapTicks = state.PerfLastTickEndTs > 0 ? perfStart - state.PerfLastTickEndTs : 0;
        state.PerfTickTicks = 0;
        state.PerfAutoOpenTicks = 0;
        var s = Settings();
        double now = Game.AreaTime(player);
        BindBlockedHhHashes(player);

        // Reset per-zone state when entering a new area or instance.
        var areaId = player.Layout?.Id ?? "";
        var instance = player.Instance;
        bool newArea = state.LastAreaId != areaId || !ReferenceEquals(state.AreaInstance, instance);
        if (newArea)
        {
            EmitAreaSummary(player, state, state.LastAreaId);
            tickGapTicks = 0;
            state.LastAreaId = areaId;
            state.AreaInstance = instance;
            state.DebugDedup.Clear();
            state.VacuumSkipDedup.Clear();
            state.AreaPicked = 0;
            state.AreaLockers = 0;
            state.AreaSkippedFull = 0;
            state.AreaOpenedReported = 0;
            state.FixedCharSizeLogged = false;
            state.AutoOpenRefreshNext = 0;
            state.AutoOpenActionNext = 0;
            state.ChestsOpenNext = 0;
            state.StrongboxActionNext = 0;
            state.EssenceActionNext = 0;
            state.NativeChestsLogged = false;
            state.MapObjectsLogged = false;
            state.MapObjectsLogAt = now + 1.5;
            state.HandledGroundIds.Clear();
            state.VacuumStashedLogged.Clear();
            state.AutoOpenRetryAt.Clear();
            state.AutoOpenInFlight.Clear();
            state.AutoOpenCandidates.Clear();
            state.OpenedObjects.Clear();
            ResetDebugLogForArea(areaId);
            ResolveMechanicAutoOpen();
            LogMechanicBinding();
        }

        int autoRadius = Math.Clamp(s.AutoOpen.AutoOpenRadius, 5, 200);
        long perfAutoOpenStart = System.Diagnostics.Stopwatch.GetTimestamp();

        // --- Mechanic chests (Abyss trove, Blight, Legion, Expedition): 0.20 s tick, strictly before RunChestsOpened ---
        // Must run before the 0.85 s RunChestsOpened block: RunChestsOpened fans out to GameEvents.ChestsOpened,
        // whose native AbyssEncounter.OpenNear lacks the 0x1bd click packet and would leave the trove's stub on clients.
        if (s.AutoOpen.AutoOpenEnabled && now - state.AutoOpenActionNext >= 0.12)
        {
            state.AutoOpenActionNext = now + 0.12;
            try { await ProcessMechanicChestsAutoOpen(player, state, autoRadius, now); }
            catch (Exception e)
            {
                _mod.Log($"ZenExile mechanic auto-open error: {e.Message}");
                DebugLog($"[AutoOpen] mechanic error: {e}");
            }
            // Doors share the 0.20 s tick so a fast-moving character never meets a closed door.
            try { await ProcessCampaignDoorsAutoOpen(player, state, autoRadius, now); }
            catch (Exception e) { DebugLog($"[AutoOpen] campaign door error: {e.GetBaseException().Message}"); }
            try { await ProcessEntityDoorsAutoOpen(player, state, autoRadius, now); }
            catch (Exception e) { DebugLog($"[AutoOpen] entity door error: {e.GetBaseException().Message}"); }
            if (_disposed || player.Closed || player.LeavingArea) return;
        }

        // --- Native chests/breakables: 0.85 s tick (full blacklist preserved; doors now run on the 0.20 s tick above) ---
        if (s.AutoOpen.AutoOpenEnabled && now - state.ChestsOpenNext >= 0.15)
        {
            state.ChestsOpenNext = now + 0.15;
            try
            {
                var at = player.Walk.Position(now);
                await GameEvents.RunChestsOpened(player, (at.X, at.Y), autoRadius);
                await GameEvents.RunBreakablesHit(player, (at.X, at.Y), autoRadius);
                state.NativeChestsLogged = true;
            }
            catch (Exception e)
            {
                _mod.Log($"ZenExile native auto-open error: {e.Message}");
                DebugLog($"ZenExile native auto-open error: {e}");
            }
        }

        // --- Strongboxes: native MapStrongboxes.OpenNear, 0.20 s tick, only if an unopened box is in radius ---
        if (s.AutoOpen.AutoOpenEnabled && s.AutoOpen.AutoOpenStrongboxes && now - state.StrongboxActionNext >= 0.12)
        {
            state.StrongboxActionNext = now + 0.12;
            try { await ProcessStrongboxesTick(player, state, autoRadius, now); }
            catch (Exception e)
            {
                _mod.Log($"ZenExile strongbox auto-open error: {e.Message}");
                DebugLog($"ZenExile strongbox auto-open error: {e}");
            }
        }

        // --- Essence monoliths: 0.10 s tick, native record clone, full radius (no teleports) ---
        if (s.AutoOpen.AutoOpenEnabled && s.AutoOpen.AutoOpenEssences && now - state.EssenceActionNext >= 0.10)
        {
            state.EssenceActionNext = now + 0.10;
            try
            {
                await ProcessEssenceMonolithsTick(player, autoRadius, now);
            }
            catch (Exception e)
            {
                _mod.Log($"ZenExile essence auto-open error: {e.Message}");
                DebugLog($"ZenExile essence auto-open error: {e}");
            }
        }

        // --- Proximity auto-open: refresh candidates dynamically (objects may spawn after AreaGenerated) ---
        if (s.AutoOpen.AutoOpenEnabled || s.AutoOpen.AutoOpenStrongboxes || s.AutoOpen.AutoOpenEssences)
        {
            if (now - state.AutoOpenRefreshNext >= AutoOpenRefreshEvery)
            {
                state.AutoOpenRefreshNext = now + AutoOpenRefreshEvery;
                RefreshAutoOpenCandidates(player, state);
            }
        }
        state.PerfAutoOpenTicks = System.Diagnostics.Stopwatch.GetTimestamp() - perfAutoOpenStart;

        // --- One-shot per-area object summary ~1.5 s after entering ---
        if (!state.MapObjectsLogged && state.MapObjectsLogAt > 0 && now >= state.MapObjectsLogAt)
        {
            state.MapObjectsLogged = true;
            var cs = state.AutoOpenCandidates;
            DebugLog($"[MapObjects] chests={cs.Count(c => c.Category == "chest")}, doors={cs.Count(c => c.Category is "door" or "entitydoor")}, strongboxes={cs.Count(c => c.Category == "strongbox")}, monoliths={cs.Count(c => c.Category == "essence")}");
        }

        // --- Headhunter safety net: clean blocked StolenMods hashes every 0.25s ---
        if (s.HeadhunterFilter.HhNoShroudWalker || s.HeadhunterFilter.HhNoIcePrison
            || s.HeadhunterFilter.HhNoTemporalBubble || s.HeadhunterFilter.HhNoEchoist
            || s.HeadhunterFilter.HhNoManaSiphoner || s.HeadhunterFilter.HhNoMagmaBarrier
            || s.HeadhunterFilter.HhNoTrickster)
        {
            if (seconds - state.HhSafetyNextTick >= 0.25)
            {
                state.HhSafetyNextTick = seconds + 0.25;
                try { StripBlockedHhMods(player, s); }
                catch (Exception e) { _mod.Log($"ZenExile HH safety net error: {e.Message}"); }
            }
        }
        long perfTotalTicks = System.Diagnostics.Stopwatch.GetTimestamp() - perfStart;
        state.PerfTickTicks = perfTotalTicks;
        state.PerfTickGapTicks = tickGapTicks;
        long vacTotalTicks = state.PerfScanTicks + state.PerfVacuumTicks;
        LogPerfSpike(state, Math.Max(perfTotalTicks, vacTotalTicks));
        state.PerfLastTickEndTs = System.Diagnostics.Stopwatch.GetTimestamp();
        state.PerfScanTicks = 0;
        state.PerfVacuumTicks = 0;
        state.PerfCollectTicks = 0;
        state.PerfFilterTicks = 0;
        state.PerfPickupTicks = 0;
        state.PerfStashTicks = 0;
        state.PerfRemoveTicks = 0;
        state.PerfNetCalls = 0;
        state.PerfGround = 0;
        state.PerfPicked = 0;
        state.PerfSkipped = 0;
    }

    // ====================================================================================
    // Headhunter safety net: strip blocked mods from StolenMods every 0.25s
    // ====================================================================================

    static IEnumerable<object> EnumerateCatalogRows(object catalog)
    {
        var rows = new List<object>();
        void AddValue(object? value)
        {
            if (value is null || value is string || ReferenceEquals(value, catalog)) return;
            if (value is IDictionary dict)
            {
                foreach (DictionaryEntry entry in dict)
                    if (entry.Value is not null and not string) rows.Add(entry.Value);
                return;
            }
            if (value is IEnumerable seq)
                foreach (var item in seq)
                    if (item is not null and not string) rows.Add(item);
        }
        if (catalog is IEnumerable catalogRows)
        {
            foreach (var item in catalogRows)
                if (item is not null and not string) rows.Add(item);
            return rows;
        }
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        foreach (var member in catalog.GetType().GetMembers(flags))
        {
            try
            {
                if (member is PropertyInfo prop && prop.GetIndexParameters().Length == 0)
                    AddValue(prop.GetValue(catalog));
                else if (member is FieldInfo field)
                    AddValue(field.GetValue(catalog));
            }
            catch { }
        }
        return rows;
    }

    static IEnumerable<(string Id, ushort Hash, string Domain)> EnumerateModRows(object catalog)
    {
        var seen = new HashSet<ushort>();
        foreach (var row in EnumerateCatalogRows(catalog))
        {
            string id = Convert.ToString(GetMemberValue(row, "Id"), CultureInfo.InvariantCulture) ?? "";
            if (id.Length == 0) continue;
            ushort hash = 0;
            try { hash = Convert.ToUInt16(GetMemberValue(row, "Hash") ?? 0, CultureInfo.InvariantCulture); }
            catch { }
            if (hash == 0 || !seen.Add(hash)) continue;
            string domain = Convert.ToString(GetMemberValue(row, "Domain"), CultureInfo.InvariantCulture) ?? "";
            yield return (id, hash, domain);
        }
    }

    void BindBlockedHhHashes(Player player)
    {
        if (_hhHashesBound) return;
        try
        {
            var catalog = Game.ItemsFor(player).Mods;
            var bound = new List<string>();
            foreach (var modId in BlockedHhModHashes.Keys.ToArray())
                BlockedHhModHashes[modId].Clear();

            foreach (var modId in BlockedHhModHashes.Keys.ToArray())
            {
                if (catalog.ById(modId) is { } row && row.Hash != 0)
                    BlockedHhModHashes[modId].Add(row.Hash);
            }

            var missing = BlockedHhModHashes
                .Where(kv => kv.Value.Count == 0 && BlockedHhModAliases.ContainsKey(kv.Key))
                .Select(kv => kv.Key)
                .ToArray();
            if (missing.Length > 0)
            {
                foreach (var (rowId, hash, domain) in EnumerateModRows(catalog))
                {
                    bool monster = rowId.StartsWith("MonsterMod", StringComparison.OrdinalIgnoreCase)
                        || domain.Contains("Monster", StringComparison.OrdinalIgnoreCase);
                    if (!monster) continue;
                    foreach (var modId in missing)
                    {
                        if (BlockedHhModAliases[modId].Any(k => rowId.Contains(k, StringComparison.OrdinalIgnoreCase))
                            && !BlockedHhModHashes[modId].Contains(hash))
                            BlockedHhModHashes[modId].Add(hash);
                    }
                }
            }

            foreach (var (modId, hashes) in BlockedHhModHashes)
            {
                if (hashes.Count > 0)
                    bound.Add($"{modId}=0x{hashes[0]:x4}" + (hashes.Count > 1 ? $"(+{hashes.Count - 1})" : ""));
            }
            _hhHashesBound = true;
            _hhBoundLine = $"[HH] Bound {bound.Count}/7 blocked mod hashes: {(bound.Count > 0 ? string.Join(", ", bound) : "none")}";
            DebugLog(_hhBoundLine);
            _mod.Log($"ZenExile {_hhBoundLine}");
            UpdateGuideHhLine(_hhBoundLine);
        }
        catch (Exception e)
        {
            _hhHashesBound = true;
            _hhBoundLine = "[HH] Bound 0/7 blocked mod hashes: catalog unavailable";
            DebugLog(_hhBoundLine);
            _mod.Log($"ZenExile HH bind error: {e.Message}");
            UpdateGuideHhLine(_hhBoundLine);
        }
    }

    void StripBlockedHhMods(Player player, SettingsModel s)
    {
        BindBlockedHhHashes(player);
        ResolveHhReflection();

        var blockedHashes = new Dictionary<ushort, string>();
        foreach (var (modId, hashes) in BlockedHhModHashes)
        {
            bool include = modId switch
            {
                "MonsterModShroudWalker" => s.HeadhunterFilter.HhNoShroudWalker,
                "MonsterModIcePrison" => s.HeadhunterFilter.HhNoIcePrison,
                "MonsterModTemporalAura" => s.HeadhunterFilter.HhNoTemporalBubble,
                "MonsterModEchoist" => s.HeadhunterFilter.HhNoEchoist,
                "MonsterModManaSiphonAura" => s.HeadhunterFilter.HhNoManaSiphoner,
                "MonsterModMagmaBarrier" => s.HeadhunterFilter.HhNoMagmaBarrier,
                "MonsterModTrickster" => s.HeadhunterFilter.HhNoTrickster,
                _ => false
            };
            if (!include) continue;
            foreach (var hash in hashes)
                if (hash != 0) blockedHashes[hash] = modId;
        }
        if (blockedHashes.Count == 0) return;

        var stolen = player.StolenMods;
        if (_stolenStacksField?.GetValue(stolen) is not System.Collections.IDictionary stacks
            || _stolenLockField?.GetValue(stolen) is not Lock gate)
            return;

        var removed = new List<(string ModId, ushort Hash)>();
        lock (gate)
        {
            foreach (var (hash, modId) in blockedHashes)
            {
                if (stacks.Contains(hash))
                {
                    stacks.Remove(hash);
                    removed.Add((modId, hash));
                }
            }
        }
        if (removed.Count > 0)
        {
            _stolenChangedField?.SetValue(stolen, true);
            player.MarkStatsDirty(StatInput.Items);
            foreach (var (modId, hash) in removed)
                DebugLog($"[HH] Stripped {modId} (0x{hash:x4})");
        }
    }

    // ====================================================================================
    // StoreRef helper — wraps a static Store<InstanceState, TArea> field so we can call TryGetValue
    // ====================================================================================

    static readonly Dictionary<string, StoreRef?> _storeRefs = new(StringComparer.Ordinal);

    // Cached reflection accessors for the server's per-area object collections:
    // CampaignChests.Areas, CampaignDoors.Areas, MapStrongboxes.Areas, MapEssences.Areas
    // Each static class exposes a static field "Areas" of a Store<InstanceState, Area>
    // with TryGetValue(instance, out area).
    sealed class StoreRef
    {
        public readonly object Store;
        public readonly MethodInfo TryGet;
        public StoreRef(object store, MethodInfo tryGet) { Store = store; TryGet = tryGet; }
        public object? GetArea(object instanceState)
        {
            var args = new object?[] { instanceState, null };
            bool found = (bool)TryGet.Invoke(Store, args)!;
            return found ? args[1] : null;
        }
    }

    static Type? FindTypeByName(string name)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type? t = null;
            try { t = asm.GetType(name); } catch { }
            if (t is null)
            {
                try { t = asm.GetTypes().FirstOrDefault(x => x.Name == name); } catch { }
            }
            if (t is not null) return t;
        }
        return null;
    }

    static StoreRef? ResolveStore(Type? ownerType)
    {
        if (ownerType is null) return null;
        var areasField = ownerType.GetField("Areas", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        if (areasField is null) return null;
        var store = areasField.GetValue(null);
        if (store is null) return null;
        var method = store.GetType().GetMethods()
            .FirstOrDefault(m => m.Name == "TryGetValue" && m.GetParameters().Length == 2
                && m.GetParameters()[1].ParameterType.IsByRef);
        if (method is null) return null;
        return new StoreRef(store, method);
    }

    static void ResolveCampaignDoorApi()
    {
        if (_campaignDoorOpenLocked is not null && _campaignDoorSupported is not null) return;
        try
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            _campaignDoorOpenLocked ??= typeof(CampaignDoors).GetMethod("OpenDoorLocked", flags);
            _campaignDoorSupported ??= typeof(CampaignDoors).GetField("Supported", flags)?.GetValue(null) as System.Collections.IDictionary;
        }
        catch { }
    }

    static void ResolveObjectStores()
    {
        if (_chestsStore != null && _doorsStore != null && _strongboxesStore != null && _essencesStore != null)
            return;
        try
        {
            _chestsStore = ResolveStore(FindTypeByName("CampaignChests"));
            _doorsStore = ResolveStore(typeof(CampaignDoors));
            ResolveCampaignDoorApi();
            _strongboxesStore = ResolveStore(FindTypeByName("MapStrongboxes"));
            _essencesStore = ResolveStore(FindTypeByName("MapEssences"));
        }
        catch { }
    }
    // ====================================================================================
    // Proximity-based Auto-Open (doors, chests, strongboxes, essences)
    // ====================================================================================

    const double AutoOpenRefreshEvery = 0.12;

    Task OnAreaGeneratedCacheObjects(Player player)
    {
        var auto = Settings();
        if (!auto.AutoOpen.AutoOpenEnabled && !auto.AutoOpen.AutoOpenStrongboxes && !auto.AutoOpen.AutoOpenEssences) return Task.CompletedTask;
        if (_disposed) return Task.CompletedTask;
        var state = _states.GetOrCreateValue(player);
        _lastPlayer = player;
        var areaId = player.Layout?.Id ?? "";
        if (!string.IsNullOrEmpty(state.LastAreaId) && !string.Equals(state.LastAreaId, areaId, StringComparison.Ordinal))
            EmitAreaSummary(player, state, state.LastAreaId);
        state.LastAreaId = areaId;
        state.AutoOpenAreaId = areaId;
        state.AreaInstance = player.Instance;
        state.AutoOpenCandidates.Clear();
        state.OpenedObjects.Clear();
        state.AutoOpenRetryAt.Clear();
        state.AutoOpenInFlight.Clear();
        state.HandledGroundIds.Clear();
        state.VacuumStashedLogged.Clear();
        state.VacuumSkipDedup.Clear();
        state.AreaPicked = 0;
        state.AreaLockers = 0;
        state.AreaSkippedFull = 0;
        state.AreaOpenedReported = 0;
        state.AutoOpenLogged = false;
        state.NativeChestsLogged = false;
        state.MapObjectsLogged = false;
        state.MapObjectsLogAt = Game.AreaTime(player) + 1.5;
        state.ChestsOpenNext = 0;
        state.StrongboxActionNext = 0;
        state.AutoOpenRefreshNext = 0;
        state.AutoOpenActionNext = 0;
        state.EssenceActionNext = 0;
        BindBlockedHhHashes(player);
        ResetDebugLogForArea(areaId);
        ResolveMechanicAutoOpen();
        LogMechanicBinding();
        RefreshAutoOpenCandidates(player, state);
        return Task.CompletedTask;
    }

    /// <summary>Collects and caches auto-openable objects (chests, doors, strongboxes, essence
    /// monoliths) from the server's per-area collections. Called on AreaGenerated and re-run on
    /// every AreaTick so objects spawned during map exploration are detected.</summary>
    void RefreshAutoOpenCandidates(Player player, PlayerState state)
    {
        try
        {
            // Resolve server collections on first use
            ResolveObjectStores();

            var instance = player.Instance;
            if (instance == null) return;

            var areaId = player.Layout?.Id ?? "";
            if (state.AutoOpenAreaId != areaId)
            {
                state.AutoOpenAreaId = areaId;
                state.OpenedObjects.Clear();
                state.AutoOpenRetryAt.Clear();
                state.AutoOpenInFlight.Clear();
                state.AutoOpenLogged = false;
            }

            // Collect all candidate objects from the server's per-area collections.
            // Early distance culling and OpenedObjects caching avoid component reads for far/opened objects.
            var candidates = new List<AutoOpenCandidate>();
            var pos = player.Walk.Position(Game.AreaTime(player));
            int radius = Math.Clamp(Settings().AutoOpen.AutoOpenRadius, 5, 200);
            int radiusSq = radius * radius;

            CollectAreaObjects(_chestsStore, instance, "Chests", "chest", candidates, pos.X, pos.Y, radiusSq, state.OpenedObjects);
            CollectAreaObjects(_doorsStore, instance, "Doors", "door", candidates, pos.X, pos.Y, radiusSq, state.OpenedObjects);
            CollectAreaObjects(_strongboxesStore, instance, "Boxes", "strongbox", candidates, pos.X, pos.Y, radiusSq, state.OpenedObjects);
            CollectAreaObjects(_essencesStore, instance, "Monoliths", "essence", candidates, pos.X, pos.Y, radiusSq, state.OpenedObjects);
            CollectEntityDoorCandidates(player, candidates, pos.X, pos.Y, radiusSq, state.OpenedObjects);

            state.AutoOpenCandidates.Clear();
            state.AutoOpenCandidates.AddRange(candidates);
            // Per-map object counts are logged once as [MapObjects] ~1.5 s after area entry from OnAreaTick.
        }
        catch (Exception e)
        {
            _mod.Log($"ZenExile auto-open error: {e.Message}");
            DebugLog($"ZenExile auto-open error: {e}");
        }
    }

    /// <summary>Opens collected strongboxes and essence monoliths within their close radius.
    /// Calls the server's direct area handlers under area.Gate instead of Use so the character
    /// never starts an object walk-up and never gets pulled toward the object.</summary>
    async Task ProcessAutoOpen(Player player, PlayerState state, SettingsModel s, double now)
    {
        if (_disposed || player.Closed || player.LeavingArea) return;
        if (state.AutoOpenCandidates.Count == 0) return;
        if (!(s.AutoOpen.AutoOpenEnabled || s.AutoOpen.AutoOpenStrongboxes || s.AutoOpen.AutoOpenEssences)) return;

        var pos = player.Walk.Position(now);
        double radius = Math.Clamp(s.AutoOpen.AutoOpenRadius, 5, 200);
        double strongboxRadius = Math.Min(radius, 14.0);
        double essenceRadius = Math.Min(radius, 16.0);

        List<AutoOpenCandidate>? batch = null;
        foreach (var c in state.AutoOpenCandidates)
        {
            // Ordinary chests/doors are opened natively via GameEvents.RunChestsOpened.
            if (c.Category is not ("strongbox" or "essence")) continue;
            if (state.OpenedObjects.Contains(c.Id) || state.AutoOpenInFlight.Contains(c.Id)) continue;
            bool enabled = c.Category switch
            {
                "strongbox" => s.AutoOpen.AutoOpenStrongboxes,
                "essence" => s.AutoOpen.AutoOpenEssences,
                _ => false
            };
            if (!enabled) continue;
            if (state.AutoOpenRetryAt.TryGetValue(c.Id, out double nextAt) && now < nextAt) continue;
            double nearRadius = c.Category == "strongbox" ? strongboxRadius : essenceRadius;
            double dx = c.X - pos.X, dy = c.Y - pos.Y;
            if (dx * dx + dy * dy > nearRadius * nearRadius) continue;
            if (IsIgnoredObject(c.MetadataPath)) continue;
            if (IsAutoOpenTerminal(c.Category, c.Source))
            {
                state.OpenedObjects.Add(c.Id);
                continue;
            }
            (batch ??= []).Add(c);
        }
        if (batch is null) return;

        foreach (var c in batch)
        {
            if (_disposed || player.Closed || player.LeavingArea) return;
            if (state.OpenedObjects.Contains(c.Id) || !state.AutoOpenInFlight.Add(c.Id)) continue;
            state.AutoOpenRetryAt[c.Id] = now + 0.20;
            bool terminal = false;
            try
            {
                terminal = c.Category == "strongbox"
                    ? await OpenStrongboxDirect(player, c, c.Source)
                    : await ProcessEssenceDirect(player, c, c.Source);
            }
            catch (Exception e)
            {
                _mod.Log($"ZenExile direct {c.Category} open error: {e.Message}");
                DebugLog($"ZenExile direct {c.Category} open error: {e}");
            }
            finally { state.AutoOpenInFlight.Remove(c.Id); }
            if (terminal)
                state.OpenedObjects.Add(c.Id);
        }
    }

    static MethodInfo? ResolveEssenceEnsureMethod()
    {
        if (_essenceEnsureResolved) return _essenceEnsureMethod;
        _essenceEnsureResolved = true;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        string[] names = ["EnsureAreaAsync", "EnsureArea", "GetOrCreateAreaAsync", "GetOrCreateArea", "EnterAsync", "Enter"];
        try
        {
            foreach (var name in names)
            {
                var m = typeof(MapEssences).GetMethods(flags)
                    .FirstOrDefault(x => x.Name == name && x.GetParameters().Length == 1);
                if (m is not null) { _essenceEnsureMethod = m; break; }
            }
        }
        catch { }
        return _essenceEnsureMethod;
    }

    /// <summary>Fast 0.10 s essence tick: processes at most one monolith action per tick
    /// (~100 ms spacing). Works on the native Monolith record via cloning and writing the
    /// updated copy back into area.Monoliths[index].</summary>
    async Task ProcessEssenceMonolithsTick(Player player, int radius, double now)
    {
        if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        ResolveAreaActionMethods();
        if (_essencesStore is null)
        {
            _essencesStore = ResolveStore(FindTypeByName("MapEssences"));
            if (_essencesStore is null) return;
        }
        object? area = _essencesStore.GetArea(player.Instance);
        if (area is null)
        {
            var ensure = ResolveEssenceEnsureMethod();
            if (ensure is not null)
            {
                object arg = ensure.GetParameters()[0].ParameterType == typeof(Player)
                    ? player
                    : player.Instance;
                await InvokeStaticAction(ensure, $"MapEssences.{ensure.Name}", arg);
                area = _essencesStore.GetArea(player.Instance);
            }
        }
        if (area is null) return;
        if (GetMemberValue(area, "Monoliths") is not IList monoliths) return;

        var pos = player.Walk.Position(now);
        double r2 = (double)radius * radius;
        for (int index = 0; index < monoliths.Count; index++)
        {
            object? cur = monoliths[index];
            if (cur is null) continue;
            int stage = GetIntMember(cur, "Stage");
            if (stage >= 4) continue;
            double dx = GetIntMember(cur, "X") - pos.X;
            double dy = GetIntMember(cur, "Y") - pos.Y;
            if (dx * dx + dy * dy > r2) continue;
            await ProcessEssenceMonolithAt(player, area, monoliths, index);
            return; // one monolith action per 0.25 s tick (~220-250 ms spacing)
        }
    }

    async Task ProcessEssenceMonolithAt(Player player, object area, IList monoliths, int index)
    {
        if (GetMemberValue(area, "Gate") is not SemaphoreSlim gate) return;
        await gate.WaitAsync();
        try
        {
            if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
            if (index < 0 || index >= monoliths.Count) return;
            object? cur = monoliths[index];
            if (cur is null) return;
            int stage = GetIntMember(cur, "Stage");
            if (stage >= 4) return;
            int ex = GetIntMember(cur, "X");
            int ey = GetIntMember(cur, "Y");
            if (stage < 3)
            {
                object? updated = CloneRecord(cur);
                if (updated is null || !SetRecordMember(updated, "Stage", (byte)(stage + 1)))
                {
                    DebugLog($"[AutoOpen] Essence stage {stage}/3 -> CloneFailed at ({ex},{ey})");
                    return;
                }
                monoliths[index] = updated;
                await InvokeStaticAction(_essenceKeepMethod, "MapEssences.Keep", player, area);
                Type? memberType = _essencePresentMethod?.GetParameters().FirstOrDefault()?.ParameterType;
                foreach (var member in AreaMembersFor(area, memberType))
                    await InvokeStaticAction(_essencePresentMethod, "MapEssences.Present", member, updated, true);
            }
            else
            {
                bool boss = GetBoolMember(cur, "Boss");
                string action = boss ? "ReleaseBoss" : "Release";
                bool released = await InvokeStaticAction(
                    boss ? _essenceReleaseBossMethod : _essenceReleaseMethod,
                    boss ? "MapEssences.ReleaseBoss" : "MapEssences.Release",
                    player, area, cur);
                if (released)
                    DebugLog($"[AutoOpen] Essence released at ({ex},{ey})");
            }
        }
        finally { gate.Release(); }
    }

    /// <summary>0.20 s strongbox tick: native MapStrongboxes.OpenNear only when an unopened box is in radius.</summary>
    async Task ProcessStrongboxesTick(Player player, PlayerState state, int radius, double now)
    {
        if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        ResolveAreaActionMethods();
        if (_strongboxesStore is null) _strongboxesStore = ResolveStore(FindTypeByName("MapStrongboxes"));
        if (_strongboxesStore is null || _strongboxOpenNearMethod is null) return;
        object? area = _strongboxesStore.GetArea(player.Instance);
        if (area is null || GetMemberValue(area, "Boxes") is not IEnumerable boxes) return;
        var pos = player.Walk.Position(now);
        double r2 = (double)radius * radius;
        var near = new Dictionary<uint, (int X, int Y)>();
        foreach (var box in boxes)
        {
            if (box is null || GetIntMember(box, "Phase") != 0) continue;
            int x = GetIntMember(box, "X"), y = GetIntMember(box, "Y");
            double dx = x - pos.X, dy = y - pos.Y;
            if (dx * dx + dy * dy > r2) continue;
            uint id = 0;
            try { id = Convert.ToUInt32(GetMemberValue(box, "Id") ?? 0u, CultureInfo.InvariantCulture); } catch { }
            if (!state.OpenedObjects.Contains(id)) near[id] = (x, y);
        }
        if (near.Count == 0) return;
        object posArg = (pos.X, pos.Y);
        await InvokeStaticAction(_strongboxOpenNearMethod, "MapStrongboxes.OpenNear", player, posArg, radius);
        if (_strongboxesStore.GetArea(player.Instance) is not { } areaAfter
            || GetMemberValue(areaAfter, "Boxes") is not IEnumerable after) return;
        foreach (var box in after)
        {
            if (box is null) continue;
            uint id = 0;
            try { id = Convert.ToUInt32(GetMemberValue(box, "Id") ?? 0u, CultureInfo.InvariantCulture); } catch { }
            if (!near.TryGetValue(id, out var at)) continue;
            if (GetIntMember(box, "Phase") == 0) continue;
            if (!state.OpenedObjects.Add(id)) continue;
            DebugLog($"[AutoOpen] Strongbox opened at ({at.X},{at.Y})");
        }
    }

    static object? CloneRecord(object source)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        try
        {
            var clone = source.GetType().GetMethod("<Clone>$", flags);
            if (clone is not null)
            {
                object? copy = clone.Invoke(source, null);
                if (copy is not null) return copy;
            }
        }
        catch { }
        try
        {
            var memberwise = typeof(object).GetMethod("MemberwiseClone", flags);
            return memberwise?.Invoke(source, null);
        }
        catch { return null; }
    }

    static bool SetRecordMember(object target, string name, object? value)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        Type type = target.GetType();
        try
        {
            var prop = type.GetProperty(name, flags);
            if (prop is not null && prop.GetIndexParameters().Length == 0)
            {
                Type pt = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
                object? converted = value is not null && !pt.IsInstanceOfType(value)
                    ? Convert.ChangeType(value, pt, CultureInfo.InvariantCulture)
                    : value;
                prop.SetValue(target, converted);
                return true;
            }
        }
        catch { }
        try
        {
            var field = type.GetField(name, flags) ?? type.GetField($"<{name}>k__BackingField", flags);
            if (field is not null)
            {
                Type ft = Nullable.GetUnderlyingType(field.FieldType) ?? field.FieldType;
                object? converted = value is not null && !ft.IsInstanceOfType(value)
                    ? Convert.ChangeType(value, ft, CultureInfo.InvariantCulture)
                    : value;
                field.SetValue(target, converted);
                return true;
            }
        }
        catch { }
        return false;
    }

    static void ResolveAreaActionMethods()
    {
        if (_areaActionMethodsResolved) return;
        _areaActionMethodsResolved = true;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        try
        {
            _strongboxCanUseMethod = typeof(MapStrongboxes).GetMethods(flags)
                .FirstOrDefault(m => m.Name == "CanUse" && m.GetParameters().Length == 3);
            _strongboxOpenMethod = typeof(MapStrongboxes).GetMethods(flags)
                .FirstOrDefault(m => m.Name == "Open" && m.GetParameters().Length == 3);
            _strongboxOpenNearMethod = typeof(MapStrongboxes).GetMethods(flags)
                .FirstOrDefault(m => m.Name == "OpenNear" && m.GetParameters().Length == 3);
            _essenceKeepMethod = typeof(MapEssences).GetMethods(flags)
                .FirstOrDefault(m => m.Name == "Keep" && m.GetParameters().Length == 2);
            _essencePresentMethod = typeof(MapEssences).GetMethods(flags)
                .FirstOrDefault(m => m.Name == "Present" && m.GetParameters().Length == 3);
            _essenceReleaseMethod = typeof(MapEssences).GetMethods(flags)
                .FirstOrDefault(m => m.Name == "Release" && m.GetParameters().Length == 3);
            _essenceReleaseBossMethod = typeof(MapEssences).GetMethods(flags)
                .FirstOrDefault(m => m.Name == "ReleaseBoss" && m.GetParameters().Length == 3);
        }
        catch { }
    }

    static bool InvokeCanUse(MethodInfo? method, object?[] args)
    {
        if (method is null) return false;
        try { return method.Invoke(null, args) is bool allowed && allowed; }
        catch { return false; }
    }

    async Task<bool> InvokeStaticAction(MethodInfo? method, string label, params object?[] args)
    {
        ResolveAreaActionMethods();
        if (method is null)
        {
            DebugLog($"[AutoOpen] Missing server method: {label}");
            return false;
        }
        try
        {
            object? result = method.Invoke(null, args);
            switch (result)
            {
                case Task<bool> boolTask: return await boolTask;
                case Task task: await task; return true;
                case ValueTask<bool> boolValueTask: return await boolValueTask;
                case ValueTask valueTask: await valueTask; return true;
                default: return true;
            }
        }
        catch (Exception e)
        {
            _mod.Log($"ZenExile {label} error: {e.Message}");
            DebugLog($"ZenExile {label} error: {e}");
            return false;
        }
    }

    static IEnumerable<object?> AreaMembersFor(object area, Type? wantedType)
    {
        foreach (var name in new[] { "Members", "Players", "Participants" })
        {
            object? value = GetMemberValue(area, name);
            if (value is null) continue;
            if (value is IDictionary dict)
            {
                foreach (DictionaryEntry entry in dict)
                {
                    if (wantedType is not null && wantedType.IsInstanceOfType(entry.Key)) yield return entry.Key;
                    else if (wantedType is not null && wantedType.IsInstanceOfType(entry.Value)) yield return entry.Value;
                    else yield return entry.Value ?? entry.Key;
                }
                yield break;
            }
            if (value is IEnumerable members)
            {
                foreach (var member in members)
                    if (member is not null) yield return member;
                yield break;
            }
        }
    }

    async Task<bool> OpenStrongboxDirect(Player player, AutoOpenCandidate candidate, object? box)
    {
        if (box is null || _strongboxesStore is null) return false;
        ResolveAreaActionMethods();
        object? area = _strongboxesStore.GetArea(player.Instance);
        if (area is null || GetMemberValue(area, "Gate") is not SemaphoreSlim gate) return false;

        await gate.WaitAsync();
        try
        {
            if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;
            if (GetIntMember(box, "Phase") != 0) return true;
            if (!InvokeCanUse(_strongboxCanUseMethod, [player, area, box])) return false;
            if (GetIntMember(box, "Phase") != 0) return true;
            bool opened = await InvokeStaticAction(_strongboxOpenMethod, "MapStrongboxes.Open", player, area, box);
            if (opened)
                DebugLog($"[AutoOpen] Strongbox opened at ({candidate.X},{candidate.Y})");
            return opened;
        }
        finally { gate.Release(); }
    }

    async Task<bool> ProcessEssenceDirect(Player player, AutoOpenCandidate candidate, object? monolith)
    {
        if (monolith is null || _essencesStore is null) return false;
        ResolveAreaActionMethods();
        object? area = _essencesStore.GetArea(player.Instance);
        if (area is null || GetMemberValue(area, "Gate") is not SemaphoreSlim gate) return false;

        await gate.WaitAsync();
        try
        {
            if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;
            int stage = GetIntMember(monolith, "Stage");
            if (stage >= 4) return true;
            if (stage < 3)
            {
                if (!SetMemberValue(monolith, "Stage", stage + 1))
                {
                    DebugLog($"[AutoOpen] Essence 0x{candidate.Id:x}: Stage is not writable");
                    return false;
                }
                await InvokeStaticAction(_essenceKeepMethod, "MapEssences.Keep", player, area);
                Type? memberType = _essencePresentMethod?.GetParameters().FirstOrDefault()?.ParameterType;
                foreach (var member in AreaMembersFor(area, memberType))
                    await InvokeStaticAction(_essencePresentMethod, "MapEssences.Present", member, monolith, true);
                return false;
            }
            bool boss = GetBoolMember(monolith, "Boss");
            bool released = await InvokeStaticAction(
                boss ? _essenceReleaseBossMethod : _essenceReleaseMethod,
                boss ? "MapEssences.ReleaseBoss" : "MapEssences.Release",
                player, area, monolith);
            if (released)
                DebugLog($"[AutoOpen] Essence released at ({candidate.X},{candidate.Y})");
            return released;
        }
        finally { gate.Release(); }
    }

    // ====================================================================================
    // Native Abyss / Blight / Legion chest auto-open (AutoOpenEnabled + AutoOpenRadius)
    // ====================================================================================

    static void MechanicBindingStatus(out string abyss, out string blight, out string legion, out string expedition)
    {
        bool abyssBound = _abyssEncounter is not null && _abyssAllOfMethod is not null && _abyssOpenNearMethod is not null
            && _abyssChestClickMethod is not null && _abyssChestOpenedMethod is not null
            && _abyssDropRewardMethod is not null && _abyssSaveMethod is not null;
        string abyssReason = _abyssType is null ? "no-type"
            : _abyssEncounter is null ? "no-instance"
            : _abyssAllOfMethod is null ? "no-method"
            : _abyssOpenNearMethod is null ? "no-method"
            : _abyssChestClickMethod is null || _abyssChestOpenedMethod is null || _abyssDropRewardMethod is null || _abyssSaveMethod is null ? "no-click"
            : "ok";

        bool blightBound = _blightType is not null && _blightChestsType is not null && _blightEncounter is not null
            && _blightOfMethod is not null && _blightRollChestLootMethod is not null && _blightPlaceItemsMethod is not null
            && _blightSaveMethod is not null && _blightSharedMethod is not null && _blightResolveChestInfoMethod is not null;
        string blightReason = _blightType is null ? "no-type"
            : _blightChestsType is null ? "no-type"
            : _blightEncounter is null ? "no-instance"
            : _blightOfMethod is null || _blightRollChestLootMethod is null || _blightPlaceItemsMethod is null
                || _blightSaveMethod is null || _blightSharedMethod is null || _blightResolveChestInfoMethod is null ? "no-method"
            : "ok";

        bool legionBound = _legionType is not null && _legionModule is not null && _legionAllOfMethod is not null
            && _legionResolveChestInfoMethod is not null && _legionPlaceBoxMethod is not null && _legionKeepMethod is not null
            && _legionOutputToAreaMethod is not null && _legionOutputRemoveMethod is not null;
        string legionReason = _legionType is null ? "no-type"
            : _legionModule is null ? "no-instance"
            : _legionAllOfMethod is null || _legionResolveChestInfoMethod is null || _legionPlaceBoxMethod is null
                || _legionKeepMethod is null || _legionOutputToAreaMethod is null || _legionOutputRemoveMethod is null ? "no-method"
            : "ok";

        bool expeditionBound = _expeditionType is not null && _expeditionEncounter is not null
            && _expeditionStatesField is not null && _expeditionStatesTryGetMethod is not null
            && _expeditionDropRewardMethod is not null && _expeditionPersistMethod is not null
            && _expeditionRollChestRewardsMethod is not null && _expeditionAwardArtifactsMethod is not null
            && _expeditionFactionFromChestMethod is not null && _expeditionRngMethod is not null
            && _expeditionAreaLevelMethod is not null && _expeditionFloorMethod is not null && _chestOpenMethod is not null;
        string expeditionReason = _expeditionType is null ? "no-type"
            : _expeditionEncounter is null ? "no-instance"
            : _expeditionStatesField is null || _expeditionStatesTryGetMethod is null
                || _expeditionDropRewardMethod is null || _expeditionPersistMethod is null
                || _expeditionRollChestRewardsMethod is null || _expeditionAwardArtifactsMethod is null
                || _expeditionFactionFromChestMethod is null || _expeditionRngMethod is null
                || _expeditionAreaLevelMethod is null || _expeditionFloorMethod is null || _chestOpenMethod is null ? "no-method"
            : "ok";

        static string St(bool ok, string reason) => ok ? "bound" : $"missing({reason})";
        abyss = St(abyssBound, abyssReason);
        blight = St(blightBound, blightReason);
        legion = St(legionBound, legionReason);
        expedition = St(expeditionBound, expeditionReason);
    }

    void LogMechanicBinding(bool force = false)
    {
        try
        {
            MechanicBindingStatus(out string abyss, out string blight, out string legion, out string expedition);
            string line = $"[Bind] Abyss={abyss}, Blight={blight}, Legion={legion}, Expedition={expedition}";
            if (!force && line == _mechanicBindLineLogged) return;
            _mechanicBindLineLogged = line;
            DebugLog(line);
        }
        catch { }
    }

    static Type? FindTypeInModuleAssembly(string assemblySimpleName, string fullName)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                if (!string.Equals(asm.GetName().Name, assemblySimpleName, StringComparison.OrdinalIgnoreCase)) continue;
                return asm.GetType(fullName, throwOnError: false);
            }
            catch { }
        }
        return null;
    }

    static MethodInfo? FindAbyssSendMethod(Type abyssType)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        bool Match(MethodInfo m) => m.Name == "Send" && m.IsStatic && m.GetParameters().Length == 3
            && m.GetParameters()[0].ParameterType == typeof(Player)
            && m.GetParameters()[1].ParameterType == typeof(byte[]);
        try
        {
            var onGame = typeof(Game).GetMethods(flags).FirstOrDefault(Match);
            if (onGame is not null) return onGame;
        }
        catch { }
        try
        {
            var onAbyss = abyssType.GetMethods(flags).FirstOrDefault(Match);
            if (onAbyss is not null) return onAbyss;
            foreach (var t in abyssType.Assembly.GetTypes())
            {
                var m = t.GetMethods(flags).FirstOrDefault(Match);
                if (m is not null) return m;
            }
        }
        catch { }
        return null;
    }

    static MethodInfo? FindChestOpenMethod(Type type)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        MethodInfo? fallback = null;
        foreach (var m in type.GetMethods(flags))
        {
            if (m.Name != "Open") continue;
            var p = m.GetParameters();
            if (p.Length < 3 || p[0].ParameterType != typeof(Player)) continue;
            if (p[1].ParameterType == typeof(uint) && p[2].ParameterType == typeof(uint)
                && p.Skip(3).All(x => x.IsOptional)) return m;
            fallback ??= m;
        }
        return fallback;
    }

    static MethodInfo? FindChestPlayOpenMethod(Type type)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        MethodInfo? fallback = null;
        foreach (var m in type.GetMethods(flags))
        {
            if (m.Name != "PlayOpen") continue;
            var p = m.GetParameters();
            if (p.Length < 3 || p[0].ParameterType != typeof(Player)) continue;
            if (p[1].ParameterType == typeof(uint) && p[2].ParameterType == typeof(int)
                && p.Skip(3).All(x => x.IsOptional)) return m;
            fallback ??= m;
        }
        return fallback;
    }

    static bool IsSupportedChestDropCallback(Type type) =>
        type == typeof(Func<Player, Task>) || type == typeof(Func<Player, ValueTask>) || type == typeof(Action<Player>);

    static MethodInfo? FindChestDropAfterOpenMethod(Type type)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        foreach (var m in type.GetMethods(flags))
        {
            if (m.Name != "DropAfterOpen") continue;
            var p = m.GetParameters();
            if (p.Length < 3 || p[0].ParameterType != typeof(Player) || p[1].ParameterType != typeof(double)) continue;
            if (IsSupportedChestDropCallback(p[2].ParameterType) && p.Skip(3).All(x => x.IsOptional)) return m;
        }
        return null;
    }

    static void ResolveChestAnimations()
    {
        if (_chestOpenMethod is not null && _chestDropAfterOpenMethod is not null && _chestPlayOpenMethod is not null) return;
        Type? bestType = null;
        MethodInfo? bestOpen = null, bestPlay = null, bestDrop = null;
        int bestScore = -1;
        var assemblies = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic)
            .OrderBy(a =>
            {
                string name = a.GetName().Name ?? "";
                if (string.Equals(name, "GameServer.Core", StringComparison.OrdinalIgnoreCase)) return 0;
                if (string.Equals(name, "game", StringComparison.OrdinalIgnoreCase)) return 1;
                if (string.Equals(name, "blight", StringComparison.OrdinalIgnoreCase)) return 2;
                if (string.Equals(name, "legion", StringComparison.OrdinalIgnoreCase)) return 3;
                return 4;
            });
        foreach (var asm in assemblies)
        {
            Type?[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types ?? []; }
            catch { continue; }
            foreach (var type in types)
            {
                if (type is null || type.Name != "ChestAnimations") continue;
                var open = FindChestOpenMethod(type);
                var play = FindChestPlayOpenMethod(type);
                var drop = FindChestDropAfterOpenMethod(type);
                int score = (open is not null ? 2 : 0) + (drop is not null ? 2 : 0) + (play is not null ? 1 : 0);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestType = type;
                    bestOpen = open;
                    bestPlay = play;
                    bestDrop = drop;
                }
                if (bestScore >= 4) break;
            }
            if (bestScore >= 4) break;
        }
        if (bestType is null || bestScore <= 0) return;
        if (_chestOpenMethod is null) _chestOpenMethod = bestOpen;
        if (_chestPlayOpenMethod is null) _chestPlayOpenMethod = bestPlay;
        if (_chestDropAfterOpenMethod is null) _chestDropAfterOpenMethod = bestDrop;
        try
        {
            _chestDropDelaySeconds = Convert.ToDouble(GetStaticMemberValue(bestType, "ChestDropDelaySeconds") ?? 0.25, CultureInfo.InvariantCulture);
        }
        catch { _chestDropDelaySeconds = 0.25; }
    }

    static void ResolveMechanicAutoOpen()
    {
        long nowMs = Environment.TickCount64;
        bool expeditionIncomplete = _expeditionType is null || _expeditionEncounter is null
            || _expeditionStatesField is null || _expeditionStatesTryGetMethod is null
            || _expeditionDropRewardMethod is null || _expeditionPersistMethod is null
            || _expeditionRollChestRewardsMethod is null || _expeditionAwardArtifactsMethod is null
            || _expeditionFactionFromChestMethod is null || _expeditionRngMethod is null
            || _expeditionAreaLevelMethod is null || _expeditionFloorMethod is null;
        bool instanceMissing = _abyssEncounter is null || _blightEncounter is null || _legionModule is null || expeditionIncomplete;
        bool animMissing = _chestOpenMethod is null || _chestDropAfterOpenMethod is null;
        if (_mechanicAutoOpenResolved && !((instanceMissing || animMissing) && nowMs >= _mechanicBindRetryAt)) return;
        _mechanicAutoOpenResolved = true;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        try
        {
            if (_abyssType is null)
                _abyssType = FindTypeInModuleAssembly("abyss", "GameServer.Modules.Abyss.AbyssEncounter")
                    ?? FindLoadedType("GameServer.Modules.Abyss.AbyssEncounter");
            if (_abyssType is not null)
            {
                if (_abyssOpenNearMethod is null)
                    _abyssOpenNearMethod = _abyssType.GetMethods(flags).FirstOrDefault(m => m.Name == "OpenNear" && !m.IsStatic
                        && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(Player));
                if (_abyssAllOfMethod is null)
                    _abyssAllOfMethod = _abyssType.GetMethods(flags).FirstOrDefault(m => m.Name == "AllOf" && !m.IsStatic
                        && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Player));
                if (_abyssChestOpenedMethod is null)
                    _abyssChestOpenedMethod = _abyssType.GetMethods(flags).FirstOrDefault(m => m.Name == "ChestOpened" && m.IsStatic
                        && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(Player));
                if (_abyssDropRewardMethod is null)
                    _abyssDropRewardMethod = _abyssType.GetMethods(flags).FirstOrDefault(m => m.Name == "DropReward" && m.IsStatic
                        && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(Player));
                if (_abyssSaveMethod is null)
                    _abyssSaveMethod = _abyssType.GetMethods(flags).FirstOrDefault(m => m.Name == "Save" && !m.IsStatic
                        && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(Player));
                if (_abyssChestClickMethod is null)
                {
                    var wireType = _abyssType.Assembly.GetType("GameServer.Modules.Abyss.AbyssWire", throwOnError: false);
                    _abyssChestClickMethod = wireType?.GetMethods(flags).FirstOrDefault(m => m.Name == "ChestClick" && m.IsStatic
                        && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(uint)
                        && m.GetParameters()[1].ParameterType == typeof(uint));
                }
                if (_abyssSendMethod is null) _abyssSendMethod = FindAbyssSendMethod(_abyssType);
                if (_abyssEncounter is null)
                    _abyssEncounter = FindStaticInstance(_abyssType) ?? FindInstanceInGameEvents(_abyssType);
            }

            // Blight types are resolved strictly from the loaded "blight" assembly.
            if (_blightType is null)
                _blightType = FindTypeInModuleAssembly("blight", "GameServer.Modules.Blight.BlightEncounter");
            if (_blightType is not null)
            {
                if (_blightOfMethod is null)
                    _blightOfMethod = _blightType.GetMethods(flags).FirstOrDefault(m => m.Name == "Of" && !m.IsStatic
                        && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Player));
                if (_blightAreaStatsMethod is null)
                    _blightAreaStatsMethod = _blightType.GetMethods(flags).FirstOrDefault(m => m.Name == "AreaStats" && m.IsStatic
                        && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Player));
                if (_blightSharedMethod is null)
                    _blightSharedMethod = _blightType.GetMethods(flags).FirstOrDefault(m => m.Name == "Shared" && m.IsStatic
                        && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(Player));
                if (_blightMembersMethod is null)
                    _blightMembersMethod = _blightType.GetMethods(flags).FirstOrDefault(m => m.Name == "Members" && m.IsStatic
                        && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Player));
                if (_blightSaveMethod is null)
                    _blightSaveMethod = _blightType.GetMethods(flags).FirstOrDefault(m => m.Name == "Save" && m.IsStatic
                        && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(Player));
                if (_blightHudSnapshotMethod is null)
                    _blightHudSnapshotMethod = _blightType.GetMethods(flags).FirstOrDefault(m => m.Name == "BroadcastHudSnapshot" && m.IsStatic
                        && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(Player)
                        && m.GetParameters()[2].ParameterType == typeof(double));
                if (_blightEncounter is null)
                    _blightEncounter = FindStaticInstance(_blightType) ?? FindInstanceInGameEvents(_blightType);
            }
            if (_blightChestsType is null)
                _blightChestsType = FindTypeInModuleAssembly("blight", "GameServer.Modules.Blight.BlightChests");
            if (_blightChestsType is not null)
            {
                if (_blightResolveChestInfoMethod is null)
                    _blightResolveChestInfoMethod = _blightChestsType.GetMethods(flags).FirstOrDefault(m => m.Name == "ResolveChestInfo" && m.IsStatic
                        && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string));
                if (_blightRollChestLootMethod is null)
                    _blightRollChestLootMethod = _blightChestsType.GetMethods(flags).FirstOrDefault(m => m.Name == "RollChestLoot" && m.IsStatic
                        && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(Player));
                if (_blightPlaceItemsMethod is null)
                    _blightPlaceItemsMethod = _blightChestsType.GetMethods(flags).FirstOrDefault(m => m.Name == "PlaceItemsAround" && m.IsStatic
                        && m.GetParameters().Length == 6 && m.GetParameters()[0].ParameterType == typeof(Player)
                        && m.GetParameters()[1].ParameterType == typeof(int) && m.GetParameters()[2].ParameterType == typeof(int)
                        && m.GetParameters()[4].ParameterType == typeof(string) && m.GetParameters()[5].ParameterType == typeof(Random));
                if (_blightBuildChestObjectMethod is null)
                    _blightBuildChestObjectMethod = _blightChestsType.GetMethods(flags).FirstOrDefault(m => m.Name == "BuildChestObject" && m.IsStatic
                        && m.GetParameters().Length == 2);
                try
                {
                    _blightClusterRadius = Convert.ToInt32(GetStaticMemberValue(_blightChestsType, "ClusterOpenRadius") ?? 15, CultureInfo.InvariantCulture);
                    _blightMaxReopens = Convert.ToInt32(GetStaticMemberValue(_blightChestsType, "MaxReopensPerChest") ?? 5, CultureInfo.InvariantCulture);
                }
                catch { }
            }

            // Legion types are resolved strictly from the loaded "legion" assembly.
            if (_legionType is null)
                _legionType = FindTypeInModuleAssembly("legion", "GameServer.Modules.Legion.LegionMonolith");
            if (_legionType is not null)
            {
                if (_legionAllOfMethod is null)
                    _legionAllOfMethod = _legionType.GetMethods(flags).FirstOrDefault(m => m.Name == "AllOf" && m.IsStatic
                        && m.GetParameters().Length == 2 && m.GetParameters()[1].ParameterType == typeof(Player));
                if (_legionKeepMethod is null)
                    _legionKeepMethod = _legionType.GetMethods(flags).FirstOrDefault(m => m.Name == "Keep" && m.IsStatic
                        && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(Player));
                if (_legionResolveChestInfoMethod is null)
                    _legionResolveChestInfoMethod = _legionType.GetMethods(flags).FirstOrDefault(m => m.Name == "ResolveChestInfo" && m.IsStatic
                        && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string));
                if (_legionPlaceBoxMethod is null)
                    _legionPlaceBoxMethod = _legionType.GetMethods(flags).FirstOrDefault(m => m.Name == "PlaceBox" && m.IsStatic
                        && m.GetParameters().Length == 4 && m.GetParameters()[0].ParameterType == typeof(Player)
                        && m.GetParameters()[3].ParameterType == typeof(int));
                if (_legionBuildChestObjectMethod is null)
                    _legionBuildChestObjectMethod = _legionType.GetMethods(flags).FirstOrDefault(m => m.Name == "BuildChestObject" && m.IsStatic
                        && m.GetParameters().Length == 2);
                if (_legionOutputType is null)
                    _legionOutputType = FindTypeInModuleAssembly("legion", "GameServer.Modules.Legion.LegionOutput");
                if (_legionOutputType is not null)
                {
                    if (_legionOutputToAreaMethod is null)
                        _legionOutputToAreaMethod = _legionOutputType.GetMethods(flags).FirstOrDefault(m => m.Name == "ToArea" && m.IsStatic
                            && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(Player));
                    if (_legionOutputRemoveMethod is null)
                        _legionOutputRemoveMethod = _legionOutputType.GetMethods(flags).FirstOrDefault(m => m.Name == "Remove" && m.IsStatic
                            && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(Player)
                            && m.GetParameters()[1].ParameterType == typeof(uint));
                }
                if (_legionModule is null)
                {
                    var generalsType = FindTypeInModuleAssembly("legion", "GameServer.Modules.Legion.LegionGenerals");
                    object? module = GetStaticMemberValue(generalsType, "Module") ?? GetStaticMemberValue(_legionType, "Module");
                    if (IsModuleContextValue(module)) _legionModule = module;
                    else _legionModule = FindLegionModuleFromHooks();
                }
            }

            // Expedition types are resolved strictly from the loaded "expedition" assembly.
            if (_expeditionType is null)
                _expeditionType = FindTypeInModuleAssembly("expedition", "GameServer.Modules.Expedition.ExpeditionEncounter");
            if (_expeditionType is not null)
            {
                if (_expeditionRollChestRewardsMethod is null)
                    _expeditionRollChestRewardsMethod = _expeditionType.GetMethods(flags).FirstOrDefault(m => m.Name == "RollChestRewards" && m.IsStatic
                        && m.GetParameters().Length == 8 && m.GetParameters()[0].ParameterType == typeof(Player)
                        && m.GetParameters()[1].ParameterType == typeof(string)
                        && m.GetParameters()[6].IsOut && m.GetParameters()[7].ParameterType == typeof(string));
                if (_expeditionAwardArtifactsMethod is null)
                    _expeditionAwardArtifactsMethod = _expeditionType.GetMethods(flags).FirstOrDefault(m => m.Name == "AwardArtifactsToPartyAsync" && m.IsStatic
                        && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(Player));
                if (_expeditionDropRewardMethod is null)
                    _expeditionDropRewardMethod = _expeditionType.GetMethods(flags).FirstOrDefault(m => m.Name == "DropReward" && m.IsStatic
                        && m.GetParameters().Length == 4 && m.GetParameters()[0].ParameterType == typeof(Player)
                        && m.GetParameters()[3].ParameterType == typeof(uint));
                if (_expeditionPersistMethod is null)
                    _expeditionPersistMethod = _expeditionType.GetMethods(flags).FirstOrDefault(m => m.Name == "Persist" && m.IsStatic
                        && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(Player));
                if (_expeditionFactionFromChestMethod is null)
                    _expeditionFactionFromChestMethod = _expeditionType.GetMethods(flags).FirstOrDefault(m => m.Name == "FactionIdFromChest" && m.IsStatic
                        && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string));
                if (_expeditionRngMethod is null)
                    _expeditionRngMethod = _expeditionType.GetMethods(flags).FirstOrDefault(m => m.Name == "Rng" && m.IsStatic
                        && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(Player)
                        && m.GetParameters()[1].ParameterType == typeof(int));
                if (_expeditionAreaLevelMethod is null)
                    _expeditionAreaLevelMethod = _expeditionType.GetMethods(flags).FirstOrDefault(m => m.Name == "AreaLevel" && m.IsStatic
                        && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Player));
                if (_expeditionFloorMethod is null)
                    _expeditionFloorMethod = _expeditionType.GetMethods(flags).FirstOrDefault(m => m.Name == "Floor" && m.IsStatic
                        && m.GetParameters().Length == 2 && m.GetParameters()[1].ParameterType == typeof((int, int)));
                if (_expeditionStatesField is null)
                    _expeditionStatesField = _expeditionType.GetField("_states", flags);
                if (_expeditionStatesTryGetMethod is null && _expeditionStatesField is not null)
                    _expeditionStatesTryGetMethod = _expeditionStatesField.FieldType
                        .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                        .FirstOrDefault(m => m.Name == "TryGetValue" && m.GetParameters().Length == 2 && m.GetParameters()[1].ParameterType.IsByRef);
                if (_expeditionEncounter is null)
                    _expeditionEncounter = FindStaticInstance(_expeditionType) ?? FindInstanceInGameEvents(_expeditionType);
            }

            ResolveChestAnimations();
        }
        catch { }
        bool stillIncomplete = _abyssEncounter is null || _blightEncounter is null || _legionModule is null
            || _expeditionType is null || _expeditionEncounter is null
            || _expeditionStatesField is null || _expeditionStatesTryGetMethod is null
            || _expeditionDropRewardMethod is null || _expeditionPersistMethod is null
            || _expeditionRollChestRewardsMethod is null || _expeditionAwardArtifactsMethod is null
            || _expeditionFactionFromChestMethod is null || _expeditionRngMethod is null
            || _expeditionAreaLevelMethod is null || _expeditionFloorMethod is null
            || _chestOpenMethod is null || _chestDropAfterOpenMethod is null;
        if (stillIncomplete) _mechanicBindRetryAt = nowMs + 500;
    }

    async Task ProcessMechanicChestsAutoOpen(Player player, PlayerState state, int radius, double now)
    {
        if (_disposed || player.Closed || player.LeavingArea) return;
        ResolveMechanicAutoOpen();
        ResolveExtendedAutoOpen();
        LogMechanicBinding();
        await ProcessAbyssTroveAutoOpen(player, state, radius, now);
        if (_disposed || player.Closed || player.LeavingArea) return;
        await ProcessBlightChestsAutoOpen(player, state, radius, Game.AreaTime(player));
        if (_disposed || player.Closed || player.LeavingArea) return;
        await ProcessLegionBoxesAutoOpen(player, state, radius, Game.AreaTime(player));
        if (_disposed || player.Closed || player.LeavingArea) return;
        await ProcessExpeditionChestsAutoOpen(player, state, radius, Game.AreaTime(player));
        if (_disposed || player.Closed || player.LeavingArea) return;
        await ProcessHeistCachesAutoOpen(player, state, radius, Game.AreaTime(player));
        if (_disposed || player.Closed || player.LeavingArea) return;
        await ProcessMirageCachesAutoOpen(player, state, radius, Game.AreaTime(player));
        if (_disposed || player.Closed || player.LeavingArea) return;
        await ProcessSettlersShipmentsAutoOpen(player, state, radius, Game.AreaTime(player));
        if (_disposed || player.Closed || player.LeavingArea) return;
        await ProcessBreachCoffersAutoOpen(player, state, radius, Game.AreaTime(player));
    }

    async Task SendAbyssChestClick(Player player, uint chestId, byte[] click, string log)
    {
        if (_abyssSendMethod is not null)
        {
            await InvokeMechanicTask(_abyssSendMethod, "Abyss.Send", null, player, click, log);
            return;
        }
        try { await Game.SendWorldRecord(player, chestId, click, log); }
        catch (Exception e) { DebugLog($"[AutoOpen] Abyss click send error: {e.GetBaseException().Message}"); }
    }

    async Task ProcessAbyssTroveAutoOpen(Player player, PlayerState state, int radius, double now)
    {
        if (_abyssEncounter is null || _abyssAllOfMethod is null) return;
        object? raw;
        try { raw = _abyssAllOfMethod.Invoke(_abyssEncounter, new object?[] { player }); }
        catch { return; }
        if (raw is not IEnumerable states) return;
        var at = player.Walk.Position(now);
        double r2 = (double)radius * radius;
        var ready = new List<object>();
        try
        {
            foreach (var s in states)
            {
                if (s is null || !GetBoolMember(s, "ChestReady") || GetBoolMember(s, "ChestOpened")) continue;
                uint id = Convert.ToUInt32(GetMemberValue(s, "Chest") ?? 0u, CultureInfo.InvariantCulture);
                if (id == 0) continue;
                object? cell = GetMemberValue(s, "PitCell");
                int x = GetIntMember(cell, "Item1"), y = GetIntMember(cell, "Item2");
                double dx = x - at.X, dy = y - at.Y;
                if (dx * dx + dy * dy <= r2) ready.Add(s);
            }
        }
        catch { return; }
        if (ready.Count == 0) return;

        // Replicate the full manual-click open (OnUse without walk-up): 0x1bd ChestClick to the opener FIRST
        // (it removes the client's highlight/name interaction stub), then state updates (ChestOpened), then DropReward,
        // all under state.Gate with Save in finally. Native OpenNear alone omits 0x1bd.
        MethodInfo? clickMethod = _abyssChestClickMethod;
        MethodInfo? stateMethod = _abyssChestOpenedMethod;
        MethodInfo? rewardMethod = _abyssDropRewardMethod;
        if (clickMethod is not null && stateMethod is not null && rewardMethod is not null)
        {
            foreach (var s in ready)
            {
                if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
                if (GetBoolMember(s, "ChestOpened") || !GetBoolMember(s, "ChestReady")) continue;
                uint id = Convert.ToUInt32(GetMemberValue(s, "Chest") ?? 0u, CultureInfo.InvariantCulture);
                if (id == 0 || state.OpenedObjects.Contains(id)) continue;
                if (GetMemberValue(s, "Gate") is not SemaphoreSlim gate) continue;
                object? cell = GetMemberValue(s, "PitCell");
                int px = GetIntMember(cell, "Item1"), py = GetIntMember(cell, "Item2");
                await gate.WaitAsync();
                try
                {
                    if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) break;
                    if (GetBoolMember(s, "ChestOpened") || !GetBoolMember(s, "ChestReady")) continue;
                    if (!SetMemberValue(s, "ChestOpened", true)) continue;
                    var beforeGround = SnapshotGroundItemIds(player, px, py, 30);
                    byte[]? click = null;
                    try { click = clickMethod.Invoke(null, CoerceArgs(clickMethod, [id, player.Id])) as byte[]; }
                    catch { }
                    if (click is not null)
                        await SendAbyssChestClick(player, id, click, $"0x1bd Abyss chest 0x{id:x} click");
                    if (!await TryInvokeMechanicTask(stateMethod, "AbyssEncounter.ChestOpened", null, player, s))
                    {
                        // Failed before any reward was rolled or credited: roll back so a later pass can retry.
                        SetMemberValue(s, "ChestOpened", false);
                        break;
                    }
                    // Terminal commit: cache the id before DropReward so neither this tick nor a native click can award twice.
                    if (state.OpenedObjects.Add(id))
                    {
                        await InvokeMechanicTask(rewardMethod, "AbyssEncounter.DropReward", null, player, s);
                        var items = CollectNewGroundItems(player, px, py, 30, beforeGround);
                        DebugLog(FormatAutoOpenOpened("Abyss trove", id, px, py, items, player));
                    }
                }
                catch (Exception e)
                {
                    DebugLog(FormatAutoOpenFailed("Abyss trove", id, px, py, e.GetBaseException().Message));
                }
                finally
                {
                    try { _abyssSaveMethod?.Invoke(_abyssEncounter, CoerceArgs(_abyssSaveMethod, [player, s])); }
                    catch { }
                    gate.Release();
                }
            }
            return;
        }

        // Fallback when the manual-click pieces could not be bound: native OpenNear.
        if (_abyssOpenNearMethod is null) return;
        var readyBefore = new Dictionary<uint, (int X, int Y, HashSet<uint> Ground)>();
        foreach (var s in ready)
        {
            uint id = Convert.ToUInt32(GetMemberValue(s, "Chest") ?? 0u, CultureInfo.InvariantCulture);
            if (id == 0) continue;
            object? cell = GetMemberValue(s, "PitCell");
            int px = GetIntMember(cell, "Item1"), py = GetIntMember(cell, "Item2");
            readyBefore[id] = (px, py, SnapshotGroundItemIds(player, px, py, 30));
        }
        try
        {
            if (_abyssOpenNearMethod.Invoke(_abyssEncounter, new object?[] { player, (at.X, at.Y), radius }) is Task task)
                await task;
        }
        catch (Exception e)
        {
            DebugLog($"[AutoOpen] Abyss trove failed at ({at.X},{at.Y}): {e.GetBaseException().Message}");
            return;
        }
        try
        {
            if (_abyssAllOfMethod.Invoke(_abyssEncounter, new object?[] { player }) is not IEnumerable after) return;
            foreach (var s in after)
            {
                if (s is null || !GetBoolMember(s, "ChestOpened")) continue;
                uint id = Convert.ToUInt32(GetMemberValue(s, "Chest") ?? 0u, CultureInfo.InvariantCulture);
                if (!readyBefore.TryGetValue(id, out var before) || !state.OpenedObjects.Add(id)) continue;
                var items = CollectNewGroundItems(player, before.X, before.Y, 30, before.Ground);
                DebugLog(FormatAutoOpenOpened("Abyss trove", id, before.X, before.Y, items, player));
            }
        }
        catch { }
    }

    async Task ProcessBlightChestsAutoOpen(Player player, PlayerState state, int radius, double now)
    {
        if (_blightEncounter is null || _blightOfMethod is null || _blightRollChestLootMethod is null
            || _blightPlaceItemsMethod is null || _blightSaveMethod is null || _blightSharedMethod is null
            || _blightResolveChestInfoMethod is null) return;
        object? run = GetBlightRun(player);
        if (run is null) return;
        var at = player.Walk.Position(now);
        double r2 = (double)radius * radius;
        var targets = new List<(uint Id, int X, int Y, string Reward, double Dist)>();
        try
        {
            if (GetMemberValue(run, "Defences") is not IEnumerable defences) return;
            foreach (var d in defences)
            {
                if (d is null || GetMemberValue(d, "Chests") is not IDictionary chests) continue;
                foreach (DictionaryEntry entry in chests)
                {
                    object? c = entry.Value;
                    if (c is null || GetBoolMember(c, "Opened")) continue;
                    uint id = Convert.ToUInt32(GetMemberValue(c, "Id") ?? entry.Key ?? 0u, CultureInfo.InvariantCulture);
                    if (id == 0 || state.OpenedObjects.Contains(id)) continue;
                    int x = GetIntMember(c, "X"), y = GetIntMember(c, "Y");
                    double dx = x - at.X, dy = y - at.Y, dist = dx * dx + dy * dy;
                    if (dist > r2) continue;
                    targets.Add((id, x, y, GetMemberValue(c, "RewardId") as string ?? "chest", dist));
                }
            }
        }
        catch { return; }
        if (targets.Count == 0) return;
        targets.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        foreach (var target in targets)
        {
            if (_disposed || player.Closed || player.LeavingArea) return;
            uint targetId = target.Id;
            if (state.OpenedObjects.Contains(targetId) || state.AutoOpenInFlight.Contains(targetId)) continue;
            if (BlightChestOpened(run, targetId))
            {
                // Opened server-side (earlier pass, another player, or loaded save): keep the existing object,
                // never remove/recreate it; just remember it as handled.
                state.OpenedObjects.Add(targetId);
                continue;
            }
            if (state.AutoOpenRetryAt.TryGetValue(targetId, out double nextAt) && now < nextAt) continue;
            if (!state.AutoOpenInFlight.Add(targetId)) continue;
            state.AutoOpenRetryAt[targetId] = now + 1.0;
            List<uint>? handled = null;
            var targetItems = new List<Item>();
            try
            {
                (handled, _) = await OpenBlightChestDirect(player, state, run, targetId, targetItems);
            }
            catch (Exception e)
            {
                DebugLog(FormatAutoOpenFailed("Blight chest", targetId, target.X, target.Y, e.GetBaseException().Message));
            }
            finally { state.AutoOpenInFlight.Remove(targetId); }
            if (handled is { Count: > 0 })
            {
                foreach (uint id in handled) state.OpenedObjects.Add(id);
                DebugLog(FormatAutoOpenOpened("Blight chest", targetId, target.X, target.Y, targetItems, player));
            }
        }
    }

    async Task<(List<uint>? Handled, int Items)> OpenBlightChestDirect(Player player, PlayerState state, object run, uint targetId, List<Item>? targetItems = null)
    {
        if (_blightEncounter is null || _blightRollChestLootMethod is null || _blightPlaceItemsMethod is null
            || _blightSaveMethod is null || _blightSharedMethod is null || _blightResolveChestInfoMethod is null) return (null, 0);
        if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return (null, 0);

        object? owner = null;
        try
        {
            if (GetMemberValue(run, "Defences") is not IEnumerable defences) return (null, 0);
            foreach (var d in defences)
            {
                if (d is null || GetMemberValue(d, "Chests") is not IDictionary chests) continue;
                if (!chests.Contains(targetId)) continue;
                owner = d;
                break;
            }
        }
        catch { return (null, 0); }
        if (owner is null || GetMemberValue(owner, "Chests") is not IDictionary ownerChests || !ownerChests.Contains(targetId)) return (null, 0);
        object? initialChest = ownerChests[targetId];
        if (initialChest is null) return (null, 0);
        if (GetBoolMember(initialChest, "Opened")) return (null, 0);
        if (GetMemberValue(owner, "ChestOpenGate") is not SemaphoreSlim gate) return (null, 0);

        await gate.WaitAsync();
        try
        {
            if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return (null, 0);
            if (GetMemberValue(owner, "Chests") is not IDictionary chests || !chests.Contains(targetId)) return (null, 0);
            object? live = chests[targetId];
            if (live is null || GetBoolMember(live, "Opened")) return (null, 0);

            Random rng = Game.AreaRng(player);
            int reopenChance = 0;
            if (_blightAreaStatsMethod is not null)
            {
                try
                {
                    object? areaStatsObj = _blightAreaStatsMethod.Invoke(null, new object?[] { player });
                    if (areaStatsObj is IReadOnlyDictionary<uint, int> areaStats
                        && areaStats.TryGetValue(Convert.ToUInt32(Stat.MapBlightChestCloseAfterOpeningChancePct, CultureInfo.InvariantCulture), out int rawChance))
                        reopenChance = Math.Clamp(rawChance, 0, 80);
                }
                catch { }
            }

            int clusterRadius = Math.Max(0, _blightClusterRadius);
            int maxReopens = Math.Max(0, _blightMaxReopens);
            var batch = new List<(object Live, object Next, bool Reopened)>();
            lock (owner)
            {
                if (GetMemberValue(owner, "Chests") is not IDictionary lockedChests || !lockedChests.Contains(targetId)) return (null, 0);
                object? live0 = lockedChests[targetId];
                if (live0 is null || GetBoolMember(live0, "Opened")) return (null, 0);
                uint liveId0 = GetUIntMember(live0, "Id");
                int lx = GetIntMember(live0, "X"), ly = GetIntMember(live0, "Y");
                var candidates = new List<object> { live0 };
                foreach (DictionaryEntry entry in lockedChests)
                {
                    object? other = entry.Value;
                    if (other is null || ReferenceEquals(other, live0) || GetBoolMember(other, "Opened")) continue;
                    uint otherId = Convert.ToUInt32(GetMemberValue(other, "Id") ?? entry.Key ?? 0u, CultureInfo.InvariantCulture);
                    if (otherId == liveId0) continue;
                    long dx = GetIntMember(other, "X") - lx, dy = GetIntMember(other, "Y") - ly;
                    if (dx * dx + dy * dy > (long)clusterRadius * clusterRadius) continue;
                    candidates.Add(other);
                }
                foreach (var other in candidates)
                {
                    int reopenCount = GetIntMember(other, "ReopenCount");
                    bool reopen = reopenChance > 0 && reopenCount < maxReopens && rng.Next(100) < reopenChance;
                    object? next = CloneRecord(other);
                    if (next is null
                        || !SetMemberValue(next, "Opened", !reopen)
                        || !SetMemberValue(next, "ReopenCount", reopen ? reopenCount + 1 : reopenCount)) return (null, 0);
                    batch.Add((other, next, reopen));
                }
            }
            if (batch.Count == 0) return (null, 0);

            var rolled = new List<(object Live, object Next, bool Reopened, List<Item> Items)>(batch.Count);
            foreach (var (batchLive, next, reopened) in batch)
            {
                object? rolledObj = _blightRollChestLootMethod.Invoke(null, CoerceArgs(_blightRollChestLootMethod, [player, owner, next]));
                var items = new List<Item>();
                if (rolledObj is IEnumerable rolledItems)
                    foreach (object? item in rolledItems)
                        if (item is Item typedItem) items.Add(typedItem);
                rolled.Add((batchLive, next, reopened, items));
            }

            if (GetMemberValue(owner, "Chests") is not IDictionary commitChests) return (null, 0);
            lock (owner)
            {
                foreach (var (batchLive, next, _, _) in rolled) commitChests[GetUIntMember(batchLive, "Id")] = next;
            }
            try
            {
                _blightSaveMethod.Invoke(null, CoerceArgs(_blightSaveMethod, [player, run]));
            }
            catch
            {
                lock (owner)
                {
                    foreach (var (batchLive, _, _, _) in rolled) commitChests[GetUIntMember(batchLive, "Id")] = batchLive;
                }
                throw;
            }
            // Server state is committed and saved: cache every opened/reopened id before spawning or presenting loot.
            foreach (var (batchLive, _, _, _) in rolled)
                state.OpenedObjects.Add(GetUIntMember(batchLive, "Id"));

            if (targetItems is not null)
                foreach (var (batchLive, _, _, items) in rolled)
                    if (GetUIntMember(batchLive, "Id") == targetId) targetItems.AddRange(items);

            var placed = new List<(uint Id, WorldItemObject Ground, string Log)>();
            foreach (var (batchLive, _, _, items) in rolled)
            {
                if (items.Count == 0) continue;
                uint liveId = GetUIntMember(batchLive, "Id");
                string rewardId = GetMemberValue(batchLive, "RewardId") as string ?? "chest";
                object? placedObj = _blightPlaceItemsMethod.Invoke(null, CoerceArgs(_blightPlaceItemsMethod,
                    [player, GetIntMember(batchLive, "X"), GetIntMember(batchLive, "Y"), items,
                     $"Blight chest 0x{liveId:x} ({rewardId})", rng]));
                CollectPlacedTuples(placedObj, placed);
            }

            bool anyOpened = false;
            var handled = new List<uint>(rolled.Count);
            foreach (var (batchLive, next, reopened, _) in rolled)
            {
                uint liveId = GetUIntMember(batchLive, "Id");
                handled.Add(liveId);
                object? entryInfo = _blightResolveChestInfoMethod.Invoke(null, new object?[] { GetMemberValue(next, "ChestType") as string ?? "" });
                if (!reopened)
                {
                    anyOpened = true;
                    RemoveBlightBlocker(player, liveId);
                    int miIdx = ComponentIndex(entryInfo, "MinimapIcon");
                    if (miIdx >= 0)
                    {
                        uint targetIdForSend = liveId;
                        await InvokeMechanicTask(_blightSharedMethod, "BlightEncounter.Shared", null, player,
                            (Func<Player, Task>)(member => Game.SendWorldRecord(member, targetIdForSend,
                                InstanceEntities.HideMinimapIcon(targetIdForSend, (byte)miIdx), null)));
                    }
                    // Exactly like BlightChests.UseChest: open the existing chest in place via native 0x01bd
                    // (ChestAnimations.Open). Never remove/recreate the entity, so the open 3D model stays visible.
                    uint targetIdForOpen = liveId;
                    uint openerId = player.Id;
                    await InvokeMechanicTask(_blightSharedMethod, "BlightEncounter.Shared", null, player,
                        (Func<Player, Task>)(member => OpenMechanicChestAnimation(member, targetIdForOpen, openerId)));
                }
                else if (!GetBoolMember(batchLive, "IsSalvagedTower") && ComponentIndex(entryInfo, "Animated") >= 0)
                {
                    uint targetIdForReopen = liveId;
                    await InvokeMechanicTask(_blightSharedMethod, "BlightEncounter.Shared", null, player,
                        (Func<Player, Task>)(member => PlayMechanicChestAnimation(member, targetIdForReopen, 1)));
                }
            }
            bool lootOk = true;
            if (placed.Count > 0)
                lootOk = await PresentMechanicChestLoot(player, placed, _blightSharedMethod, "BlightEncounter.Shared");
            if (anyOpened && _blightHudSnapshotMethod is not null && _blightEncounter is not null)
                await InvokeMechanicTask(_blightHudSnapshotMethod, "BlightEncounter.BroadcastHudSnapshot", _blightEncounter,
                    player, owner, Game.AreaTime(player));
            if (!lootOk)
            {
                DebugLog(FormatAutoOpenFailed("Blight chest", targetId, GetIntMember(initialChest, "X"), GetIntMember(initialChest, "Y"), "loot presentation failed"));
                return (null, placed.Count);
            }
            return (handled, placed.Count);
        }
        finally { gate.Release(); }
    }

    static bool LegionEncounterReady(object? encounter)
    {
        if (encounter is null) return false;
        try
        {
            object? phase = GetMemberValue(encounter, "Phase");
            if (phase is not null)
            {
                int p = Convert.ToInt32(phase, CultureInfo.InvariantCulture);
                // LegionMonolith.Phase: Idle=0, Charging=1, Running=2 (timer), Finished=3, Frozen=4 (release), Battle=5, Ending=6.
                // Boxes are only openable once the release has happened (Battle/Ending/Finished), never during timer/frozen stasis.
                if (p is not (3 or 5 or 6)) return false;
            }
            if (GetMemberValue(encounter, "Releasing") is bool releasing && releasing) return false;
            return true;
        }
        catch { return false; }
    }

    async Task ProcessLegionBoxesAutoOpen(Player player, PlayerState state, int radius, double now)
    {
        if (_legionModule is null || _legionAllOfMethod is null || _legionResolveChestInfoMethod is null
            || _legionPlaceBoxMethod is null || _legionKeepMethod is null || _legionOutputToAreaMethod is null
            || _legionOutputRemoveMethod is null) return;
        Array? all = null;
        try { all = _legionAllOfMethod.Invoke(null, new object?[] { _legionModule, player }) as Array; }
        catch { return; }
        if (all is null || all.Length == 0) return;
        var at = player.Walk.Position(now);
        var targets = new List<(object Encounter, uint Id, int X, int Y, bool Hoard, double Dist)>();
        try
        {
            foreach (var encounter in all)
            {
                if (encounter is null) continue;
                // Every box of every monolith is eligible: all faction chests (Karui/Vaal/Eternal Empire/Maraketh/Templar)
                // and all War Hoards. Legion armies cover more than a screen (pulse radius scales up to ~345 cells),
                // so the normal AutoOpenRadius would leave most faction chests unopened: open all released boxes.
                if (GetMemberValue(encounter, "Boxes") is not IEnumerable boxes) continue;
                foreach (var box in boxes)
                {
                    if (box is null || GetBoolMember(box, "Opened")) continue;
                    uint id = Convert.ToUInt32(GetMemberValue(box, "Id") ?? 0u, CultureInfo.InvariantCulture);
                    if (id == 0 || state.OpenedObjects.Contains(id)) continue;
                    int x = GetIntMember(box, "X"), y = GetIntMember(box, "Y");
                    double dx = x - at.X, dy = y - at.Y, dist = dx * dx + dy * dy;
                    targets.Add((encounter, id, x, y, GetBoolMember(box, "Hoard"), dist));
                }
            }
        }
        catch { return; }
        if (targets.Count == 0) return;
        targets.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        foreach (var target in targets)
        {
            if (_disposed || player.Closed || player.LeavingArea) return;
            uint targetId = target.Id;
            if (state.OpenedObjects.Contains(targetId) || state.AutoOpenInFlight.Contains(targetId)) continue;
            if (state.AutoOpenRetryAt.TryGetValue(targetId, out double nextAt) && now < nextAt) continue;
            if (!state.AutoOpenInFlight.Add(targetId)) continue;
            state.AutoOpenRetryAt[targetId] = now + 1.0;
            bool opened = false;
            var targetItems = new List<Item>();
            try
            {
                (opened, _) = await OpenLegionBoxDirect(player, state, target.Encounter, targetId, targetItems);
            }
            catch (Exception e)
            {
                DebugLog(FormatAutoOpenFailed(target.Hoard ? "Legion war hoard" : "Legion war chest", targetId, target.X, target.Y, e.GetBaseException().Message));
            }
            finally { state.AutoOpenInFlight.Remove(targetId); }
            if (opened && LegionBoxOpened(player, targetId))
            {
                state.OpenedObjects.Add(targetId);
                DebugLog(FormatAutoOpenOpened(target.Hoard ? "Legion war hoard" : "Legion war chest", targetId, target.X, target.Y, targetItems, player));
            }
        }
    }

    async Task<(bool Opened, int Items)> OpenLegionBoxDirect(Player player, PlayerState state, object encounter, uint targetId, List<Item>? targetItems = null)
    {
        if (_legionResolveChestInfoMethod is null || _legionPlaceBoxMethod is null || _legionKeepMethod is null
            || _legionOutputToAreaMethod is null || _legionOutputRemoveMethod is null) return (false, 0);
        if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return (false, 0);
        object? box;
        lock (encounter)
        {
            if (GetMemberValue(encounter, "Boxes") is not Array boxes) return (false, 0);
            box = null;
            foreach (var candidate in boxes)
            {
                if (candidate is null || GetUIntMember(candidate, "Id") != targetId) continue;
                box = candidate;
                break;
            }
        }
        if (box is null) return (false, 0);
        if (GetBoolMember(box, "Opened")) return (true, 0);
        object? info = _legionResolveChestInfoMethod.Invoke(null, new object?[] { GetMemberValue(box, "Type") as string ?? "" });
        if (info is null) return (false, 0);
        int size = Math.Max(1, GetIntMember(info, "Size"));

        object? opened = null;
        uint[]? oldSymbols = null;
        bool alreadyOpened = false;
        lock (encounter)
        {
            if (GetMemberValue(encounter, "Boxes") is not Array boxes) return (false, 0);
            int index = -1;
            object? current = null;
            for (int i = 0; i < boxes.Length; i++)
            {
                object? candidate = boxes.GetValue(i);
                if (candidate is null || GetUIntMember(candidate, "Id") != targetId) continue;
                index = i;
                current = candidate;
                break;
            }
            if (index < 0 || current is null) return (false, 0);
            if (GetBoolMember(current, "Opened"))
            {
                alreadyOpened = true;
                state.OpenedObjects.Add(targetId);
            }
            else
            {
                oldSymbols = GetMemberValue(current, "SymbolIds") as uint[];
                opened = CloneRecord(current);
                if (opened is null || !SetMemberValue(opened, "Opened", true) || !SetMemberValue(opened, "SymbolIds", null)) return (false, 0);
                Type elementType = boxes.GetType().GetElementType() ?? current.GetType();
                Array nextBoxes = Array.CreateInstance(elementType, boxes.Length);
                for (int i = 0; i < boxes.Length; i++)
                    nextBoxes.SetValue(i == index ? opened : boxes.GetValue(i), i);
                Array oldBoxes = boxes;
                if (!SetMemberValue(encounter, "Boxes", nextBoxes)) return (false, 0);
                try
                {
                    _legionKeepMethod.Invoke(null, CoerceArgs(_legionKeepMethod, [player, encounter, true]));
                }
                catch
                {
                    // Keep/save failed: restore the unopened array and leave the id uncached so the next pass can retry.
                    SetMemberValue(encounter, "Boxes", oldBoxes);
                    throw;
                }
                // Atomic with the server-side Box.Opened commit: cache before any symbol removal or loot spawning.
                state.OpenedObjects.Add(targetId);
            }
        }
        if (alreadyOpened) return (true, 0);
        if (oldSymbols is { Length: > 0 })
        {
            foreach (uint symbolId in oldSymbols)
            {
                if (symbolId == 0 || !player.Area.Objects.Has(symbolId)) continue;
                await InvokeMechanicTask(_legionOutputRemoveMethod, "LegionOutput.Remove", null, player, symbolId);
            }
        }
        // Exactly like LegionMonolith.OpenBox: open the existing chest in place via native 0x01bd
        // (ChestAnimations.Open). Never remove/recreate the entity, so the open 3D model stays visible.
        uint openerId = player.Id;
        await InvokeMechanicTask(_legionOutputToAreaMethod, "LegionOutput.ToArea", null, player,
            (Func<Player, Task>)(member => OpenMechanicChestAnimation(member, targetId, openerId)));
        object? placedObj = _legionPlaceBoxMethod.Invoke(null, CoerceArgs(_legionPlaceBoxMethod, [player, encounter, opened!, size]));
        var placed = new List<(uint Id, WorldItemObject Ground, string Log)>();
        CollectPlacedTuples(placedObj, placed);
        if (targetItems is not null)
            foreach (var (_, ground, _) in placed) targetItems.Add(ground.Item);
        bool lootOk = true;
        if (placed.Count > 0)
            lootOk = await PresentMechanicChestLoot(player, placed, _legionOutputToAreaMethod, "LegionOutput.ToArea");
        if (!lootOk)
        {
            DebugLog(FormatAutoOpenFailed("Legion war chest", targetId, GetIntMember(box, "X"), GetIntMember(box, "Y"), "loot presentation failed"));
            return (false, placed.Count);
        }
        return (true, placed.Count);
    }

    object? GetExpeditionState(Player player)
    {
        if (_expeditionEncounter is null || _expeditionStatesField is null || _expeditionStatesTryGetMethod is null) return null;
        if (player.Instance is null) return null;
        try
        {
            object? table = _expeditionStatesField.GetValue(_expeditionEncounter);
            if (table is null) return null;
            object?[] args = [player.Instance, null];
            return _expeditionStatesTryGetMethod.Invoke(table, args) is true ? args[1] : null;
        }
        catch { return null; }
    }

    static HashSet<uint> SnapshotGroundItemIds(Player player, int x, int y, int radius)
    {
        var ids = new HashSet<uint>();
        try
        {
            var ground = player.Instance?.Ground;
            if (ground is null) return ids;
            foreach (var (id, _) in ground.Within(x, y, radius, _ => true)) ids.Add(id);
        }
        catch { }
        return ids;
    }

    static List<Item> CollectNewGroundItems(Player player, int x, int y, int radius, HashSet<uint> before)
    {
        var items = new List<Item>();
        try
        {
            var ground = player.Instance?.Ground;
            if (ground is null) return items;
            foreach (var (id, lying) in ground.Within(x, y, radius, _ => true))
                if (!before.Contains(id) && lying is not null) items.Add(lying.Item);
        }
        catch { }
        return items;
    }

    async Task ProcessExpeditionChestsAutoOpen(Player player, PlayerState state, int radius, double now)
    {
        if (_expeditionEncounter is null || _expeditionDropRewardMethod is null || _expeditionPersistMethod is null
            || _chestOpenMethod is null) return;
        object? expState = GetExpeditionState(player);
        if (expState is null || GetMemberValue(expState, "Gate") is not SemaphoreSlim gate) return;
        var at = player.Walk.Position(now);
        double r2 = (double)radius * radius;
        var targets = new List<(uint Id, int X, int Y, double Dist)>();
        await gate.WaitAsync();
        try
        {
            if (_disposed || player.Closed || player.LeavingArea) return;
            if (GetMemberValue(expState, "Chests") is not IDictionary chests) return;
            uint detonatorId = GetUIntMember(expState, "DetonatorId");
            foreach (DictionaryEntry entry in chests)
            {
                object? chest = entry.Value;
                // Only unearthed, ready chests; the detonator and buried markers are never in state.Chests.
                if (chest is null || !GetBoolMember(chest, "Ready") || GetBoolMember(chest, "Opened")) continue;
                uint id = Convert.ToUInt32(entry.Key ?? 0u, CultureInfo.InvariantCulture);
                if (id == 0 || id == detonatorId || state.OpenedObjects.Contains(id)) continue;
                object? cell = GetMemberValue(chest, "Cell");
                int x = GetIntMember(cell, "Item1"), y = GetIntMember(cell, "Item2");
                double dx = x - at.X, dy = y - at.Y, dist = dx * dx + dy * dy;
                if (dist > r2) continue;
                targets.Add((id, x, y, dist));
            }
        }
        catch { return; }
        finally { gate.Release(); }
        if (targets.Count == 0) return;
        targets.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        foreach (var target in targets)
        {
            if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
            uint targetId = target.Id;
            if (state.OpenedObjects.Contains(targetId) || state.AutoOpenInFlight.Contains(targetId)) continue;
            if (state.AutoOpenRetryAt.TryGetValue(targetId, out double nextAt) && now < nextAt) continue;
            if (!state.AutoOpenInFlight.Add(targetId)) continue;
            state.AutoOpenRetryAt[targetId] = now + 1.0;
            bool opened = false, alreadyOpened = false;
            var targetItems = new List<Item>();
            string? error = null;
            try
            {
                (opened, alreadyOpened, error) = await OpenExpeditionChestInPlace(player, targetId, targetItems);
            }
            catch (Exception e) { error = e.GetBaseException().Message; }
            finally { state.AutoOpenInFlight.Remove(targetId); }
            if (opened)
            {
                state.OpenedObjects.Add(targetId);
                if (!alreadyOpened)
                    DebugLog(FormatAutoOpenOpened("Expedition chest", targetId, target.X, target.Y, targetItems, player));
            }
            else if (!string.IsNullOrEmpty(error))
            {
                DebugLog(FormatAutoOpenFailed("Expedition chest", targetId, target.X, target.Y, error));
            }
        }
    }

    async Task<(bool Opened, bool AlreadyOpened, string? Error)> OpenExpeditionChestInPlace(Player player, uint chestId, List<Item> itemsOut)
    {
        if (_expeditionEncounter is null || _expeditionDropRewardMethod is null || _expeditionPersistMethod is null)
            return (false, false, "expedition binding missing");
        if (_chestOpenMethod is null) return (false, false, "ChestAnimations.Open missing");
        if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return (false, false, "player unavailable");
        object? expState = GetExpeditionState(player);
        if (expState is null || GetMemberValue(expState, "Gate") is not SemaphoreSlim gate) return (false, false, "expedition state missing");
        await gate.WaitAsync();
        bool rewardStarted = false;
        try
        {
            if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return (false, false, "player unavailable");
            expState = GetExpeditionState(player);
            if (expState is null || GetMemberValue(expState, "Chests") is not IDictionary chests) return (false, false, "expedition state missing");
            if (!chests.Contains(chestId)) return (false, false, "chest not found");
            object? chest = chests[chestId];
            if (chest is null) return (false, false, "chest not found");
            if (GetBoolMember(chest, "Opened")) return (true, true, null);
            if (!GetBoolMember(chest, "Ready")) return (false, false, "chest is not unearthed yet");
            if (GetUIntMember(expState, "DetonatorId") == chestId) return (false, false, "refusing detonator");
            object? cell = GetMemberValue(chest, "Cell");
            int x = GetIntMember(cell, "Item1"), y = GetIntMember(cell, "Item2");
            if (!SetMemberValue(chest, "Opened", true)) return (false, false, $"chest Opened flag is not writable at ({x},{y})");
            // Native 0x01bd chest-open animation in place; never Drop/Keep (no 0x02bd removal or entity recreation).
            bool animOk = await TryInvokeMechanicTask(_chestOpenMethod, "ChestAnimations.Open", null, player, chestId, player.Id);
            if (!animOk)
            {
                // Still before any reward call: safe to roll back for a later retry.
                SetMemberValue(chest, "Opened", false);
                return (false, false, "ChestAnimations.Open failed");
            }
            // Match native ExpeditionEncounter.OpenChest -> DropReward exactly: one call owns RollChestRewards,
            // AwardArtifactsToPartyAsync and ground drops. Never invoke AwardArtifactsToPartyAsync separately.
            // Once this call starts the chest is terminal: Opened stays true and the id is cached, so no retry can double-award.
            rewardStarted = true;
            await DropExpeditionRewardsCaptured(player, expState, chest, chestId, x, y, itemsOut);
            return (true, false, null);
        }
        catch (Exception e)
        {
            if (!rewardStarted)
            {
                // Exception happened before reward invocation: roll back the opened flag.
                try
                {
                    if (GetExpeditionState(player) is { } liveState
                        && GetMemberValue(liveState, "Chests") is IDictionary liveChests
                        && liveChests.Contains(chestId) && liveChests[chestId] is { } liveChest)
                        SetMemberValue(liveChest, "Opened", false);
                }
                catch { }
            }
            return (false, false, e.GetBaseException().Message);
        }
        finally
        {
            // Persist like native Interact finally: a saved chest keeps Opened=true across rejoin/reload.
            try
            {
                object? persistState = GetExpeditionState(player);
                if (persistState is not null && _expeditionPersistMethod is not null)
                    _expeditionPersistMethod.Invoke(null, CoerceArgs(_expeditionPersistMethod, [player, persistState]));
            }
            catch (Exception e) { DebugLog($"[AutoOpen] Expedition persist error: {e.GetBaseException().Message}"); }
            gate.Release();
        }
    }

    async Task<bool> DropExpeditionRewardsCaptured(Player player, object expState, object chest, uint chestId, int cx, int cy, List<Item> itemsOut)
    {
        if (_expeditionDropRewardMethod is null) return false;
        try
        {
            var before = SnapshotGroundItemIds(player, cx, cy, 30);
            object? raw = _expeditionDropRewardMethod.Invoke(null, CoerceArgs(_expeditionDropRewardMethod, [player, expState, chest, chestId]));
            switch (raw)
            {
                case Task task: await task; break;
                case ValueTask valueTask: await valueTask; break;
            }
            itemsOut.AddRange(CollectNewGroundItems(player, cx, cy, 30, before));
            return true;
        }
        catch (Exception e)
        {
            // Native DropReward may already have credited artifacts before a later ground-send error.
            // Do not signal failure to the caller: the chest stays Opened and cached so it is never re-awarded.
            DebugLog($"[AutoOpen] Expedition reward error: {e.GetBaseException().Message}");
            return false;
        }
    }

    void ResolveExtendedAutoOpen()
    {
        bool complete = _heistType is not null && _heistEncounter is not null && _heistForMethod is not null && _heistOpenMethod is not null
            && _mirageRealmType is not null && _mirageCachesType is not null && _mirageStatesField is not null
            && _mirageStatesTryGetMethod is not null && _mirageOpenMethod is not null && _mirageSaveMethod is not null
            && _settlersOreType is not null && _settlersEncounter is not null && _settlersOfMethod is not null && _settlersOpenLostShipmentMethod is not null
            && _breachType is not null && _breachTablesType is not null && _breachEncounter is not null
            && _breachOfMethod is not null && _breachAtlasMethod is not null && _breachAreaLevelMethod is not null
            && _breachShowChestMethod is not null && _breachDropRewardsMethod is not null && _breachSetObjectTransitionMethod is not null;
        long nowMs = Environment.TickCount64;
        if (_extendedAutoOpenResolved && (complete || nowMs < _extendedBindRetryAt)) return;
        _extendedAutoOpenResolved = true;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        try
        {
            if (_heistType is null)
                _heistType = FindLoadedType("GameServer.Modules.HeistCache.HeistCacheEncounter")
                    ?? FindTypeInModuleAssembly("heistcache", "GameServer.Modules.HeistCache.HeistCacheEncounter")
                    ?? FindTypeInModuleAssembly("heist", "GameServer.Modules.HeistCache.HeistCacheEncounter")
                    ?? FindLoadedTypeBySimpleName("HeistCacheEncounter");
            if (_heistType is not null)
            {
                _heistForMethod ??= _heistType.GetMethods(flags).FirstOrDefault(m => m.Name == "For" && !m.IsStatic
                    && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Player));
                _heistOpenMethod ??= _heistType.GetMethods(flags).FirstOrDefault(m => m.Name == "Open" && !m.IsStatic
                    && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(Player));
                _heistEncounter ??= FindInstanceInGameEvents(_heistType) ?? FindStaticInstance(_heistType);
            }

            if (_mirageRealmType is null)
                _mirageRealmType = FindLoadedType("LocalExile.Mods.Mirage.MirageRealm")
                    ?? FindTypeInModuleAssembly("mirage", "LocalExile.Mods.Mirage.MirageRealm")
                    ?? FindLoadedTypeBySimpleName("MirageRealm");
            if (_mirageCachesType is null)
                _mirageCachesType = FindLoadedType("LocalExile.Mods.Mirage.MirageCaches")
                    ?? FindTypeInModuleAssembly("mirage", "LocalExile.Mods.Mirage.MirageCaches")
                    ?? FindLoadedTypeBySimpleName("MirageCaches");
            if (_mirageRealmType is not null)
            {
                _mirageStatesField ??= _mirageRealmType.GetField("States", flags);
                if (_mirageStatesTryGetMethod is null && _mirageStatesField is not null)
                    _mirageStatesTryGetMethod = _mirageStatesField.FieldType
                        .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                        .FirstOrDefault(m => m.Name == "TryGetValue" && m.GetParameters().Length == 2 && m.GetParameters()[1].ParameterType.IsByRef);
                _mirageSaveMethod ??= _mirageRealmType.GetMethods(flags).FirstOrDefault(m => m.Name == "Save" && m.IsStatic
                    && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType.Name == "InstanceState");
            }
            if (_mirageCachesType is not null)
                _mirageOpenMethod ??= _mirageCachesType.GetMethods(flags).FirstOrDefault(m => m.Name == "Open" && m.IsStatic
                    && m.GetParameters().Length == 5 && m.GetParameters()[0].ParameterType == typeof(Player));

            if (_settlersOreType is null)
                _settlersOreType = FindLoadedType("GameServer.Modules.Settlers.MapOres.MapOreEncounter")
                    ?? FindTypeInModuleAssembly("settlers", "GameServer.Modules.Settlers.MapOres.MapOreEncounter")
                    ?? FindLoadedTypeBySimpleName("MapOreEncounter");
            if (_settlersOreType is not null)
            {
                _settlersOfMethod ??= _settlersOreType.GetMethods(flags).FirstOrDefault(m => m.Name == "Of" && !m.IsStatic
                    && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Player));
                _settlersDropLootMethod ??= _settlersOreType.GetMethods(flags).FirstOrDefault(m => m.Name == "DropLostShipmentLoot" && m.IsStatic
                    && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(Player));
                _settlersOpenLostShipmentMethod ??= _settlersOreType.GetMethods(flags).FirstOrDefault(m => m.Name == "OpenLostShipment" && !m.IsStatic
                    && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(Player));
                _settlersEncounter ??= FindInstanceInGameEvents(_settlersOreType) ?? FindStaticInstance(_settlersOreType);
            }

            if (_breachType is null)
                _breachType = FindLoadedType("GameServer.Modules.Breach.BreachEncounter")
                    ?? FindTypeInModuleAssembly("breach", "GameServer.Modules.Breach.BreachEncounter")
                    ?? FindLoadedTypeBySimpleName("BreachEncounter");
            if (_breachTablesType is null)
                _breachTablesType = FindLoadedType("GameServer.Modules.Breach.BreachTables")
                    ?? FindTypeInModuleAssembly("breach", "GameServer.Modules.Breach.BreachTables")
                    ?? FindLoadedTypeBySimpleName("BreachTables");
            if (_breachType is not null)
            {
                _breachOfMethod ??= _breachType.GetMethods(flags).FirstOrDefault(m => m.Name == "Of" && !m.IsStatic
                    && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.Name == "InstanceState");
                _breachAtlasMethod ??= _breachType.GetMethods(flags).FirstOrDefault(m => m.Name == "AtlasOf" && m.IsStatic
                    && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(Player));
                _breachSaveMethod ??= _breachType.GetMethods(flags).FirstOrDefault(m => m.Name == "Save" && !m.IsStatic
                    && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType.Name == "InstanceState");
                _breachEncounter ??= FindInstanceInGameEvents(_breachType) ?? FindStaticInstance(_breachType);
                if (_breachRngMethod is null)
                {
                    foreach (var t in new[] { _breachType, _breachTablesType })
                    {
                        if (t is null) continue;
                        _breachRngMethod = t.GetMethods(flags).FirstOrDefault(m => m.Name == "AreaRng" && m.IsStatic
                            && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Player));
                        if (_breachRngMethod is not null) break;
                    }
                    if (_breachRngMethod is null)
                    {
                        try
                        {
                            foreach (var t in _breachType.Assembly.GetTypes())
                            {
                                _breachRngMethod = t.GetMethods(flags).FirstOrDefault(m => m.Name == "AreaRng" && m.IsStatic
                                    && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Player));
                                if (_breachRngMethod is not null) break;
                            }
                        }
                        catch { }
                    }
                }
            }
            if (_breachTablesType is not null)
            {
                _breachAreaLevelMethod ??= _breachTablesType.GetMethods(flags).FirstOrDefault(m => m.Name == "AreaLevel" && m.IsStatic
                    && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Player));
                _breachShowChestMethod ??= _breachTablesType.GetMethods(flags).FirstOrDefault(m => m.Name == "ShowChestOpened" && m.IsStatic
                    && m.GetParameters().Length == 6 && m.GetParameters()[0].ParameterType == typeof(Player));
                _breachDropRewardsMethod ??= _breachTablesType.GetMethods(flags).FirstOrDefault(m => m.Name == "DropBreachChestRewards" && m.IsStatic
                    && m.GetParameters().Length == 8 && m.GetParameters()[0].ParameterType == typeof(Player));
                _breachSetObjectTransitionMethod ??= _breachTablesType.GetMethods(flags).FirstOrDefault(m => m.Name == "SetObjectTransition" && m.IsStatic
                    && m.GetParameters().Length == 4 && m.GetParameters()[0].ParameterType == typeof(Player));
            }
        }
        catch { }
        if (!complete)
        {
            bool nowComplete = _heistType is not null && _heistEncounter is not null && _heistForMethod is not null && _heistOpenMethod is not null
                && _mirageRealmType is not null && _mirageCachesType is not null && _mirageStatesField is not null
                && _mirageStatesTryGetMethod is not null && _mirageOpenMethod is not null && _mirageSaveMethod is not null
                && _settlersOreType is not null && _settlersEncounter is not null && _settlersOfMethod is not null && _settlersOpenLostShipmentMethod is not null
                && _breachType is not null && _breachTablesType is not null && _breachEncounter is not null
                && _breachOfMethod is not null && _breachAtlasMethod is not null && _breachAreaLevelMethod is not null
                && _breachShowChestMethod is not null && _breachDropRewardsMethod is not null && _breachSetObjectTransitionMethod is not null;
            if (!nowComplete) _extendedBindRetryAt = nowMs + 1000;
        }
    }

    async Task ProcessHeistCachesAutoOpen(Player player, PlayerState state, int radius, double now)
    {
        if (_heistEncounter is null || _heistForMethod is null || _heistOpenMethod is null) return;
        object? heistState;
        try { heistState = _heistForMethod.Invoke(_heistEncounter, new object?[] { player }); }
        catch { return; }
        if (heistState is null || GetMemberValue(heistState, "Boxes") is not IEnumerable boxes) return;
        var at = player.Walk.Position(now);
        double r2 = (double)radius * radius;
        var targets = new List<(object Box, uint Id, int X, int Y, double Dist)>();
        try
        {
            foreach (var box in boxes)
            {
                if (box is null || GetMemberValue(box, "Stage") as string != "closed") continue;
                uint id = GetUIntMember(box, "Id");
                if (id == 0 || state.OpenedObjects.Contains(id) || state.AutoOpenInFlight.Contains(id)) continue;
                object? cell = GetMemberValue(box, "Cell");
                int x = GetIntMember(cell, "Item1"), y = GetIntMember(cell, "Item2");
                double dx = x - at.X, dy = y - at.Y, dist = dx * dx + dy * dy;
                if (dist <= r2) targets.Add((box, id, x, y, dist));
            }
        }
        catch { return; }
        if (targets.Count == 0) return;
        targets.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        foreach (var target in targets)
        {
            if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
            if (state.OpenedObjects.Contains(target.Id) || state.AutoOpenInFlight.Contains(target.Id)) continue;
            if (state.AutoOpenRetryAt.TryGetValue(target.Id, out double nextAt) && now < nextAt) continue;
            if (!state.AutoOpenInFlight.Add(target.Id)) continue;
            state.AutoOpenRetryAt[target.Id] = now + 1.0;
            var before = SnapshotGroundItemIds(player, target.X, target.Y, 30);
            bool opened = false;
            try
            {
                opened = await TryInvokeMechanicTask(_heistOpenMethod, "HeistCacheEncounter.Open", _heistEncounter, player, target.Box, heistState);
            }
            catch (Exception e) { DebugLog(FormatAutoOpenFailed("Heist Smuggler's Cache", target.Id, target.X, target.Y, e.GetBaseException().Message)); }
            finally { state.AutoOpenInFlight.Remove(target.Id); }
            if (opened)
            {
                state.OpenedObjects.Add(target.Id);
                var items = CollectNewGroundItems(player, target.X, target.Y, 30, before);
                DebugLog(FormatAutoOpenOpened("Heist Smuggler's Cache", target.Id, target.X, target.Y, items, player));
            }
        }
    }

    async Task ProcessMirageCachesAutoOpen(Player player, PlayerState state, int radius, double now)
    {
        if (_mirageRealmType is null || _mirageStatesField is null || _mirageStatesTryGetMethod is null
            || _mirageOpenMethod is null || _mirageSaveMethod is null) return;
        object? mirageState;
        try
        {
            object? table = _mirageStatesField.GetValue(null);
            if (table is null) return;
            object?[] args = [player.Instance, null];
            if (_mirageStatesTryGetMethod.Invoke(table, args) is not true) return;
            mirageState = args[1];
        }
        catch { return; }
        if (mirageState is null || GetMemberValue(mirageState, "Caches") is not IEnumerable caches) return;
        var at = player.Walk.Position(now);
        double r2 = (double)radius * radius;
        var targets = new List<(object Cache, object Obj, string Kind, int Tier, uint Id, int X, int Y, double Dist)>();
        try
        {
            lock (caches)
            {
                foreach (var cache in caches)
                {
                    if (cache is null || GetBoolMember(cache, "Opened")) continue;
                    object? obj = GetMemberValue(cache, "Object");
                    if (obj is null || GetBoolMember(obj, "Opened") || GetBoolMember(obj, "Removed")) continue;
                    uint id = GetUIntMember(obj, "Id");
                    if (id == 0 || state.OpenedObjects.Contains(id) || state.AutoOpenInFlight.Contains(id)) continue;
                    int x = GetIntMember(obj, "X"), y = GetIntMember(obj, "Y");
                    double dx = x - at.X, dy = y - at.Y, dist = dx * dx + dy * dy;
                    if (dist > r2) continue;
                    string kind = GetMemberValue(cache, "Kind") as string ?? "Currency";
                    int tier = Math.Clamp(GetIntMember(cache, "Tier"), 1, 3);
                    targets.Add((cache, obj, kind, tier, id, x, y, dist));
                }
            }
        }
        catch { return; }
        if (targets.Count == 0) return;
        targets.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        foreach (var target in targets)
        {
            if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
            if (state.OpenedObjects.Contains(target.Id) || state.AutoOpenInFlight.Contains(target.Id)) continue;
            if (state.AutoOpenRetryAt.TryGetValue(target.Id, out double nextAt) && now < nextAt) continue;
            if (!state.AutoOpenInFlight.Add(target.Id)) continue;
            state.AutoOpenRetryAt[target.Id] = now + 1.0;
            var before = SnapshotGroundItemIds(player, target.X, target.Y, 30);
            bool opened = false;
            try
            {
                object cache = target.Cache;
                object? cacheState = mirageState;
                Action onOpened = () =>
                {
                    SetMemberValue(cache, "Opened", true);
                    try
                    {
                        if (_mirageSaveMethod is not null && cacheState is not null)
                            _mirageSaveMethod.Invoke(null, CoerceArgs(_mirageSaveMethod, [player.Instance, cacheState]));
                    }
                    catch (Exception e) { DebugLog($"[AutoOpen] Mirage cache persist error: {e.GetBaseException().Message}"); }
                };
                opened = await TryInvokeMechanicTask(_mirageOpenMethod, "MirageCaches.Open", null,
                    player, target.Obj, target.Kind, target.Tier, onOpened);
            }
            catch (Exception e) { DebugLog(FormatAutoOpenFailed("Mirage Djinn's Cache", target.Id, target.X, target.Y, e.GetBaseException().Message)); }
            finally { state.AutoOpenInFlight.Remove(target.Id); }
            if (opened)
            {
                state.OpenedObjects.Add(target.Id);
                // 0x01bd opens the model; Transitionable=2 fades the stale nameplate/closed stub without 0x02bd entity removal.
                int transitionIndex = ComponentIndex(target.Obj, "Transitionable");
                if (transitionIndex >= 0)
                {
                    try
                    {
                        await Game.SendWorldRecord(player, target.Id, InstanceEntities.TransitionableUpdate(target.Id, (byte)transitionIndex, 2),
                            $"0x02bc Mirage cache 0x{target.Id:x} Transitionable=2");
                    }
                    catch (Exception e) { DebugLog($"[AutoOpen] Mirage cache transition error: {e.GetBaseException().Message}"); }
                }
                var items = CollectNewGroundItems(player, target.X, target.Y, 30, before);
                DebugLog(FormatAutoOpenOpened("Mirage Djinn's Cache", target.Id, target.X, target.Y, items, player));
            }
        }
    }

    async Task ProcessSettlersShipmentsAutoOpen(Player player, PlayerState state, int radius, double now)
    {
        if (_settlersEncounter is null || _settlersOfMethod is null || _settlersOpenLostShipmentMethod is null) return;
        object? oreState;
        try { oreState = _settlersOfMethod.Invoke(_settlersEncounter, new object?[] { player }); }
        catch { return; }
        if (oreState is null || GetMemberValue(oreState, "Nodes") is not IEnumerable nodes) return;
        var at = player.Walk.Position(now);
        double r2 = (double)radius * radius;
        var targets = new List<(object Node, uint Id, int X, int Y, double Dist)>();
        try
        {
            foreach (var node in nodes)
            {
                if (node is null || GetIntMember(node, "Kind") != 6 || GetIntMember(node, "Stage") != 0) continue; // LostShipment, Ready
                uint id = GetUIntMember(node, "PrimaryId");
                if (id == 0 || state.OpenedObjects.Contains(id) || state.AutoOpenInFlight.Contains(id)) continue;
                int x = GetIntMember(node, "X"), y = GetIntMember(node, "Y");
                double dx = x - at.X, dy = y - at.Y, dist = dx * dx + dy * dy;
                if (dist <= r2) targets.Add((node, id, x, y, dist));
            }
        }
        catch { return; }
        if (targets.Count == 0) return;
        targets.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        foreach (var target in targets)
        {
            if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
            if (state.OpenedObjects.Contains(target.Id) || state.AutoOpenInFlight.Contains(target.Id)) continue;
            if (state.AutoOpenRetryAt.TryGetValue(target.Id, out double nextAt) && now < nextAt) continue;
            if (!state.AutoOpenInFlight.Add(target.Id)) continue;
            state.AutoOpenRetryAt[target.Id] = now + 1.0;
            var before = SnapshotGroundItemIds(player, target.X, target.Y, 40);
            try
            {
                // Native OpenLostShipment: Stage=Claimed, replaces the closed chest with a fresh Opened=true
                // object (new PrimaryId), drops loot and plays the native open clip, so no closed stub remains.
                await InvokeMechanicTask(_settlersOpenLostShipmentMethod, "MapOreEncounter.OpenLostShipment",
                    _settlersEncounter, player, oreState, target.Node);
                if (GetIntMember(target.Node, "Stage") != 0)
                {
                    state.OpenedObjects.Add(target.Id);
                    var items = CollectNewGroundItems(player, target.X, target.Y, 40, before);
                    DebugLog(FormatAutoOpenOpened("Settlers Lost Shipment", target.Id, target.X, target.Y, items, player));
                }
            }
            catch (Exception e) { DebugLog(FormatAutoOpenFailed("Settlers Lost Shipment", target.Id, target.X, target.Y, e.GetBaseException().Message)); }
            finally { state.AutoOpenInFlight.Remove(target.Id); }
        }
    }

    async Task ProcessBreachCoffersAutoOpen(Player player, PlayerState state, int radius, double now)
    {
        if (_breachEncounter is null || _breachOfMethod is null || _breachAtlasMethod is null
            || _breachAreaLevelMethod is null || _breachShowChestMethod is null || _breachDropRewardsMethod is null) return;
        object? encounter;
        try { encounter = _breachOfMethod.Invoke(_breachEncounter, new object?[] { player.Instance }); }
        catch { return; }
        if (encounter is null || GetMemberValue(encounter, "Gate") is not SemaphoreSlim gate) return;
        var at = player.Walk.Position(now);
        double r2 = (double)radius * radius;
        var targets = new List<(object Chest, uint Id, int X, int Y, float Rot, string Model, bool IsLarge, double Dist)>();
        await gate.WaitAsync();
        try
        {
            if (_disposed || player.Closed || player.LeavingArea) return;
            if (GetMemberValue(encounter, "Breaches") is not IEnumerable breaches) return;
            foreach (var breach in breaches)
            {
                if (breach is null || GetMemberValue(breach, "Chests") is not IEnumerable chests) continue;
                foreach (var chest in chests)
                {
                    if (chest is null || !GetBoolMember(chest, "Created") || GetBoolMember(chest, "Opened")) continue;
                    uint id = GetUIntMember(chest, "Id");
                    if (id == 0 || state.OpenedObjects.Contains(id) || state.AutoOpenInFlight.Contains(id)) continue;
                    int x = GetIntMember(chest, "X"), y = GetIntMember(chest, "Y");
                    double dx = x - at.X, dy = y - at.Y, dist = dx * dx + dy * dy;
                    if (dist > r2) continue;
                    float rot = Convert.ToSingle(GetMemberValue(chest, "Rotation") ?? 0f, CultureInfo.InvariantCulture);
                    string model = GetMemberValue(chest, "Model") as string ?? "Metadata/Chests/Breach/BreachBoxChest01";
                    targets.Add((chest, id, x, y, rot, model, GetBoolMember(chest, "IsLarge"), dist));
                }
            }
        }
        catch { return; }
        finally { gate.Release(); }
        if (targets.Count == 0) return;
        targets.Sort((a, b) => a.Dist.CompareTo(b.Dist));
        foreach (var target in targets)
        {
            if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
            if (state.OpenedObjects.Contains(target.Id) || state.AutoOpenInFlight.Contains(target.Id)) continue;
            if (state.AutoOpenRetryAt.TryGetValue(target.Id, out double nextAt) && now < nextAt) continue;
            if (!state.AutoOpenInFlight.Add(target.Id)) continue;
            state.AutoOpenRetryAt[target.Id] = now + 1.0;
            var before = SnapshotGroundItemIds(player, target.X, target.Y, 30);
            bool committed = false;
            await gate.WaitAsync();
            try
            {
                if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) continue;
                object chest = target.Chest;
                if (!GetBoolMember(chest, "Created") || GetBoolMember(chest, "Opened")) continue;
                if (GetUIntMember(chest, "Id") != target.Id) continue;
                object? atlas = _breachAtlasMethod.Invoke(null, new object?[] { player, encounter });
                object? rng = _breachRngMethod?.Invoke(null, new object?[] { player })
                    ?? new Random(HashCode.Combine(player.Seed, target.Id, 0x42726561));
                object? levelObj = _breachAreaLevelMethod.Invoke(null, new object?[] { player });
                if (atlas is null || levelObj is null) continue;
                int level = Convert.ToInt32(levelObj, CultureInfo.InvariantCulture);
                if (!SetMemberValue(chest, "Opened", true)) continue;
                committed = true;
                bool shown = await TryInvokeMechanicTask(_breachShowChestMethod, "BreachTables.ShowChestOpened", null,
                    player, target.Id, target.X, target.Y, target.Rot, target.Model);
                if (!shown)
                {
                    SetMemberValue(chest, "Opened", false);
                    committed = false;
                    DebugLog(FormatAutoOpenFailed("Breach Grasping Coffer", target.Id, target.X, target.Y, "ShowChestOpened failed"));
                    continue;
                }
                if (_breachSetObjectTransitionMethod is not null)
                    await TryInvokeMechanicTask(_breachSetObjectTransitionMethod, "BreachTables.SetObjectTransition", null,
                        player, target.Id, "Metadata/Chests/Breach/BrequelChestBase", (byte)2);
                state.OpenedObjects.Add(target.Id);
                await InvokeMechanicTask(_breachDropRewardsMethod, "BreachTables.DropBreachChestRewards", null,
                    player, (target.X, target.Y), level, atlas, rng, 0, target.IsLarge, false);
                var items = CollectNewGroundItems(player, target.X, target.Y, 30, before);
                DebugLog(FormatAutoOpenOpened("Breach Grasping Coffer", target.Id, target.X, target.Y, items, player));
            }
            catch (Exception e)
            {
                DebugLog(FormatAutoOpenFailed("Breach Grasping Coffer", target.Id, target.X, target.Y, e.GetBaseException().Message));
            }
            finally
            {
                if (committed && _breachSaveMethod is not null)
                {
                    try { _breachSaveMethod.Invoke(_breachEncounter, CoerceArgs(_breachSaveMethod, [player.Instance, encounter])); }
                    catch (Exception e) { DebugLog($"[AutoOpen] Breach persist error: {e.GetBaseException().Message}"); }
                }
                state.AutoOpenInFlight.Remove(target.Id);
                gate.Release();
            }
        }
    }

    static string FormatAutoOpenFailed(string mechanic, uint id, int x, int y, string reason)
    {
        string clean = (reason ?? "unknown error").Replace('\r', ' ').Replace('\n', ' ');
        return $"[AutoOpen] {mechanic} 0x{id:x} failed at ({x},{y}): {clean}";
    }

    static string FormatAutoOpenOpened(string mechanic, uint id, int x, int y, IReadOnlyList<Item> items, Player player)
    {
        var catalog = Game.ItemsFor(player);
        var parts = new List<string>(items.Count);
        foreach (var item in items) parts.Add(FormatLootItem(item, catalog));
        return $"[AutoOpen] {mechanic} 0x{id:x} opened in-place at ({x},{y}), items={parts.Count} [{string.Join(", ", parts)}]";
    }

    static string FormatLootItem(Item item, ItemCatalog catalog)
    {
        ItemCatalog.BaseType? type = null;
        try { type = catalog.ByHash(item.TypeHash); } catch { }
        string name = !string.IsNullOrWhiteSpace(type?.Name) ? type!.Name
            : !string.IsNullOrWhiteSpace(type?.Id) ? type!.Id
            : $"Item 0x{item.TypeHash:x}";
        int stack = Math.Max(1, (int)item.StackSize);
        bool stackable = stack > 1 || (type?.MaxStack ?? 1) > 1;
        string rarity = item.Rarity switch
        {
            ItemRarity.Unique => "Unique",
            ItemRarity.Rare => "Rare",
            ItemRarity.Magic => "Magic",
            _ => "",
        };
        if (stackable) return rarity.Length > 0 ? $"{rarity} {name} x{stack}" : $"{name} x{stack}";
        if (rarity.Length > 0) return $"{rarity} {name}";
        string cls = type?.Class ?? "";
        bool equipment = cls.Contains("Armour", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Weapon", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Shield", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Quiver", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Belt", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Ring", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Amulet", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Helmet", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Glove", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Boot", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Sword", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Axe", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Mace", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Bow", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Wand", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Claw", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Dagger", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Staff", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Sceptre", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Jewel", StringComparison.OrdinalIgnoreCase);
        return equipment ? $"Normal {name}" : name;
    }

    void RemoveBlightBlocker(Player player, uint id)
    {
        if (_blightMembersMethod is null) return;
        try
        {
            if (_blightMembersMethod.Invoke(null, new object?[] { player }) is not IEnumerable members) return;
            foreach (object? member in members)
                if (member is Player p) p.RemoveBlocker(id);
        }
        catch { }
    }

    static int ComponentIndex(object? info, string component)
    {
        if (info is null || GetMemberValue(info, "Components") is not IEnumerable components) return -1;
        int index = 0;
        foreach (object? item in components)
        {
            if (item as string == component) return index;
            index++;
        }
        return -1;
    }

    static void CollectPlacedTuples(object? placedObj, List<(uint Id, WorldItemObject Ground, string Log)> placed)
    {
        if (placedObj is not IEnumerable list) return;
        foreach (object? entry in list)
        {
            if (entry is null) continue;
            uint id = Convert.ToUInt32(GetMemberValue(entry, "Item1") ?? 0u, CultureInfo.InvariantCulture);
            if (id == 0 || GetMemberValue(entry, "Item2") is not WorldItemObject ground) continue;
            placed.Add((id, ground, GetMemberValue(entry, "Item3") as string ?? "mechanic chest drop"));
        }
    }

    Task OpenMechanicChestAnimation(Player member, uint id, uint openerId) =>
        _chestOpenMethod is null ? Task.CompletedTask
            : InvokeMechanicTask(_chestOpenMethod, "ChestAnimations.Open", null, member, id, openerId);

    Task PlayMechanicChestAnimation(Player member, uint id, int clip) =>
        _chestPlayOpenMethod is null ? Task.CompletedTask
            : InvokeMechanicTask(_chestPlayOpenMethod, "ChestAnimations.PlayOpen", null, member, id, clip);

    static async Task PresentGroundItems(Player viewer, IReadOnlyList<(uint Id, WorldItemObject Ground, string Log)> placed)
    {
        foreach (var (id, ground, log) in placed)
            await Game.SendGroundItem(viewer, id, ground, log, justDropped: true);
    }

    static Delegate? CreateChestDropCallback(Type delegateType, IReadOnlyList<(uint Id, WorldItemObject Ground, string Log)> placed, Action? onSent = null)
    {
        Func<Player, Task> asyncCallback = viewer => { onSent?.Invoke(); return PresentGroundItems(viewer, placed); };
        if (delegateType == typeof(Func<Player, Task>)) return asyncCallback;
        if (delegateType == typeof(Func<Player, ValueTask>))
        {
            async ValueTask SendAsync(Player viewer) => await asyncCallback(viewer);
            return new Func<Player, ValueTask>(SendAsync);
        }
        if (delegateType == typeof(Action<Player>))
            return new Action<Player>(viewer => _ = asyncCallback(viewer));
        return null;
    }

    async Task<bool> PresentMechanicChestLoot(Player player, IReadOnlyList<(uint Id, WorldItemObject Ground, string Log)> placed,
        MethodInfo? broadcastMethod, string broadcastLabel)
    {
        if (placed.Count == 0) return true;
        if (_chestDropAfterOpenMethod is not null)
        {
            ParameterInfo[] parameters = _chestDropAfterOpenMethod.GetParameters();
            if (parameters.Length >= 3 && CreateChestDropCallback(parameters[2].ParameterType, placed, () => { }) is { } callback)
            {
                // Exactly like BlightChests.UseChest / LegionMonolith.OpenBox: hand the ground-item presentation
                // to ChestAnimations.DropAfterOpen (it schedules the callback for the next frame). Treat a
                // successful invocation as delivered; only fall back when the method is missing or throws.
                try
                {
                    object? result = _chestDropAfterOpenMethod.Invoke(null,
                        CoerceArgs(_chestDropAfterOpenMethod, [player, _chestDropDelaySeconds, callback]));
                    switch (result)
                    {
                        case Task<bool> boolTask: await boolTask; break;
                        case Task task: await task; break;
                        case ValueTask<bool> boolValueTask: await boolValueTask; break;
                        case ValueTask valueTask: await valueTask; break;
                    }
                    return true;
                }
                catch (Exception e)
                {
                    DebugLog($"[AutoOpen] ChestAnimations.DropAfterOpen error: {e.GetBaseException().Message}");
                }
            }
        }
        // DropAfterOpen missing, threw, or its callback never fired: deliver the ground items through the
        // module's area sender, and if nobody was reached fall back to sending directly to the opener.
        int delivered = 0;
        if (broadcastMethod is not null)
        {
            try
            {
                object? result = broadcastMethod.Invoke(null, CoerceArgs(broadcastMethod,
                    [player, (Func<Player, Task>)(async member =>
                    {
                        await PresentGroundItems(member, placed);
                        delivered = 1;
                    })]));
                if (result is Task<bool> boolTask) await boolTask;
                else if (result is Task task) await task;
            }
            catch (Exception e)
            {
                DebugLog($"[AutoOpen] {broadcastLabel} loot send error: {e.GetBaseException().Message}");
            }
            if (delivered > 0) return true;
        }
        try
        {
            await PresentGroundItems(player, placed);
            return true;
        }
        catch (Exception e)
        {
            DebugLog($"[AutoOpen] loot direct send error: {e.GetBaseException().Message}");
            return false;
        }
    }

    static object?[] CoerceArgs(MethodInfo method, object?[] args)
    {
        ParameterInfo[] parameters = method.GetParameters();
        int count = Math.Max(args.Length, parameters.Length);
        var coerced = new object?[count];
        for (int i = 0; i < count; i++)
        {
            if (i >= args.Length)
            {
                ParameterInfo optional = parameters[i];
                coerced[i] = optional.HasDefaultValue && optional.DefaultValue is not DBNull
                    ? optional.DefaultValue
                    : (optional.ParameterType.IsValueType ? Activator.CreateInstance(optional.ParameterType) : null);
                continue;
            }
            object? arg = args[i];
            Type parameterType = i < parameters.Length ? parameters[i].ParameterType : typeof(object);
            if (arg is null || parameterType.IsInstanceOfType(arg))
            {
                coerced[i] = arg;
                continue;
            }
            Type targetType = Nullable.GetUnderlyingType(parameterType) ?? parameterType;
            try
            {
                coerced[i] = targetType.IsEnum
                    ? Enum.ToObject(targetType, arg)
                    : Convert.ChangeType(arg, targetType, CultureInfo.InvariantCulture);
            }
            catch { coerced[i] = arg; }
        }
        return coerced;
    }

    async Task<bool> TryInvokeMechanicTask(MethodInfo? method, string label, object? target, params object?[] args)
    {
        if (method is null)
        {
            DebugLog($"[AutoOpen] Missing server method: {label}");
            return false;
        }
        try
        {
            object? result = method.Invoke(target, CoerceArgs(method, args));
            switch (result)
            {
                case bool ok: return ok;
                case Task<bool> boolTask: return await boolTask;
                case Task task: await task; return true;
                case ValueTask<bool> boolValueTask: return await boolValueTask;
                case ValueTask valueTask: await valueTask; return true;
                default: return true;
            }
        }
        catch (Exception e)
        {
            DebugLog($"[AutoOpen] {label} error: {e.GetBaseException().Message}");
            return false;
        }
    }

    async Task InvokeMechanicTask(MethodInfo? method, string label, object? target, params object?[] args)
    {
        if (method is null)
        {
            DebugLog($"[AutoOpen] Missing server method: {label}");
            return;
        }
        try
        {
            object? result = method.Invoke(target, CoerceArgs(method, args));
            switch (result)
            {
                case Task<bool> boolTask: await boolTask; break;
                case Task task: await task; break;
                case ValueTask<bool> boolValueTask: await boolValueTask; break;
                case ValueTask valueTask: await valueTask; break;
            }
        }
        catch (Exception e)
        {
            DebugLog($"[AutoOpen] {label} error: {e.GetBaseException().Message}");
        }
    }

    object? GetBlightRun(Player player)
    {
        if (_blightEncounter is null || _blightOfMethod is null) return null;
        try { return _blightOfMethod.Invoke(_blightEncounter, new object?[] { player }); }
        catch { return null; }
    }

    static bool BlightChestOpened(object? run, uint id)
    {
        try
        {
            if (run is null || GetMemberValue(run, "Defences") is not IEnumerable defences) return false;
            foreach (var d in defences)
            {
                if (d is null || GetMemberValue(d, "Chests") is not IDictionary chests) continue;
                foreach (DictionaryEntry entry in chests)
                {
                    object? c = entry.Value;
                    if (c is null) continue;
                    uint cid = Convert.ToUInt32(GetMemberValue(c, "Id") ?? entry.Key ?? 0u, CultureInfo.InvariantCulture);
                    if (cid == id) return GetBoolMember(c, "Opened");
                }
            }
        }
        catch { }
        return false;
    }

    bool LegionBoxOpened(Player player, uint id)
    {
        if (_legionModule is null || _legionAllOfMethod is null) return false;
        try
        {
            if (_legionAllOfMethod.Invoke(null, new object?[] { _legionModule, player }) is not Array all) return false;
            foreach (var encounter in all)
            {
                if (encounter is null || GetMemberValue(encounter, "Boxes") is not IEnumerable boxes) continue;
                foreach (var box in boxes)
                {
                    if (box is null) continue;
                    uint bid = Convert.ToUInt32(GetMemberValue(box, "Id") ?? 0u, CultureInfo.InvariantCulture);
                    if (bid == id) return GetBoolMember(box, "Opened");
                }
            }
        }
        catch { }
        return false;
    }

    static object? CreateObjectUse(MethodInfo useMethod, uint targetId)
    {
        try
        {
            Type useType = useMethod.GetParameters()[1].ParameterType;
            object? use = Activator.CreateInstance(useType);
            return use is not null && SetMemberValue(use, "TargetId", targetId) ? use : null;
        }
        catch { return null; }
    }

    static Type? FindLoadedType(string fullName)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                var type = asm.GetType(fullName, throwOnError: false);
                if (type is not null) return type;
            }
            catch { }
        }
        return null;
    }

    static Type? FindLoadedTypeBySimpleName(string simpleName)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.IsDynamic) continue;
            Type?[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types ?? []; }
            catch { continue; }
            foreach (var type in types)
                if (type is not null && type.Name == simpleName) return type;
        }
        return null;
    }

    static object? GetStaticMemberValue(Type? type, string name)
    {
        if (type is null) return null;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        try
        {
            var prop = type.GetProperty(name, flags);
            if (prop is not null && prop.GetIndexParameters().Length == 0) return prop.GetValue(null);
            var field = type.GetField(name, flags);
            if (field is not null) return field.GetValue(null);
        }
        catch { }
        return null;
    }

    /// <summary>Walks every static event/hook storage member of GameEvents (not only ObjectUse),
    /// expands MulticastDelegate.GetInvocationList() and closure/display-class instance fields
    /// to yield every reachable object (delegates, targets, closures, captured module instances).</summary>
    static IEnumerable<object> EnumerateGameEventGraph()
    {
        const BindingFlags staticFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<(object Value, int Depth)>();
        void Enqueue(object? value, int depth)
        {
            if (value is null) return;
            Type t = value.GetType();
            if (t.IsPrimitive || value is string || value is Type || value is MemberInfo || value is Assembly || value is Module) return;
            if (!t.IsValueType && !seen.Add(value)) return;
            queue.Enqueue((value, depth));
        }
        try
        {
            foreach (var field in typeof(GameEvents).GetFields(staticFlags))
            {
                object? value; try { value = field.GetValue(null); } catch { continue; }
                Enqueue(value, 0);
            }
            foreach (var prop in typeof(GameEvents).GetProperties(staticFlags))
            {
                if (prop.GetIndexParameters().Length != 0) continue;
                object? value; try { value = prop.GetValue(null); } catch { continue; }
                Enqueue(value, 0);
            }
        }
        catch { }
        int visited = 0;
        while (queue.Count > 0 && visited++ < 8192)
        {
            var (value, depth) = queue.Dequeue();
            yield return value;
            if (value is Delegate del)
            {
                Delegate[] invocations;
                try { invocations = del.GetInvocationList(); } catch { invocations = [del]; }
                foreach (var inv in invocations)
                {
                    if (!ReferenceEquals(inv, del)) yield return inv;
                    if (inv.Target is { } target) Enqueue(target, depth + 1);
                }
                continue;
            }
            if (depth >= 8) continue;
            Type type = value.GetType();
            if (value is IDictionary dict)
            {
                int n = 0;
                foreach (DictionaryEntry entry in dict)
                {
                    if (++n > 512) break;
                    Enqueue(entry.Key, depth + 1);
                    Enqueue(entry.Value, depth + 1);
                }
                continue;
            }
            if (value is IEnumerable seq)
            {
                int n = 0;
                foreach (object? item in seq)
                {
                    if (++n > 512) break;
                    Enqueue(item, depth + 1);
                }
                continue;
            }
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                object? child; try { child = field.GetValue(value); } catch { continue; }
                if (child is null) continue;
                Type ct = child.GetType();
                if (child is Delegate || child is IEnumerable || child is IDictionary
                    || (!ct.IsPrimitive && !ct.IsEnum && !ct.IsValueType && child is not string))
                    Enqueue(child, depth + 1);
            }
        }
    }

    static object? FindInstanceInGameEvents(Type targetType)
    {
        try
        {
            foreach (var obj in EnumerateGameEventGraph())
                if (targetType.IsInstanceOfType(obj)) return obj;
        }
        catch { }
        return null;
    }

    static object? FindStaticInstance(Type targetType)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        try
        {
            foreach (var field in targetType.GetFields(flags))
            {
                object? value; try { value = field.GetValue(null); } catch { continue; }
                if (value is not null && targetType.IsInstanceOfType(value)) return value;
            }
            foreach (var prop in targetType.GetProperties(flags))
            {
                if (prop.GetIndexParameters().Length != 0) continue;
                object? value; try { value = prop.GetValue(null); } catch { continue; }
                if (value is not null && targetType.IsInstanceOfType(value)) return value;
            }
        }
        catch { }
        return null;
    }

    static bool IsModuleContextValue(object? value)
    {
        if (value is null) return false;
        Type t = value.GetType();
        if (t.Name == "IModuleContext" || t.FullName == "GameServer.Modding.IModuleContext") return true;
        try
        {
            foreach (var i in t.GetInterfaces())
                if (i.Name == "IModuleContext") return true;
        }
        catch { }
        return false;
    }

    static object? FindLegionModuleFromHooks()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        try
        {
            foreach (var obj in EnumerateGameEventGraph())
            {
                string? fullName = obj.GetType().FullName;
                if (fullName is null || !fullName.StartsWith("GameServer.Modules.Legion.", StringComparison.Ordinal)) continue;
                if (IsModuleContextValue(obj)) return obj;
                foreach (var field in obj.GetType().GetFields(flags))
                {
                    object? value; try { value = field.GetValue(obj); } catch { continue; }
                    if (IsModuleContextValue(value)) return value;
                }
                foreach (var prop in obj.GetType().GetProperties(flags))
                {
                    if (prop.GetIndexParameters().Length != 0) continue;
                    object? value; try { value = prop.GetValue(obj); } catch { continue; }
                    if (IsModuleContextValue(value)) return value;
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>Reads the per-area object lists (Chests/Doors/Boxes/Monoliths) from the
    /// server's Store accessors, without SnapshotCreates() and without parsing creation packets.</summary>
    static void CollectAreaObjects(StoreRef? store, object instance, string listName, string category,
        List<AutoOpenCandidate> candidates, int px, int py, int radiusSq, HashSet<uint> opened)
    {
        if (store is null) return;
        object? area = null;
        try { area = store.GetArea(instance); } catch { }
        if (area is null) return;
        // The lists are public fields on the server's per-area classes; fall back to properties.
        if (GetMemberValue(area, listName) is not IEnumerable list) return;
        foreach (var obj in list)
        {
            try
            {
                if (obj is null) continue;
                uint id = Convert.ToUInt32(GetMemberValue(obj, "Id") ?? 0u);
                if (id == 0 || opened.Contains(id)) continue;
                int x = Convert.ToInt32(GetMemberValue(obj, "X") ?? 0);
                int y = Convert.ToInt32(GetMemberValue(obj, "Y") ?? 0);
                int dx = x - px, dy = y - py;
                if (dx * dx + dy * dy > radiusSq) continue;
                string name = category switch { "chest" or "door" or "strongbox" => "Type", _ => "Variety" };
                string meta = GetMemberValue(obj, name) as string ?? "";
                if (id == 0) continue;
                candidates.Add(new AutoOpenCandidate(id, meta, x, y, category, obj));
            }
            catch { }
        }
    }

    static object? GetMemberValue(object target, string name)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var type = target.GetType();
        var prop = type.GetProperty(name, flags);
        if (prop is not null && prop.GetIndexParameters().Length == 0) return prop.GetValue(target);
        var field = type.GetField(name, flags);
        if (field is not null) return field.GetValue(target);
        var method = type.GetMethod(name, flags, null, Type.EmptyTypes, null);
        return method is not null && method.ReturnType != typeof(void) ? method.Invoke(target, null) : null;
    }

    static bool SetMemberValue(object target, string name, object? value)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var type = target.GetType();
        try
        {
            var prop = type.GetProperty(name, flags);
            if (prop?.SetMethod is not null)
            {
                Type targetType = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
                object? converted = value is not null && !targetType.IsInstanceOfType(value)
                    ? Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture)
                    : value;
                prop.SetValue(target, converted);
                return true;
            }
            var field = type.GetField(name, flags) ?? type.GetField($"<{name}>k__BackingField", flags);
            if (field is not null && !field.IsInitOnly)
            {
                Type targetType = Nullable.GetUnderlyingType(field.FieldType) ?? field.FieldType;
                object? converted = value is not null && !targetType.IsInstanceOfType(value)
                    ? Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture)
                    : value;
                field.SetValue(target, converted);
                return true;
            }
        }
        catch { }
        return false;
    }

    static int GetIntMember(object? target, string name)
    {
        if (target is null) return 0;
        try { return Convert.ToInt32(GetMemberValue(target, name) ?? 0, CultureInfo.InvariantCulture); }
        catch { return 0; }
    }

    static uint GetUIntMember(object? target, string name)
    {
        if (target is null) return 0;
        try { return Convert.ToUInt32(GetMemberValue(target, name) ?? 0u, CultureInfo.InvariantCulture); }
        catch { return 0; }
    }

    static bool GetBoolMember(object? target, string name)
    {
        if (target is null) return false;
        try { return Convert.ToBoolean(GetMemberValue(target, name) ?? false, CultureInfo.InvariantCulture); }
        catch { return false; }
    }

    static bool IsAutoOpenTerminal(string category, object? source) => category switch
    {
        "strongbox" => GetIntMember(source, "Phase") != 0,
        "essence" => GetIntMember(source, "Stage") >= 4,
        _ => true
    };

    async Task<bool> OpenCampaignDoorDirect(Player player, AutoOpenCandidate candidate)
    {
        if (player.Instance is null || candidate.Source is null) return false;
        ResolveCampaignDoorApi();
        if (_doorsStore is null || _campaignDoorOpenLocked is null || _campaignDoorSupported is null) return false;
        object? area = null;
        try { area = _doorsStore.GetArea(player.Instance); } catch { }
        if (area is null) return false;
        string type = GetMemberValue(candidate.Source, "Type") as string ?? candidate.MetadataPath;
        if (string.IsNullOrEmpty(type) || !_campaignDoorSupported.Contains(type)) return false;
        object? def = _campaignDoorSupported[type];
        if (def is null) return false;
        try
        {
            object? result = _campaignDoorOpenLocked.Invoke(null, new object?[] { player, area, candidate.Source, def });
            if (result is Task task) await task;
            return true;
        }
        catch (Exception e)
        {
            DebugLog($"[AutoOpen] Door 0x{candidate.Id:x} failed at ({candidate.X},{candidate.Y}): {e.GetBaseException().Message}");
            return false;
        }
    }

    async Task ProcessCampaignDoorsAutoOpen(Player player, PlayerState state, int radius, double now)
    {
        if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (state.AutoOpenCandidates.Count == 0 || !Settings().AutoOpen.AutoOpenEnabled) return;
        ResolveCampaignDoorApi();
        if (_doorsStore is null || _campaignDoorOpenLocked is null || _campaignDoorSupported is null) return;
        var at = player.Walk.Position(now);
        double r2 = (double)radius * radius;
        foreach (var c in state.AutoOpenCandidates)
        {
            if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
            if (c.Category != "door" || c.Source is null) continue;
            if (ClassifyAutoOpenObject(c.MetadataPath) != "door" || IsIgnoredObject(c.MetadataPath)) continue;
            if (IsForbiddenAutoOpenDoor(c.MetadataPath) || IsLockedDoorSource(c.Source)) continue;
            if (state.OpenedObjects.Contains(c.Id) || state.AutoOpenInFlight.Contains(c.Id)) continue;
            if (state.AutoOpenRetryAt.TryGetValue(c.Id, out double nextAt) && now < nextAt) continue;
            double dx = c.X - at.X, dy = c.Y - at.Y;
            if (dx * dx + dy * dy > r2) continue;
            if (!state.AutoOpenInFlight.Add(c.Id)) continue;
            state.AutoOpenRetryAt[c.Id] = now + 0.65;
            bool opened = false;
            try { opened = await OpenCampaignDoorDirect(player, c); }
            catch (Exception e) { DebugLog($"[AutoOpen] Door 0x{c.Id:x} error: {e.GetBaseException().Message}"); }
            finally { state.AutoOpenInFlight.Remove(c.Id); }
            if (opened)
            {
                state.OpenedObjects.Add(c.Id);
                DebugLog($"[AutoOpen] Door 0x{c.Id:x} ({c.MetadataPath}) opened at ({c.X},{c.Y})");
            }
        }
    }

    static bool IsForbiddenAutoOpenDoor(string? metadataPath)
    {
        if (string.IsNullOrEmpty(metadataPath)) return false;
        foreach (var token in ForbiddenAutoOpenDoorTokens)
            if (metadataPath.Contains(token, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static bool IsLockedDoorSource(object? source) =>
        GetBoolMember(source, "IsLocked") || GetBoolMember(source, "Locked");

    static bool IsAutoOpenEntityDoorType(string type, IReadOnlyList<string>? components)
    {
        if (string.IsNullOrEmpty(type) || IsForbiddenAutoOpenDoor(type)) return false;
        if (!type.Contains("Door", StringComparison.OrdinalIgnoreCase)) return false;
        if (components is null || !components.Contains("Transitionable") || !components.Contains("TriggerableBlockage")) return false;
        return true;
    }

    static bool IsAllowedTrialEntityDoorType(string type) =>
        type.Equals("Metadata/Terrain/Labyrinth/Objects/LabyrinthIntroDoor", StringComparison.OrdinalIgnoreCase)
        || type.Equals("Metadata/MiscellaneousObjects/Door", StringComparison.OrdinalIgnoreCase)
        || type.Equals("Metadata/Terrain/Labyrinth/Objects/LabyrinthAirlockDoor", StringComparison.OrdinalIgnoreCase);

    static void ResolveObjectTypeCatalog()
    {
        if (_objectTypeByHash is { Count: > 0 } && _positionedTypeHashes is not null) return;
        try
        {
            var byHash = new Dictionary<uint, string>();
            var positioned = new HashSet<uint>();
            foreach (var entry in ObjectTypes.All())
            {
                string type = entry.Type;
                if (string.IsNullOrEmpty(type)) continue;
                uint hash = InstanceEntities.ObjectTypeHash(type);
                byHash[hash] = type;
                try { if (ObjectTypes.Components(entry.Row).Contains("Positioned")) positioned.Add(hash); } catch { }
            }
            _objectTypeByHash = byHash;
            _positionedTypeHashes = positioned;
        }
        catch { }
    }

    static void CollectEntityDoorCandidates(Player player, List<AutoOpenCandidate> candidates, int px, int py, int radiusSq, HashSet<uint> opened)
    {
        try
        {
            string areaId = player.Layout?.Id ?? "";
            if (areaId.Contains("Heist", StringComparison.OrdinalIgnoreCase)
                || areaId.Contains("Incursion", StringComparison.OrdinalIgnoreCase)) return;
            var seen = new HashSet<uint>();
            foreach (var c in candidates) seen.Add(c.Id);
            foreach (var openedId in opened) seen.Add(openedId);
            void Add(uint id, string type, int x, int y, string kind, IReadOnlyList<string>? components, object? source)
            {
                if (id == 0 || seen.Contains(id) || !IsAutoOpenEntityDoorType(type, components)) return;
                if (IsLockedDoorSource(source)) return;
                seen.Add(id);
                candidates.Add(new AutoOpenCandidate(id, type, x, y, "entitydoor", kind));
            }

            // Type #2a: Labyrinth/Trial room entities. Only ordinary clickable doors; SilverDoor, Puzzle_Parts (lever/plate) doors, switches, levers, walls and gates are excluded.
            try
            {
                lock (player.TrialObjects)
                {
                    foreach (var kv in player.TrialObjects)
                    {
                        object o = kv.Value;
                        int tx = GetIntMember(o, "X"), ty = GetIntMember(o, "Y");
                        int dx = tx - px, dy = ty - py;
                        if (dx * dx + dy * dy > radiusSq) continue;
                        string type = GetMemberValue(o, "Type") as string ?? "";
                        if (!IsAllowedTrialEntityDoorType(type)) continue;
                        var info = QuestObjectTypes.Find(type);
                        Add(kv.Key, type, tx, ty, "trial", info?.Components, o);
                    }
                }
            }
            catch { }

            // Type #2b: quest-placed ordinary doors (e.g. The Harvest's BellyArseDoor), only individually clickable doors gated by an instance flag. Master/flag/keyed quest gates and boss arena doors stay closed.
            try
            {
                lock (player.QuestObjects)
                {
                    foreach (var kv in player.QuestObjects)
                    {
                        Quests.ObjectRule rule = kv.Value.Rule;
                        var info = kv.Value.Info;
                        var at = kv.Value.At;
                        int dx = at.X - px, dy = at.Y - py;
                        if (dx * dx + dy * dy > radiusSq) continue;
                        if (!IsAutoOpenEntityDoorType(rule.ObjectType, info.Components)) continue;
                        if (!rule.OpensOnUse) continue;
                        string? flag = rule.TransitionedBy;
                        if (string.IsNullOrEmpty(flag) || !Quests.IsInstanceFlag(flag)) continue;
                        Add(kv.Key, rule.ObjectType, at.X, at.Y, "quest", info.Components, null);
                    }
                }
            }
            catch { }

            // Type #2c: remaining live Area.Entities object doors with Transitionable + TriggerableBlockage (campaign, Labyrinth and Belly doors are already handled above).
            try
            {
                ResolveObjectTypeCatalog();
                if (_objectTypeByHash is { Count: > 0 } && _positionedTypeHashes is not null && player.Instance is not null)
                {
                    foreach (var (id, typeHash, _) in player.Area.Objects.SnapshotCreates())
                    {
                        if (seen.Contains(id)) continue;
                        if (!_objectTypeByHash.TryGetValue(typeHash, out var type)) continue;
                        if (type.StartsWith("Metadata/MiscellaneousObjects/", StringComparison.OrdinalIgnoreCase)
                            || type.StartsWith("Metadata/QuestObjects/", StringComparison.OrdinalIgnoreCase)) continue;
                        if (type.Contains("/Labyrinth/", StringComparison.OrdinalIgnoreCase)
                            || type.Contains("/Belly/", StringComparison.OrdinalIgnoreCase)) continue;
                        var pos = player.Area.Objects.StaticPosition(id, _positionedTypeHashes);
                        if (pos is null) continue;
                        int dx = pos.Value.X - px, dy = pos.Value.Y - py;
                        if (dx * dx + dy * dy > radiusSq) continue;
                        if (!player.Area.Entities.Exists(new EntityId(id))) continue;
                        var info = QuestObjectTypes.Find(type);
                        Add(id, type, pos.Value.X, pos.Value.Y, "area", info?.Components, null);
                    }
                }
            }
            catch { }
        }
        catch { }
    }

    async Task<bool> OpenEntityDoorDirect(Player player, AutoOpenCandidate candidate)
    {
        if (player.Instance is null) return false;
        var info = QuestObjectTypes.Find(candidate.MetadataPath);
        if (info is null) return false;
        int transitionIndex = -1;
        for (int i = 0; i < info.Components.Count; i++)
            if (info.Components[i].Equals("Transitionable", StringComparison.Ordinal)) { transitionIndex = i; break; }
        if (transitionIndex < 0) return false;
        try
        {
            if (!player.Instance.Transition(candidate.MetadataPath, candidate.X, candidate.Y)) return true;
            await Game.SendWorldRecord(player, candidate.Id, InstanceEntities.TransitionableUpdate(candidate.Id, (byte)transitionIndex, (byte)info.States),
                $"ZenExile entity door 0x{candidate.Id:x} {candidate.MetadataPath} opens at ({candidate.X}, {candidate.Y})");
            await Game.SendWorldRecord(player, candidate.Id, InstanceEntities.BlockageUpdate(candidate.Id, false), null);
            player.RemoveBlocker(candidate.Id);
            player.DoorBarriers.Remove(candidate.Id);
            player.SightDoorBarriers.Remove(candidate.Id);
            player.UpdateBarrier();
            return true;
        }
        catch (Exception e)
        {
            DebugLog($"[AutoOpen] Entity door 0x{candidate.Id:x} failed at ({candidate.X},{candidate.Y}): {e.GetBaseException().Message}");
            return false;
        }
    }

    async Task<bool> OpenQuestEntityDoor(Player player, AutoOpenCandidate candidate)
    {
        if (player.Instance is null) return false;
        Quests.ObjectRule rule;
        string type;
        int x, y;
        lock (player.QuestObjects)
        {
            if (!player.QuestObjects.TryGetValue(candidate.Id, out var q)) return false;
            rule = q.Rule;
            type = rule.ObjectType;
            x = q.At.X;
            y = q.At.Y;
        }
        if (!type.Equals(candidate.MetadataPath, StringComparison.OrdinalIgnoreCase)) return false;
        if (!rule.OpensOnUse) return false;
        string? flag = rule.TransitionedBy;
        if (string.IsNullOrEmpty(flag) || !Quests.IsInstanceFlag(flag)) return false;
        try
        {
            bool changed = player.Instance.SetState(flag);
            player.Instance.Transition(type, x, y);
            if (changed)
            {
                Game.UpdateQuestBlockers(player);
                await Game.UpdateQuestObjectStates(player, new[] { flag });
                await Game.UpdateShownTransitions(player, "ZenExile auto-open entity door");
            }
            return true;
        }
        catch (Exception e)
        {
            DebugLog($"[AutoOpen] Entity door 0x{candidate.Id:x} failed at ({candidate.X},{candidate.Y}): {e.GetBaseException().Message}");
            return false;
        }
    }

    async Task ProcessEntityDoorsAutoOpen(Player player, PlayerState state, int radius, double now)
    {
        if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (state.AutoOpenCandidates.Count == 0 || !Settings().AutoOpen.AutoOpenEnabled) return;
        string areaId = player.Layout?.Id ?? "";
        if (areaId.Contains("Heist", StringComparison.OrdinalIgnoreCase)
            || areaId.Contains("Incursion", StringComparison.OrdinalIgnoreCase)) return;
        var at = player.Walk.Position(now);
        double r2 = (double)radius * radius;
        foreach (var c in state.AutoOpenCandidates)
        {
            if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
            if (c.Category != "entitydoor" || string.IsNullOrEmpty(c.MetadataPath)) continue;
            if (IsForbiddenAutoOpenDoor(c.MetadataPath) || IsIgnoredObject(c.MetadataPath)) continue;
            if (state.OpenedObjects.Contains(c.Id) || state.AutoOpenInFlight.Contains(c.Id)) continue;
            if (state.AutoOpenRetryAt.TryGetValue(c.Id, out double nextAt) && now < nextAt) continue;
            double dx = c.X - at.X, dy = c.Y - at.Y;
            if (dx * dx + dy * dy > r2) continue;
            string kind = c.Source as string ?? "area";
            if (kind == "trial" && !IsAllowedTrialEntityDoorType(c.MetadataPath)) continue;
            if (!state.AutoOpenInFlight.Add(c.Id)) continue;
            state.AutoOpenRetryAt[c.Id] = now + 0.65;
            bool opened = false;
            try
            {
                opened = kind == "quest"
                    ? await OpenQuestEntityDoor(player, c)
                    : await OpenEntityDoorDirect(player, c);
            }
            catch (Exception e) { DebugLog($"[AutoOpen] Entity door 0x{c.Id:x} error: {e.GetBaseException().Message}"); }
            finally { state.AutoOpenInFlight.Remove(c.Id); }
            if (opened)
            {
                state.OpenedObjects.Add(c.Id);
                DebugLog($"[AutoOpen] Entity door 0x{c.Id:x} ({c.MetadataPath}) opened at ({c.X},{c.Y})");
            }
        }
    }

    static bool IsIgnoredObject(string metadataPath)
    {
        foreach (var prefix in IgnoredObjectPathPrefixes)
            if (metadataPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || metadataPath.Equals(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    static string? ClassifyAutoOpenObject(string metadataPath)
    {
        foreach (var prefix in EssencePathPrefixes)
            if (metadataPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return "essence";
        foreach (var prefix in StrongboxPathPrefixes)
            if (metadataPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return "strongbox";
        foreach (var prefix in AutoOpenPathPrefixes)
            if (metadataPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return prefix.Contains("Door", StringComparison.OrdinalIgnoreCase) ? "door" : "chest";
        return null;
    }

    // Fallback: handle manual clicks on auto-openable objects (ObjectUse).
    async Task<bool> OnObjectUseAutoOpen(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        var auto = Settings();
        if (!auto.AutoOpen.AutoOpenEnabled && !auto.AutoOpen.AutoOpenStrongboxes && !auto.AutoOpen.AutoOpenEssences) return false;
        if (_disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;

        var state = _states.GetOrCreateValue(player);

        var s = Settings();
        var catalog = Game.ItemsFor(player);

        string? metadataPath = null;
        if (catalog.ByHash(use.TargetId) is { } type)
            metadataPath = type.Id;

        if (metadataPath is null || IsIgnoredObject(metadataPath)) return false;

        string? cat = ClassifyAutoOpenObject(metadataPath);
        if (cat is null) return false;

        bool enabled = cat switch
        {
            "door" or "chest" => s.AutoOpen.AutoOpenEnabled,
            "strongbox" => s.AutoOpen.AutoOpenStrongboxes,
            "essence" => s.AutoOpen.AutoOpenEssences,
            _ => false
        };
        if (!enabled) return false;

        if (state.OpenedObjects.Contains(use.TargetId)) return false;

        var source = state.AutoOpenCandidates.FirstOrDefault(c => c.Id == use.TargetId).Source;
        double now = Game.AreaTime(player);
        if (cat is "strongbox" or "essence" && state.AutoOpenRetryAt.TryGetValue(use.TargetId, out double nextAt) && now < nextAt)
            return false;
        state.AutoOpenRetryAt[use.TargetId] = now + (cat == "essence" ? 1.2 : 0.65);
        DebugLog($"[AutoOpen] Activated {cat} object 0x{use.TargetId:x} (manual)");
        await OpenObjectViaServer(player, use.TargetId, cat, source);
        if (IsAutoOpenTerminal(cat, source))
            state.OpenedObjects.Add(use.TargetId);
        return true;
    }

    /// <summary>Calls the server's own object-type open handlers directly so chests generate
    /// loot, strongboxes spawn guards, essences advance stages, and doors transition.
    /// Strongboxes are activated with a single use; essences are activated three times
    /// with ~250 ms between activations.</summary>
    async Task OpenObjectViaServer(Player player, uint objectId, string category, object? source = null)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;

        // SkillId 0x266 = object interaction; Flags 0x0408 = initial press (see InstanceTransfer.UseSkillOnObject).
        InstanceTransfer.UseSkillOnObject MakeUse() =>
            new(objectId, 0x0266, (ushort)player.ActionCount, 0x0408);

        async Task<bool> TryUse()
        {
            try
            {
                var use = MakeUse();
                double requestedAt = Game.AreaTime(player);
                bool handled = category switch
                {
                    "chest" => await CampaignChests.Use(player, use, requestedAt),
                    "door" => await CampaignDoors.Use(player, use, requestedAt),
                    "strongbox" => await MapStrongboxes.Use(player, use, requestedAt),
                    "essence" => await MapEssences.Use(player, use, requestedAt),
                    _ => false
                };
                return handled;
            }
            catch (Exception e)
            {
                _mod.Log($"ZenExile open failed for 0x{objectId:x}: {e.Message}");
                DebugLog($"ZenExile open failed for 0x{objectId:x}: {e}");
                return false;
            }
        }

        if (category == "essence")
        {
            // Essence monoliths have 3 stages: click while Stage < 3, ~250 ms apart.
            for (int i = 0; i < 3; i++)
            {
                if (GetIntMember(source, "Stage") >= 3) break;
                if (i > 0)
                {
                    await Task.Delay(250);
                    if (GetIntMember(source, "Stage") >= 3) break;
                }
                if (player.Closed || player.LeavingArea || player.PlayerLife == 0) break;
                if (!await TryUse()) break;
            }
        }
        else
        {
            // Strongboxes (and chests/doors): a single activation.
            await TryUse();
        }
    }
    // Currency & Map vacuum to stash — all affinity categories + modded currency
    // ====================================================================================

    static readonly ConcurrentDictionary<(Type, string), PropertyInfo?> _itemIdentityProps = new();
    static readonly ConditionalWeakTable<WorldItemObject, object> _vacuumNoRoom = new();
    static readonly object VacuumNoRoomMarker = new();

    async Task VacuumGroundItems(Player player, PlayerState state, VacuumBox vbox, SettingsModel s, double seconds)
    {
        var ground = player.Instance.Ground;
        if (ground is null) return;

        // Same clock as cyvsterrules/Vacuum.cs.
        var pos = player.Walk.Position(Game.AreaTime(player));
        var catalog = Game.ItemsFor(player);
        var stash = Game.PersonalStashOf(player);
        if (stash is null) return;

        double currencyRadius = Math.Clamp(s.LootVacuum.CurrencyVacuumRadius, 5, 200);
        double mapRadius = Math.Clamp(s.MapVacuumFilters.MapVacuumRadius, 5, 200);
        double radius = Math.Max(currencyRadius, mapRadius);
        long perfStart = System.Diagnostics.Stopwatch.GetTimestamp();
        long collectStart = System.Diagnostics.Stopwatch.GetTimestamp();
        int groundCount = 0;
        long pickupTicks = 0, removeTicks = 0;
        int netCalls = 0;
        async Task CountNet(Func<Task> call) { netCalls++; await call(); }
        async Task<T> CountNetT<T>(Func<Task<T>> call) { netCalls++; return await call(); }
        var dirtyTabs = new HashSet<int>();
        var dirtyTabPayloads = new Dictionary<int, (List<uint> Ids, List<InventoryItem> Items, string Label)>();
        var pendingWorldRemovals = new List<uint>();
        var originInstance = player.Instance;
        var originAreaId = player.Layout?.Id ?? "";
        Task QueueWorldRemoval(uint worldItemId)
        {
            pendingWorldRemovals.Add(worldItemId);
            return Task.CompletedTask;
        }

        var nearby = ground.Within(pos.X, pos.Y, radius, _ => true);
        state.PerfCollectTicks = System.Diagnostics.Stopwatch.GetTimestamp() - collectStart;
        var targets = new List<(uint Id, WorldItemObject Lying, ItemCatalog.BaseType Type, string? Category)>();
        double nowArea = Game.AreaTime(player);
        string currentItemKey = "";
        string ItemIdentity(Item item, ItemCatalog.BaseType type)
        {
            string? metadata = null;
            try
            {
                var itemType = item.GetType();
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                metadata = _itemIdentityProps.GetOrAdd((itemType, "Metadata"), k => k.Item1.GetProperty(k.Item2, flags))?.GetValue(item) as string;
                if (string.IsNullOrWhiteSpace(metadata))
                    metadata = _itemIdentityProps.GetOrAdd((itemType, "Id"), k => k.Item1.GetProperty(k.Item2, flags))?.GetValue(item)?.ToString();
            }
            catch { }
            if (string.IsNullOrWhiteSpace(metadata)) metadata = type.Id;
            if (string.IsNullOrWhiteSpace(metadata)) metadata = type.Name;
            if (string.IsNullOrWhiteSpace(metadata)) metadata = item.TypeHash.ToString("x8", CultureInfo.InvariantCulture);
            return metadata!;
        }
        // 30 s overflow cache is keyed by the concrete item (Metadata / Id), never by the whole category.
        string FullKey(string? cat) => $"cat:{cat ?? "general"}:{currentItemKey}";
        string KeyFor(string key) =>
            key.StartsWith("cat:", StringComparison.Ordinal) ? key : $"cat:{key}:{currentItemKey}";
        bool IsCategoryFull(string key)
        {
            string fullKey = KeyFor(key);
            return vbox.CategoryFullUntil.TryGetValue(fullKey, out double until) && nowArea < until;
        }
        void MarkCategoryFull(string key)
        {
            string fullKey = KeyFor(key);
            vbox.CategoryFullUntil[fullKey] = nowArea + 30.0;
        }
        // Affinity fallback by tab name for items (e.g. Voidborn Reliquary Key) whose Holds() affinity is absent.
        // General/Normal/Quad tabs and Map container tabs are always excluded, so tab 0 never receives overflow.
        void AddFallbackTabs(List<int> tabs, string? cat)
        {
            if (tabs.Count > 0 || string.IsNullOrEmpty(cat)) return;
            string[] affinities = cat switch
            {
                "fragment" => ["fragment", "scarab"],
                "currency" => ["currency"],
                "divcard" => ["divination", "card"],
                "essence" => ["essence"],
                "delve" => ["delve", "fossil", "resonator"],
                "blight" => ["blight", "oil"],
                "delirium" => ["delirium", "cluster"],
                "breach" => ["breach"],
                "ultimatum" => ["ultimatum", "catalyst"],
                _ => []
            };
            if (affinities.Length == 0) return;
            for (int index = 0; index < stash.Count; index++)
            {
                if (!stash.IsShownTab(index)) continue;
                byte? kind = stash.TabType(index);
                if (IsNormalOrQuadTab(stash, index, kind)) continue;
                if (kind is byte mk && IsMapTabKind(mk)) continue;
                string name = stash.NameOf(index);
                if (string.IsNullOrEmpty(name)) continue;
                foreach (string affinity in affinities)
                {
                    if (name.Contains(affinity, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!tabs.Contains(index)) tabs.Add(index);
                        break;
                    }
                }
            }
        }

        long filterStart = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var (id, lying) in nearby)
        {
            if (state.NonLootGroundIds.Contains(id)) continue;
            groundCount++;
            if (_disposed || player.Closed || player.LeavingArea) return;
            if (state.HandledGroundIds.Contains(id)) continue;
            // Gold goes the server's own way (league stash gold, with the pickup popup).
            if (Game.IsGold(lying))
            {
                if (state.HandledGroundIds.Add(id))
                {
                    long _gt = System.Diagnostics.Stopwatch.GetTimestamp();
                    await CountNet(() => Game.PickUpGold(player, id, lying, "zenexile vacuum"));
                    pickupTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _gt;
                }
                continue;
            }
            // Never pick up items a player put down by hand, quest items, or stacks already known to have no room.
            if (lying.PlayerDropped) { state.HandledGroundIds.Add(id); continue; }
            if (_vacuumNoRoom.TryGetValue(lying, out _)) continue;
            if (catalog.ByHash(lying.Item.TypeHash) is not { } type) { state.HandledGroundIds.Add(id); continue; }
            var (originBy, originShared) = ground.Origin(id);
            if (!originShared && originBy is not null && !ReferenceEquals(originBy, player))
            {
                state.HandledGroundIds.Add(id);
                LogVacuumSkip(state, player, type, ItemIdentity(lying.Item, type), "OriginOtherPlayer", "OriginOtherPlayer");
                continue;
            }
            // Expanded Currencies candidates bypass the general category/equipment filters and are
            // offered directly to tryDepositItem; the delegate rejects anything it does not own.
            bool expandedCandidate = IsExpandedCurrencyCandidate(type, lying.Item);
            // Specialized locker items are routed before ExpandedCurrencies, regardless of item class/equipment filters.
            string scanMetadata = ItemIdentity(lying.Item, type);
            int scanLockerRoute = SpecializedLockerRoute(type, scanMetadata, s);
            if (scanLockerRoute == 0 && !expandedCandidate)
            {
                // HARD equipment blacklist: never vacuum weapons, armour, jewellery, flasks, jewels, etc.
                // This runs before every affinity/substring detector (blocks e.g. "Omen Wand" via "Omen").
                if (IsEquipmentItem(type)) { state.HandledGroundIds.Add(id); state.NonLootGroundIds.Add(id); continue; }
                if (type.Quest is not null) { state.HandledGroundIds.Add(id); continue; }
                if (IsLootVacuumHardExcluded(type)) { state.HandledGroundIds.Add(id); continue; }
                // Never vacuum Filled Coffins (Necropolis itemised corpses), while keeping Necropolis orbs.
                if (IsNecropolisCoffin(type, lying.Item)) { state.HandledGroundIds.Add(id); continue; }
                // Skill gems (e.g. Essence Drain) must never be vacuumed by the "Essence" substring match.
                if (IsSkillGem(type)) { state.HandledGroundIds.Add(id); state.NonLootGroundIds.Add(id); continue; }
            }

            // Hard early category cutoffs: disabled categories never fall through to ordinary tabs.
            if (IsHeistContractItem(type, scanMetadata) && !s.MapVacuumFilters.VacuumHeistContracts)
            { state.HandledGroundIds.Add(id); continue; }
            if (IsHeistBlueprintItem(type, scanMetadata) && !s.MapVacuumFilters.VacuumHeistBlueprints)
            { state.HandledGroundIds.Add(id); continue; }
            if (IsExpeditionLogbookItem(type, scanMetadata) && !s.MapVacuumFilters.VacuumExpeditionLogbooks)
            { state.HandledGroundIds.Add(id); continue; }
            if (IsDeepwaterChartItem(type, scanMetadata) && !s.MapVacuumFilters.VacuumDeepwaterCharts)
            { state.HandledGroundIds.Add(id); continue; }
            bool mapItem = CurrencyEffects.IsMap(lying.Item, type) || LooksLikeMapItem(type, lying.Item);
            if (mapItem && (!s.MapVacuumFilters.MapVacuumEnabled || !MapPassesFilter(player, type, lying.Item, s, catalog)))
            { state.HandledGroundIds.Add(id); continue; }
            if (IsFragmentOrScarabOrInvitation(type, lying.Item) && !s.LootVacuum.FragmentVacuum)
            { state.HandledGroundIds.Add(id); continue; }
            if (IsEssence(type, lying.Item) && !s.LootVacuum.EssenceVacuum)
            { state.HandledGroundIds.Add(id); continue; }
            if (string.Equals(type.Class, "DivinationCard", StringComparison.OrdinalIgnoreCase) && !s.LootVacuum.DivinationCardVacuum)
            { state.HandledGroundIds.Add(id); continue; }

            bool want = scanLockerRoute != 0;
            string? category = scanLockerRoute != 0 ? "currency" : null;

            if (!want && s.LootVacuum.CurrencyVacuumEnabled && string.Equals(type.Class, "StackableCurrency", StringComparison.OrdinalIgnoreCase))
            { want = true; category = "currency"; }
            else if (s.MapVacuumFilters.MapVacuumEnabled && mapItem)
            { want = true; category = "map"; }
            else if (s.LootVacuum.EssenceVacuum && IsEssence(type, lying.Item))
            { want = true; category = "essence"; }
            else if (s.LootVacuum.FragmentVacuum && IsFragmentOrScarabOrInvitation(type, lying.Item))
            { want = true; category = "fragment"; }
            else if (s.LootVacuum.DelveVacuum && IsFossilOrResonator(type, lying.Item))
            { want = true; category = "delve"; }
            else if (s.LootVacuum.BlightVacuum && IsOilOrExtractor(type, lying.Item)
                && !CurrencyEffects.IsMap(lying.Item, type) && !type.Id.Contains("Blight", StringComparison.OrdinalIgnoreCase))
            { want = true; category = "blight"; }
            else if (s.LootVacuum.DeliriumVacuum && IsDeliriumItem(type, lying.Item))
            { want = true; category = "delirium"; }
            else if (s.LootVacuum.BreachVacuum && IsWombgift(type, lying.Item))
            { want = true; category = "breach"; }
            else if (s.LootVacuum.UltimatumVacuum && IsCatalyst(type, lying.Item))
            { want = true; category = "ultimatum"; }
            else if (s.LootVacuum.DivinationCardVacuum && string.Equals(type.Class, "DivinationCard", StringComparison.OrdinalIgnoreCase))
            { want = true; category = "divcard"; }

            bool currencyOrFragment = s.LootVacuum.CurrencyVacuumEnabled || s.LootVacuum.FragmentVacuum;
            if (!want && currencyOrFragment && (IsExpeditionLockerCurrency(type) || IsHeistRogueMarker(type)))
            { want = true; category = "currency"; }

            // Direct Expanded Currencies probe: every eligible candidate it accepts is vacuumed even
            // when no general Affinity category matches. tryDepositItem itself is the support check.
            bool moddedExpandedItem = IsModdedExpandedCurrency(type, lying.Item);
            if (string.Equals(type.Class, "StackableCurrency", StringComparison.OrdinalIgnoreCase)
                && !s.LootVacuum.CurrencyVacuumEnabled && !want
                && !(s.LootVacuum.ModdedCurrencyToExpandedStash && moddedExpandedItem))
            { state.HandledGroundIds.Add(id); continue; }
            bool standardClassItem = string.Equals(type.Class, "StackableCurrency", StringComparison.OrdinalIgnoreCase)
                || string.Equals(type.Class, "DivinationCard", StringComparison.OrdinalIgnoreCase)
                || HasDedicatedProfileTab(type, lying.Item) || LooksLikeMapItem(type, lying.Item);
            bool moddedExpandedProbe = s.LootVacuum.ModdedCurrencyToExpandedStash && expandedCandidate;
            bool expandedProbe = s.LootVacuum.ModdedCurrencyToExpandedStash && !want && expandedCandidate
                && (moddedExpandedItem || moddedExpandedProbe || (!standardClassItem && ResolveExpandedDeposit()));
            if (!want && !expandedProbe) { state.HandledGroundIds.Add(id); continue; }

            // Maps use MapVacuumRadius; every other affinity category uses CurrencyVacuumRadius.
            double itemRadius = category == "map" ? mapRadius : currencyRadius;
            double ddx = lying.GridX - pos.X, ddy = lying.GridY - pos.Y;
            double distSq = ddx * ddx + ddy * ddy;
            if (distSq > itemRadius * itemRadius)
            {
                double dist = Math.Sqrt(distSq);
                LogVacuumSkip(state, player, type, scanMetadata, "OutOfRadius",
                    string.Create(CultureInfo.InvariantCulture, $"OutOfRadius(dist={dist:F1} > rad={itemRadius:F0})"));
                continue;
            }

            targets.Add((id, lying, type, category));
        }

        long scanEnd = System.Diagnostics.Stopwatch.GetTimestamp();
        state.PerfScanTicks = scanEnd - perfStart;
        state.PerfFilterTicks = scanEnd - filterStart;
        state.PerfGround = groundCount;
        long processStart = System.Diagnostics.Stopwatch.GetTimestamp();
        int processedThisSweep = 0;
        foreach (var (id, lying, type, category) in targets)
        {
            if (_disposed || player.Closed || player.LeavingArea) return;
            if (!ReferenceEquals(ground.Get(id), lying)) continue;
            if (!state.HandledGroundIds.Add(id)) continue;
            bool countedThisItem = false;
            void CountAttempt()
            {
                if (countedThisItem) return;
                countedThisItem = true;
                processedThisSweep++;
            }

            currentItemKey = ItemIdentity(lying.Item, type);
            bool isMap = category == "map";
            bool expandedAvailable = ResolveExpandedDeposit();
            bool expandedCandidate = IsExpandedCurrencyCandidate(type, lying.Item);
            bool moddedExpandedItem = IsModdedExpandedCurrency(type, lying.Item);
            // ModdedCurrencyToExpandedStash must route only true modded/expanded currency. Ordinary
            // currency, essences and scarabs belong in their dedicated profile tabs first.
            bool moddedExpanded = !isMap
                && s.LootVacuum.ModdedCurrencyToExpandedStash
                && expandedCandidate
                && moddedExpandedItem;
            string itemName = !string.IsNullOrWhiteSpace(type.Name) ? type.Name : type.Id;
            string notifyKey = string.IsNullOrEmpty(type.Id) ? itemName : type.Id;
            bool expeditionLocker = !isMap && IsExpeditionLockerCurrency(type);
            bool heistLocker = !isMap && !expeditionLocker && IsHeistRogueMarker(type);
            int specialLockerRoute = !isMap ? SpecializedLockerRoute(type, currentItemKey, s) : 0;
            if (specialLockerRoute != 0)
            {
                if (FindPlayerInventories(player) is not { } specialInv)
                {
                    LogVacuumSkip(state, player, type, currentItemKey, "NoFreeInvSlot", "NoFreeInvSlot");
                    state.HandledGroundIds.Remove(id);
                    continue;
                }
                string lockerName = specialLockerRoute == 1 ? "HeistLocker" : specialLockerRoute == 2 ? "ExpeditionLocker" : "DeepwaterLocker";
                ResolveLockerApis();
                MethodInfo? storeMethod = specialLockerRoute == 1 ? _heistLockerStoreAffinity
                    : specialLockerRoute == 2 ? _expeditionLockerStoreAffinity : _deepwaterLockerStoreAffinity;
                MethodInfo? directStore = specialLockerRoute == 1 ? _heistLockerDirectStore
                    : specialLockerRoute == 2 ? _expeditionLockerDirectStore : _deepwaterLockerDirectStore;
                byte affinity = specialLockerRoute == 1 ? HeistLockerAffinity
                    : specialLockerRoute == 2 ? ExpeditionLockerAffinity : DeepwaterLockerAffinity;
                if (storeMethod is null && directStore is null)
                {
                    string missingReason = specialLockerRoute == 3 && !_deepwaterLockerDataLoaded ? "deepwater-not-loaded" : "missing-api";
                    LogLockerFailureOnce(lockerName, missingReason);
                    LogVacuumSkip(state, player, type, currentItemKey, "LockerFull", $"LockerFull({lockerName}:{missingReason})");
                    state.HandledGroundIds.Remove(id);
                    continue;
                }
                var (specialOriginBy, specialOriginShared) = ground.Origin(id);
                var beforePickup = SnapshotInventoryStacks(specialInv);
                Game.GroundPickup? pickup = null;
                CountAttempt();
                { long _gt = System.Diagnostics.Stopwatch.GetTimestamp(); try { pickup = Game.TakeGroundStack(player, id, lying); } catch (Exception e) { DebugLog($"[Vacuum] {lockerName} pickup error: {e.GetBaseException().Message}"); } finally { pickupTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _gt; } }
                if (pickup is null)
                {
                    InventoryItem? single = null;
                    byte singleRow = PlayerInventories.MainInventory;
                    try
                    {
                        var shape = Game.ShapeOf(lying.Item) ?? new(1, 1, "");
                        if (specialInv.FreeCell(singleRow, shape.Width, shape.Height, Game.ShapeOf) is { } cell
                            && ground.Take(id, lying) is not null)
                        {
                            single = specialInv.Put(singleRow, new InventoryItem(specialInv.NewItemId(), cell.X, cell.Y, lying.Item));
                            if (single is null)
                                ground.Restore(id, lying, specialOriginBy, specialOriginShared);
                        }
                    }
                    catch (Exception e) { DebugLog($"[Vacuum] {lockerName} single pickup error: {e.GetBaseException().Message}"); }
                    if (single is { } pickedSingle)
                    {
                        { long _rt = System.Diagnostics.Stopwatch.GetTimestamp(); await CountNet(() => QueueWorldRemoval(id)); removeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _rt; }
                        await Program.PlayerOf(player).Send(InstanceItems.InventoryChange(
                            PlayerInventories.InventoryId(singleRow), specialInv.NextRevision(singleRow), [], [pickedSingle]),
                            $"0x00bf zenexile locker pickup: {type.Name}");
                        (bool Stored, string Reason) singleResult = storeMethod is not null
                            ? await CountNetT(() => TryStoreToLockerAsync(player, storeMethod, affinity, pickedSingle.Id))
                            : (false, "no-affinity-method");
                        if (!singleResult.Stored && directStore is not null)
                            singleResult = await CountNetT(() => TryInvokeDirectLockerStoreAsync(player, directStore, affinity, pickedSingle.Id));
                        if (singleResult.Stored)
                        {
                            LogVacuumStashed(state, type, itemName, pickedSingle.Item.StackSize, lockerName);
                            continue;
                        }
                        if (await CountNetT(() => RevertPickedInventoryAsync(player, specialInv, singleRow, pickedSingle.Id, 0, false)) && ground.Get(id) is null)
                            ground.Restore(id, lying, specialOriginBy, specialOriginShared);
                        LogLockerFailureOnce(lockerName, singleResult.Reason);
                        LogVacuumSkip(state, player, type, currentItemKey, "LockerFull", $"LockerFull({lockerName}:{singleResult.Reason})");
                        state.HandledGroundIds.Remove(id);
                        continue;
                    }
                    if (ground.Get(id) is null)
                        ground.Restore(id, lying, specialOriginBy, specialOriginShared);
                    LogLockerFailureOnce(lockerName, "pickup-failed");
                    LogVacuumSkip(state, player, type, currentItemKey, "LockerFull", $"LockerFull({lockerName}:pickup-failed)");
                    LogVacuumSkip(state, player, type, currentItemKey, "NoFreeInvSlot", "NoFreeInvSlot");
                    state.HandledGroundIds.Remove(id);
                    continue;
                }
                if (pickup is not null)
                {
                    { long _nt = System.Diagnostics.Stopwatch.GetTimestamp(); await CountNet(() => Game.SendPickup(player, id, pickup)); pickupTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _nt; }
                    var picked = FindPickedInventoryItem(specialInv, beforePickup, lying.Item.TypeHash);
                    if (picked is { } p)
                    {
                        (bool Stored, string Reason) lockerResult = (false, "preexisting-stack");
                        if (!p.PreExisting)
                        {
                            lockerResult = storeMethod is not null
                                ? await CountNetT(() => TryStoreToLockerAsync(player, storeMethod, affinity, p.Id))
                                : (false, "no-affinity-method");
                            if (!lockerResult.Stored && directStore is not null)
                                lockerResult = await CountNetT(() => TryInvokeDirectLockerStoreAsync(player, directStore, affinity, p.Id));
                        }
                        if (lockerResult.Stored)
                        {
                            if (ground.Get(id) is not null)
                                { long _rt = System.Diagnostics.Stopwatch.GetTimestamp(); await CountNet(() => QueueWorldRemoval(id)); removeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _rt; }
                            LogVacuumStashed(state, type, itemName, p.Amount, lockerName);
                            continue;
                        }
                        if (await CountNetT(() => RevertPickedInventoryAsync(player, specialInv, p.Row, p.Id, p.PreviousStack, p.PreExisting)) && ground.Get(id) is null)
                            ground.Restore(id, lying, specialOriginBy, specialOriginShared);
                        LogLockerFailureOnce(lockerName, lockerResult.Reason);
                        LogVacuumSkip(state, player, type, currentItemKey, "LockerFull", $"LockerFull({lockerName}:{lockerResult.Reason})");
                        state.HandledGroundIds.Remove(id);
                        continue;
                    }
                }
                if (ground.Get(id) is null)
                    ground.Restore(id, lying, specialOriginBy, specialOriginShared);
                string pickupFail = pickup is null ? "pickup-failed" : "pickup-unresolved";
                LogLockerFailureOnce(lockerName, pickupFail);
                LogVacuumSkip(state, player, type, currentItemKey, "LockerFull", $"LockerFull({lockerName}:{pickupFail})");
                state.HandledGroundIds.Remove(id);
                continue;
            }
            List<int> profileTabs;
            List<int> generalTabs;
            if (isMap)
            {
                profileTabs = TabsForVacuum(player, stash, lying.Item, mapsOnly: true);
                generalTabs = [];
            }
            else
            {
                TabsForVacuumSplit(stash, lying.Item.TypeHash, out profileTabs, out generalTabs);
                // Strict profile isolation: generalTabs stays empty; if the profile tab is full, leave the item on the ground.
                generalTabs.Clear();
            }
            AddFallbackTabs(profileTabs, category);
            var allTabs = new List<int>(profileTabs.Count);
            allTabs.AddRange(profileTabs);
            string categoryKey = FullKey(category);
            // Universal early ExpandedCurrencies admission: with ModdedCurrencyToExpandedStash enabled,
            // every non-blacklisted item is offered to tryDepositItem first regardless of ItemClass,
            // metadata or affinity category. tryDepositItem is the authoritative support/full check.
            bool moddedExpandedEnabled = s.LootVacuum.ModdedCurrencyToExpandedStash;
            bool universalExpanded = !isMap && moddedExpandedEnabled && expandedCandidate;
            if (universalExpanded && !expandedAvailable) { state.HandledGroundIds.Remove(id); continue; } // wait for late-loaded ExpandedCurrencies
            // Direct ExpandedCurrencies route also covers true modded items and category-less custom stacks.
            bool expandedRoute = !isMap && moddedExpandedEnabled && expandedAvailable && expandedCandidate
                && (universalExpanded || moddedExpandedItem || category is null || allTabs.Count == 0);
            bool expandedTried = expandedRoute;
            bool mustUseExpanded = universalExpanded || moddedExpandedItem || profileTabs.Count == 0;
            string expandedKey = $"expanded:{currentItemKey}";
            if (allTabs.Count == 0 && !expeditionLocker && !heistLocker && !expandedRoute)
            {
                if (moddedExpanded && !expandedAvailable) { state.HandledGroundIds.Remove(id); continue; } // wait for late-loaded ExpandedCurrencies
                if (IsCategoryFull(categoryKey)) { state.HandledGroundIds.Remove(id); continue; }
                MarkCategoryFull(categoryKey);
                NotifyStashFull(player, vbox, notifyKey + ":" + categoryKey, itemName, type.Class, "NoMatchingTab");
                LogVacuumSkip(state, player, type, currentItemKey, "NoMatchingTab", "NoMatchingTab");
                state.HandledGroundIds.Remove(id);
                continue;
            }
            // Expanded Currencies accepts a bare ground Item directly: never route expanded currency through
            // the player's inventory/backpack. Cache rejection per item identity, never globally.
            if (expandedRoute)
            {
                if (IsCategoryFull(expandedKey))
                {
                    // Per-item ExpandedCurrencies rejection: do not stop standard items; fall through to profile tabs.
                    expandedRoute = false;
                    if (allTabs.Count == 0 && !expeditionLocker && !heistLocker)
                    {
                        MarkCategoryFull(categoryKey);
                        NotifyStashFull(player, vbox, notifyKey + ":" + categoryKey, itemName, type.Class, "ExpandedCurrenciesFullOrRejected");
                        LogVacuumSkip(state, player, type, currentItemKey, "StashFull", "StashFull(ExpandedCurrenciesFullOrRejected)");
                        state.HandledGroundIds.Remove(id);
                        continue;
                    }
                }
                else
                {
                    var (expandedOriginBy, expandedOriginShared) = ground.Origin(id);
                    CountAttempt();
                    int expandedStack = lying.Item.StackSize;
                    if (await CountNetT(() => TryDepositExpandedAsync(player, lying.Item)))
                    {
                        long _gt2 = System.Diagnostics.Stopwatch.GetTimestamp();
                        bool _taken2 = ground.Take(id, lying) is not null;
                        pickupTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _gt2;
                        if (_taken2)
                            { long _rt = System.Diagnostics.Stopwatch.GetTimestamp(); await CountNet(() => QueueWorldRemoval(id)); removeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _rt; }
                        LogVacuumStashed(state, type, itemName, expandedStack, "ExpandedCurrencies");
                        continue;
                    }
                    // ExpandedCurrencies rejected the item: keep it on the ground (restore only if it went missing).
                    if (ground.Get(id) is null)
                        ground.Restore(id, lying, expandedOriginBy, expandedOriginShared);
                    state.HandledGroundIds.Remove(id);
                    expandedRoute = false;
                    if (allTabs.Count == 0 && !expeditionLocker && !heistLocker)
                    {
                        MarkCategoryFull(categoryKey);
                        NotifyStashFull(player, vbox, notifyKey + ":" + categoryKey, itemName, type.Class, "ExpandedCurrenciesFullOrRejected");
                        LogVacuumSkip(state, player, type, currentItemKey, "StashFull", "StashFull(ExpandedCurrenciesFullOrRejected)");
                        state.HandledGroundIds.Remove(id);
                        continue;
                    }
                    // With profile tabs available, fall through to standard CurrencyTab/FragmentTab/EssenceTab/DivinationTab routing.
                }
            }
            if (moddedExpanded && !expandedAvailable && !expeditionLocker && !heistLocker) { state.HandledGroundIds.Remove(id); continue; }

            PlayerInventories? lockerInv = (expeditionLocker || heistLocker || expandedRoute) ? FindPlayerInventories(player) : null;
            if ((expeditionLocker || heistLocker || expandedRoute) && lockerInv is null)
                LogVacuumSkip(state, player, type, currentItemKey, "NoFreeInvSlot", "NoFreeInvSlot");
            if ((expeditionLocker || heistLocker || expandedRoute) && lockerInv is { } inv)
            {
                string lockerName = expeditionLocker ? "ExpeditionLocker" : heistLocker ? "HeistLocker" : "ExpandedCurrencies";
                string lockerKey = expeditionLocker ? "locker:expedition" : heistLocker ? "locker:heist" : "expanded";
                if (IsCategoryFull(lockerKey)) { state.HandledGroundIds.Remove(id); continue; }
                var (lockerOriginBy, lockerOriginShared) = ground.Origin(id);
                var beforePickup = SnapshotInventoryStacks(inv);
                Game.GroundPickup? pickup = null;
                CountAttempt();
                { long _gt = System.Diagnostics.Stopwatch.GetTimestamp(); try { pickup = Game.TakeGroundStack(player, id, lying); } catch (Exception e) { DebugLog($"[Vacuum] Locker pickup error: {e.GetBaseException().Message}"); } finally { pickupTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _gt; } }
                if (pickup is not null)
                {
                    { long _nt = System.Diagnostics.Stopwatch.GetTimestamp(); await CountNet(() => Game.SendPickup(player, id, pickup)); pickupTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _nt; }
                    var picked = FindPickedInventoryItem(inv, beforePickup, lying.Item.TypeHash);
                    if (picked is { } p)
                    {
                        MethodInfo? storeMethod = expeditionLocker ? _expeditionLockerStoreAffinity : _heistLockerStoreAffinity;
                        byte affinity = expeditionLocker ? ExpeditionLockerAffinity : HeistLockerAffinity;
                        (bool Stored, string Reason) lockerResult = (false, lockerName);
                        // Native locker APIs move a whole inventory item; never use them when pickup merged into a player's stack.
                        if ((expeditionLocker || heistLocker) && !p.PreExisting)
                        {
                            lockerResult = storeMethod is not null
                                ? await CountNetT(() => TryStoreToLockerAsync(player, storeMethod, affinity, p.Id))
                                : (false, LockerUnavailableReason(expeditionLocker));
                        }
                        if (lockerResult.Stored)
                        {
                            if (ground.Get(id) is not null)
                                { long _rt = System.Diagnostics.Stopwatch.GetTimestamp(); await CountNet(() => QueueWorldRemoval(id)); removeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _rt; }
                            LogVacuumStashed(state, type, itemName, p.Amount, lockerName);
                            continue;
                        }
                        if ((expeditionLocker || heistLocker) && !p.PreExisting)
                        {
                            LogLockerFailureOnce(lockerName, lockerResult.Reason);
                            LogVacuumSkip(state, player, type, currentItemKey, "LockerFull", $"LockerFull({lockerName}:{lockerResult.Reason})");
                        }
                        bool expandedAllowed = expandedRoute || (expandedAvailable && expandedCandidate && (moddedExpandedItem || category is null));
                        var fallback = await CountNetT(() => TryStashInventoryStackAsync(player, stash, inv, p.Row, p.Id, type,
                            profileTabs, generalTabs, expandedAllowed, p.Amount, p.PreviousStack, p.PreExisting));
                        if (fallback.Stored)
                        {
                            if (fallback.Left == 0)
                            {
                                if (ground.Get(id) is not null)
                                    { long _rt = System.Diagnostics.Stopwatch.GetTimestamp(); await CountNet(() => QueueWorldRemoval(id)); removeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _rt; }
                                LogVacuumStashed(state, type, itemName, p.Amount, fallback.Target ?? lockerName);
                            }
                            else
                            {
                                // Partial storage: put the unstored remainder back on the ground, never leave it in inventory.
                                if (ground.Get(id) is not null)
                                    { long _rt = System.Diagnostics.Stopwatch.GetTimestamp(); await CountNet(() => QueueWorldRemoval(id)); removeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _rt; }
                                var rest = lying with { Item = lying.Item with { StackSize = (ushort)fallback.Left } };
                                uint restId = ground.Add(rest, lockerOriginBy, lockerOriginShared, justDropped: false);
                                await CountNet(() => Game.SendWorldCreate(player, restId,
                                    InstanceEntities.CreateObject(restId, InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath), rest.Blob()),
                                    $"0x02bb zenexile vacuum remainder 0x{restId:x}"));
                                MarkCategoryFull(lockerKey);
                                NotifyStashFull(player, vbox, notifyKey + ":" + lockerKey, itemName, type.Class, "StashFull");
                                LogVacuumStashed(state, type, itemName, p.Amount - fallback.Left, fallback.Target ?? lockerName);
                                LogVacuumSkip(state, player, type, currentItemKey, "StashFull", "StashFull");
                            }
                            continue;
                        }
                        // Full/rejected: revert only the freshly picked delta, protect existing stacks and leave the ground item.
                        if (await CountNetT(() => RevertPickedInventoryAsync(player, inv, p.Row, p.Id, p.PreviousStack, p.PreExisting)) && ground.Get(id) is null)
                            ground.Restore(id, lying, lockerOriginBy, lockerOriginShared);
                        state.HandledGroundIds.Remove(id);
                        string failKey = expandedRoute ? "expanded" : lockerKey;
                        MarkCategoryFull(failKey);
                        NotifyStashFull(player, vbox, notifyKey + ":" + failKey, itemName, type.Class, expandedRoute ? "ExpandedCurrenciesFullOrRejected" : "LockerAndStashFull");
                        if (expandedRoute)
                            LogVacuumSkip(state, player, type, currentItemKey, "StashFull", "StashFull(ExpandedCurrenciesFullOrRejected)");
                        else
                            LogVacuumSkip(state, player, type, currentItemKey, "LockerFull", "LockerFull(LockerAndStashFull)");
                        continue;
                    }
                    // Pickup could not be attributed to a new stack or stack delta: never clear the ground item.
                    state.HandledGroundIds.Remove(id);
                    MarkCategoryFull(lockerKey);
                    NotifyStashFull(player, vbox, notifyKey + ":" + lockerKey, itemName, type.Class, "LockerPickupUnresolved");
                    LogVacuumSkip(state, player, type, currentItemKey, "LockerFull", "LockerFull(LockerPickupUnresolved)");
                    continue;
                }
                if (ground.Get(id) is null)
                    ground.Restore(id, lying, lockerOriginBy, lockerOriginShared);
            }
            if (IsCategoryFull(categoryKey)) { state.HandledGroundIds.Remove(id); continue; }
            var (originBy, originShared) = ground.Origin(id);
            CountAttempt();
            long _gtMain = System.Diagnostics.Stopwatch.GetTimestamp();
            bool _takenMain = ground.Take(id, lying) is not null;
            pickupTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _gtMain;
            if (!_takenMain) continue;   // someone else got it first

            // Each tab in turn takes what it can (AddStacked: onto its stacks of the type with room, then
            // free cells or the type's own slot); what is left goes on to the next tab/stage.
            int left = lying.Item.StackSize;
            int totalStored = 0;
            string? storedTarget = null;
            bool anyStored = false;

            async Task StoreFromTabsAsync(List<int> tabs)
            {
                foreach (int tab in tabs)
                {
                    if (left == 0) break;
                    // Map Tab is a container: AddStacked must target a destination leaf child tab from
                    // MapDestination / MapChildren (tier I-XVI, unique, guardian or nested grid 1..6),
                    // never the parent container tab itself.
                    List<int> targets = isMap ? MapTabDestinations(stash, tab, lying.Item) : [tab];
                    foreach (int target in targets)
                    {
                        if (left == 0) break;
                        var part = lying.Item with { StackSize = (ushort)left };
                        string why = "";
                        var stacked = Game.KeepOnGroundIfNotSaved(player, lying, () => stash.AddStacked(target, part, Game.ShapeOf, out why),
                            anyStored ? null : id);
                        if (stacked is null || !stacked.Any) continue;
                        int stored = left - stacked.Left;
                        if (stored > 0)
                        {
                            string targetLabel = isMap ? $"tab {tab} (MapTab)" : $"tab {target} ({stash.NameOf(target)})";
                            long _rt = System.Diagnostics.Stopwatch.GetTimestamp();
                            dirtyTabs.Add(target);
                            if (!dirtyTabPayloads.TryGetValue(target, out var payload))
                            {
                                payload = (new List<uint>(), new List<InventoryItem>(), targetLabel);
                                dirtyTabPayloads[target] = payload;
                            }
                            payload.Ids.AddRange(stacked.Changed.Select(i => i.Id));
                            payload.Items.AddRange(stacked.Changed);
                            payload.Items.AddRange(stacked.Added);
                            removeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _rt;
                            anyStored = true;
                            totalStored += stored;
                            storedTarget ??= targetLabel;
                            left = stacked.Left;
                        }
                    }
                }
            }

            // Expanded Currencies already declined this item above; continue with profile/general tabs.
            if (left > 0)
                await StoreFromTabsAsync(profileTabs);
            if (left > 0)
                await StoreFromTabsAsync(generalTabs);

            if (!anyStored)
            {
                // Neither AccountStash nor ExpandedCurrencies accepted it: back on the ground as it lay.
                ground.Restore(id, lying, originBy, originShared);
                state.HandledGroundIds.Remove(id);
                MarkCategoryFull(categoryKey);
                NotifyStashFull(player, vbox, notifyKey + ":" + categoryKey, itemName, type.Class, "StashFull");
                LogVacuumSkip(state, player, type, currentItemKey, "StashFull", "StashFull");
                continue;
            }

            state.HandledGroundIds.Add(id);
            { long _rt = System.Diagnostics.Stopwatch.GetTimestamp(); await CountNet(() => QueueWorldRemoval(id)); removeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _rt; }
            LogVacuumStashed(state, type, itemName, totalStored, storedTarget ?? "AccountStash");

            if (left > 0)
            {
                // Remainder no tab/stash accepted: cache category 15 s, notify once, and put the rest on the ground.
                MarkCategoryFull(categoryKey);
                NotifyStashFull(player, vbox, notifyKey + ":" + categoryKey, itemName, type.Class, "StashFull");
                LogVacuumSkip(state, player, type, currentItemKey, "StashFull", "StashFull");
                var rest = lying with { Item = lying.Item with { StackSize = (ushort)left } };
                uint restId = ground.Add(rest, originBy, originShared, justDropped: false);
                await CountNet(() => Game.SendWorldCreate(player, restId,
                    InstanceEntities.CreateObject(restId, InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath), rest.Blob()),
                    $"0x02bb zenexile vacuum remainder 0x{restId:x}"));
            }
        }
        if (dirtyTabs.Count > 0)
        {
            long _rt = System.Diagnostics.Stopwatch.GetTimestamp();
            foreach (int tab in dirtyTabs)
            {
                if (!dirtyTabPayloads.TryGetValue(tab, out var payload)) continue;
                try
                {
                    await CountNet(() => Game.SendTabChange(player, stash, tab,
                        [.. payload.Ids],
                        [.. payload.Items],
                        $"0x00bf zenexile vacuum {payload.Label}: batched {payload.Ids.Count}"));
                }
                catch (Exception e) { DebugLog($"[Vacuum] tab sync error: {e.GetBaseException().Message}"); }
            }
            removeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _rt;
        }
        if (pendingWorldRemovals.Count > 0)
        {
            var removals = pendingWorldRemovals;
            var playerRef = player;
            bool SameLocation() => ReferenceEquals(playerRef.Instance, originInstance)
                && string.Equals(playerRef.Layout?.Id ?? "", originAreaId, StringComparison.Ordinal);
            long _rt = System.Diagnostics.Stopwatch.GetTimestamp();
            foreach (uint removeId in removals)
            {
                if (!SameLocation()) break;
                try { await CountNet(() => Game.SendWorldRemoval(playerRef, removeId, $"0x02bd zenexile vacuum removed 0x{removeId:x}")); }
                catch (Exception e) { DebugLog($"[Vacuum] world removal error: {e.GetBaseException().Message}"); }
            }
            removeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - _rt;
        }
        long processEnd = System.Diagnostics.Stopwatch.GetTimestamp();
        state.PerfVacuumTicks = processEnd - scanEnd;
        state.PerfPicked = processedThisSweep;
        state.PerfSkipped = Math.Max(0, groundCount - processedThisSweep);
        state.PerfPickupTicks = pickupTicks;
        state.PerfRemoveTicks = removeTicks;
        long processTicks = processEnd - processStart;
        long stashTicks = processTicks - pickupTicks - removeTicks;
        state.PerfStashTicks = stashTicks > 0 ? stashTicks : 0;
        state.PerfNetCalls = netCalls;
    }

    readonly HashSet<string> _vacuumSessionLogged = new(StringComparer.OrdinalIgnoreCase);
    bool ClaimVacuumLog(ItemCatalog.BaseType type, string itemName)
    {
        string key = !string.IsNullOrEmpty(type.Id) ? type.Id : (!string.IsNullOrEmpty(type.Name) ? type.Name : type.Hash.ToString(CultureInfo.InvariantCulture));
        lock (_debugLogLock) return _vacuumSessionLogged.Add(key);
    }
    void LogVacuumStashed(PlayerState state, ItemCatalog.BaseType type, string itemName, int count, string target)
    {
        EnsureStashProfileLogged();
        state.AreaPicked++;
        if (target.Contains("Locker", StringComparison.OrdinalIgnoreCase)) state.AreaLockers++;
        if (!ClaimVacuumLog(type, itemName)) return;
        DebugLog($"[Vacuum] Stashed {itemName} x{count} -> {target}");
    }
    void LogVacuumSkip(PlayerState state, Player player, ItemCatalog.BaseType type, string metadata, string reasonKey, string reasonText)
    {
        string meta = string.IsNullOrWhiteSpace(metadata) ? (string.IsNullOrEmpty(type.Id) ? type.Name : type.Id) : metadata;
        string cls = string.IsNullOrEmpty(type.Class) ? "unknown" : type.Class;
        string key = cls + "|" + meta + "|" + reasonKey;
        lock (_debugLogLock)
        {
            if (!state.VacuumSkipDedup.Add(key)) return;
        }
        if (reasonKey is "StashFull" or "LockerFull" or "NoMatchingTab" or "NoFreeInvSlot")
            state.AreaSkippedFull++;
        string name = string.IsNullOrEmpty(type.Name) ? meta : type.Name;
        DebugLog($"[SKIP] meta='{meta}' class='{cls}' item='{name}' reason={reasonText}");
    }
    static bool IsSkillGem(ItemCatalog.BaseType type)
    {
        string cls = type.Class ?? "";
        if (cls.Equals("Active Skill Gem", StringComparison.OrdinalIgnoreCase)
            || cls.Equals("Support Skill Gem", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("SkillGem", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Gem", StringComparison.OrdinalIgnoreCase))
            return true;
        return !string.IsNullOrEmpty(type.Id)
            && type.Id.StartsWith("Metadata/Items/Gems/", StringComparison.OrdinalIgnoreCase);
    }

    // Towns and hideouts never run loot vacuum (no scanning/tick work there).
    static bool IsActiveHeistOrDeepwaterArea(Player player)
    {
        var layout = player.Layout;
        string areaId = layout?.Id ?? "";
        string areaName = "";
        if (layout is not null)
            try { areaName = GetMemberValue(layout, "Name") as string ?? ""; } catch { }
        string text = areaId + "|" + areaName;
        bool heist = text.Contains("Heist", StringComparison.OrdinalIgnoreCase);
        if (heist && !text.Contains("Harbour", StringComparison.OrdinalIgnoreCase)
            && !text.Contains("Hideout", StringComparison.OrdinalIgnoreCase)) return true;
        bool deepwater = text.Contains("Deepwater", StringComparison.OrdinalIgnoreCase)
            || text.Contains("DeepWater", StringComparison.OrdinalIgnoreCase);
        return deepwater && !text.Contains("Hideout", StringComparison.OrdinalIgnoreCase)
            && !text.Contains("Harbour", StringComparison.OrdinalIgnoreCase);
    }

    static bool IsTownOrHideoutArea(Player player)
    {
        try
        {
            object? area = player.Instance?.World?.Area;
            if (area is not null)
            {
                if (GetMemberValue(area, "IsTown") is bool town && town) return true;
                if (GetMemberValue(area, "IsHideout") is bool hideout && hideout) return true;
                foreach (string member in new[] { "Name", "Id", "AreaId" })
                {
                    if (GetMemberValue(area, member) is string areaName
                        && areaName.StartsWith("Hideout", StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            var layout = player.Layout;
            if (layout is not null)
            {
                if (GetMemberValue(layout, "IsTown") is bool layoutTown && layoutTown) return true;
                if (GetMemberValue(layout, "IsHideout") is bool layoutHideout && layoutHideout) return true;
                if (!string.IsNullOrEmpty(layout.Id)
                    && layout.Id.StartsWith("Hideout", StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch { }
        return false;
    }

    static bool IsNecropolisCoffin(ItemCatalog.BaseType type, Item item)
    {
        if (item.TypeHash == unchecked((uint)-1617388099)) return true; // 2677579197u
        if (type.Id.Contains("NecropolisCorpse", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var component in type.Components)
        {
            if (component is not null && component.Contains("NecropolisCorpse", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static bool IsEssence(ItemCatalog.BaseType type, Item item) =>
        type.Id.Contains("Essence", StringComparison.OrdinalIgnoreCase)
        || type.Name.Contains("Essence", StringComparison.OrdinalIgnoreCase)
        || item.Rarity == ItemRarity.Unique && type.Id.Contains("RemnantOfCorruption", StringComparison.OrdinalIgnoreCase);

    static bool IsScarab(ItemCatalog.BaseType type, Item item)
    {
        static bool Matches(string? text) =>
            !string.IsNullOrEmpty(text)
            && (text.Contains("Scarab", StringComparison.OrdinalIgnoreCase)
                || text.Contains("/Scarabs/", StringComparison.OrdinalIgnoreCase)
                || text.Contains("MapFragment", StringComparison.OrdinalIgnoreCase));
        if (Matches(type.Id) || Matches(type.Name)) return true;
        foreach (var component in type.Components)
            if (component is not null && Matches(component)) return true;
        string cls = type.Class ?? "";
        return cls.Contains("Scarab", StringComparison.OrdinalIgnoreCase)
            || cls.Equals("MapFragment", StringComparison.OrdinalIgnoreCase)
            || cls.Equals("Map Fragment", StringComparison.OrdinalIgnoreCase);
    }

    static bool IsFragmentOrScarabOrInvitation(ItemCatalog.BaseType type, Item item)
    {
        // Scarabs, fragments, invitations, reliquary/vault keys and puzzle boxes are frequently
        // misclassified (MiscMapItem, or a MaxStack==1 Fragment/Key like Voidborn Reliquary Key and
        // Valdo's Puzzle Box). Match on Id/Name, metadata paths and MapFragment/Scarab components;
        // class just has to be one of the plausible loot classes (not an equipable/DivinationCard).
        if (IsScarab(type, item)) return true;
        bool looksLike = type.Id.Contains("Fragment", StringComparison.OrdinalIgnoreCase)
            || type.Id.Contains("Invitation", StringComparison.OrdinalIgnoreCase)
            || type.Id.Contains("Reliquary", StringComparison.OrdinalIgnoreCase)
            || type.Id.Contains("VaultKey", StringComparison.OrdinalIgnoreCase)
            || type.Id.Contains("PuzzleBox", StringComparison.OrdinalIgnoreCase)
            || type.Id.Contains("Key", StringComparison.OrdinalIgnoreCase);
        if (!looksLike) return false;
        return type.Class is "MapFragment" or "StackableCurrency" or "MiscMapItem" or "Fragment" or "Currency";
    }

    static bool IsFossilOrResonator(ItemCatalog.BaseType type, Item item) =>
        type.Id.Contains("Fossil", StringComparison.OrdinalIgnoreCase)
        || type.Id.Contains("Resonator", StringComparison.OrdinalIgnoreCase);

    static bool IsOilOrExtractor(ItemCatalog.BaseType type, Item item) =>
        type.Id.Contains("Oil", StringComparison.OrdinalIgnoreCase)
        || type.Id.Contains("OilExtractor", StringComparison.OrdinalIgnoreCase);

    static bool IsDeliriumItem(ItemCatalog.BaseType type, Item item) =>
        type.Id.Contains("Simulacrum", StringComparison.OrdinalIgnoreCase)
        || type.Id.Contains("DeliriumOrb", StringComparison.OrdinalIgnoreCase)
        || type.Id.Contains("Splinter", StringComparison.OrdinalIgnoreCase);

    static bool IsWombgift(ItemCatalog.BaseType type, Item item) =>
        type.Id.Contains("Wombgift", StringComparison.OrdinalIgnoreCase)
        || (type.Id.Contains("Breach", StringComparison.OrdinalIgnoreCase)
            && type.Id.Contains("Splinter", StringComparison.OrdinalIgnoreCase));

    static bool IsCatalyst(ItemCatalog.BaseType type, Item item) =>
        type.Id.Contains("Catalyst", StringComparison.OrdinalIgnoreCase)
        && !type.Id.Contains("Inscribed", StringComparison.OrdinalIgnoreCase);

    static readonly string[] DedicatedProfileTabTokens =
        ["Scarab", "Splinter", "Shard", "Essence", "Oil", "Catalyst", "Fragment", "Wombgift", "Simulacrum", "DeliriumOrb", "Fossil", "Resonator"];
    static readonly string[] BlightedMapTokens = ["Blighted", "UberBlight", "MapInfested"];
    static readonly string[] DeliriousMapTokens = ["Delirium", "Affliction"];
    static readonly string[] GuardianMapTokens =
        ["Guardian", "Shaper", "Elder", "Conqueror", "Synthesis", "Baran", "Veritania", "Al-Hezmin", "AlHezmin", "Drox", "Elderslayers"];

    static bool ContainsAnyToken(string? text, string[] tokens)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (string token in tokens)
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // Shards/splinters, essences, oils, catalysts and scarabs have their own profile tabs and never go to Expanded Currencies.
    static bool HasDedicatedProfileTab(ItemCatalog.BaseType type, Item item)
    {
        if (IsEssence(type, item) || IsFragmentOrScarabOrInvitation(type, item)
            || IsFossilOrResonator(type, item) || IsOilOrExtractor(type, item)
            || IsDeliriumItem(type, item) || IsWombgift(type, item) || IsCatalyst(type, item))
            return true;
        if (ContainsAnyToken(type.Id, DedicatedProfileTabTokens) || ContainsAnyToken(type.Name, DedicatedProfileTabTokens)) return true;
        foreach (var component in type.Components)
            if (component is not null && ContainsAnyToken(component, DedicatedProfileTabTokens)) return true;
        return false;
    }

    static bool LooksLikeMapItem(ItemCatalog.BaseType type, Item item)
    {
        if (CurrencyEffects.IsMap(item, type)) return true;
        if (type.Class is "Map" or "MiscMapItem") return true;
        foreach (var component in type.Components)
        {
            if (component is null) continue;
            if (component.Equals("Map", StringComparison.OrdinalIgnoreCase)
                || component.Contains("/Maps/", StringComparison.OrdinalIgnoreCase)
                || component.Contains("/Map/", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // Matches BaseType Id/Name/components plus item implicit/explicit mod names (Mods.dat Id/Name).
    static bool TypeOrModsMatch(ItemCatalog catalog, ItemCatalog.BaseType type, Item item, string[] tokens)
    {
        if (ContainsAnyToken(type.Id, tokens) || ContainsAnyToken(type.Name, tokens)) return true;
        foreach (var component in type.Components)
            if (component is not null && ContainsAnyToken(component, tokens)) return true;
        foreach (var have in item.Mods)
        {
            if (catalog.Mods.ByHash(have.Hash) is not { } mod) continue;
            if (ContainsAnyToken(mod.Id, tokens)) return true;
            try
            {
                if (GetMemberValue(mod, "Name") is string modName && ContainsAnyToken(modName, tokens)) return true;
            }
            catch { }
        }
        return false;
    }

    static bool IsBlightedMap(ItemCatalog catalog, ItemCatalog.BaseType type, Item item) =>
        TypeOrModsMatch(catalog, type, item, BlightedMapTokens);

    static bool IsDeliriousMap(ItemCatalog catalog, ItemCatalog.BaseType type, Item item) =>
        TypeOrModsMatch(catalog, type, item, DeliriousMapTokens);

    static bool MapPassesFilter(Player player, ItemCatalog.BaseType type, Item item, SettingsModel s, ItemCatalog catalog)
    {
        // Blighted, Blight-ravaged and Delirious maps are excluded completely (never picked, never notified).
        if (IsBlightedMap(catalog, type, item) || IsDeliriousMap(catalog, type, item)) return false;
        bool corrupted = IsCorruptedMap(type, item);
        // Special map categories come first; each has its own clean/corrupted checkbox pair.
        if (IsNightmareMap(catalog, type, item))
            return corrupted ? s.MapVacuumFilters.VacuumCorruptedNightmareMaps : s.MapVacuumFilters.VacuumNightmareMaps;
        if (IsGuardianMap(catalog, type, item))
            return corrupted ? s.MapVacuumFilters.VacuumCorruptedGuardianMaps : s.MapVacuumFilters.VacuumGuardianMaps;
        if (IsUniqueMap(type, item))
            return corrupted ? s.MapVacuumFilters.VacuumCorruptedUniqueMaps : s.MapVacuumFilters.VacuumUniqueMaps;

        int tier = MapTierOf(player, type, item);
        int minTier = Math.Clamp(s.MapVacuumFilters.MapVacuumMinTier, 1, 17);
        if (tier < 1 || tier < minTier || tier > 17) return false;
        if (item.Rarity == ItemRarity.Magic)
            return corrupted ? s.MapVacuumFilters.VacuumCorruptedMagicMaps : s.MapVacuumFilters.VacuumMagicMaps;
        if (item.Rarity == ItemRarity.Rare)
            return corrupted ? s.MapVacuumFilters.VacuumCorruptedRareMaps : s.MapVacuumFilters.VacuumRareMaps;
        return corrupted ? s.MapVacuumFilters.VacuumCorruptedNormalMaps : s.MapVacuumFilters.VacuumNormalMaps;
    }

    static bool IsUniqueMap(ItemCatalog.BaseType type, Item item) =>
        item.Rarity == ItemRarity.Unique
        || type.Id.Contains("Unique", StringComparison.OrdinalIgnoreCase)
        || type.Name.Contains("Unique", StringComparison.OrdinalIgnoreCase);

    static bool IsGuardianMap(ItemCatalog catalog, ItemCatalog.BaseType type, Item item) =>
        TypeOrModsMatch(catalog, type, item, GuardianMapTokens);

    static readonly string[] NightmareMapTokens = ["MapKeyNightmareBoss", "Nightmare"];

    static bool IsNightmareMap(ItemCatalog catalog, ItemCatalog.BaseType type, Item item) =>
        TypeOrModsMatch(catalog, type, item, NightmareMapTokens);

    static bool IsCorruptedMap(ItemCatalog.BaseType type, Item item) =>
        (GetBoolMember(item, "Corrupted") || GetBoolMember(item, "IsCorrupted"))
        || type.Id.Contains("Corrupt", StringComparison.OrdinalIgnoreCase)
        || type.Name.Contains("Corrupt", StringComparison.OrdinalIgnoreCase);

    static int MapTierOf(Player player, ItemCatalog.BaseType type, Item item)
    {
        var atlas = GetAtlasCatalog(player);
        if (atlas is not null)
        {
            var tier = atlas.TierOf(type.Hash);
            if (tier is int t && t >= 1 && t <= 17) return t;
        }
        return 0;
    }

    static AtlasCatalog? GetAtlasCatalog(Player player)
    {
        if (_atlasCatalog is not null) return _atlasCatalog;
        lock (_atlasLock)
        {
            if (_atlasCatalog is not null) return _atlasCatalog;
            try
            {
                _atlasCatalog = new AtlasCatalog(Game.ItemsFor(player), "data");
            }
            catch { _atlasCatalog = null!; }
            return _atlasCatalog;
        }
    }

    // ====================================================================================
    // Soft integration with Expanded Currencies mod (no hard reference, no depends)
    // ====================================================================================

    static bool ResolveExpandedDeposit()
    {
        try
        {
            _expandedTryDepositItem = AppDomain.CurrentDomain.GetData("localexile.expandedcurrencies.tryDepositItem")
                as Func<Player, Item, Task<bool>>;
        }
        catch { _expandedTryDepositItem = null; }
        return _expandedTryDepositItem is not null;
    }

    static async Task<bool> TryDepositExpandedAsync(Player player, Item item)
    {
        if (!ResolveExpandedDeposit() || _expandedTryDepositItem is not { } deposit) return false;
        try { return await deposit(player, item); }
        catch { return false; }
    }

    // ====================================================================================
    // Soft integration with native Expedition / Heist locker APIs (no hard reference)
    // ====================================================================================

    static bool ResolveLockerApis()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        if (_expeditionLockerType is null || _expeditionLockerRegionOf is null || _expeditionLockerStoreAffinity is null || _expeditionLockerLoadGameData is null)
        {
            _expeditionLockerType ??= FindTypeInModuleAssembly("expedition", "GameServer.Modules.Expedition.ExpeditionLocker")
                ?? FindLoadedType("GameServer.Modules.Expedition.ExpeditionLocker");
            if (_expeditionLockerType is not null)
            {
                _expeditionLockerRegionOf ??= _expeditionLockerType.GetMethods(flags).FirstOrDefault(m => m.Name == "RegionOf" && m.IsStatic
                    && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(uint));
                _expeditionLockerStoreAffinity ??= _expeditionLockerType.GetMethods(flags).FirstOrDefault(m => m.Name == "StoreFromAffinityAsync" && m.IsStatic
                    && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(Player)
                    && m.GetParameters()[1].ParameterType == typeof(byte) && m.GetParameters()[2].ParameterType == typeof(uint));
                _expeditionLockerLoadGameData ??= _expeditionLockerType.GetMethods(flags).FirstOrDefault(m => m.Name == "LoadGameData" && m.IsStatic
                    && m.GetParameters().Length == 0);
                _expeditionLockerRegions ??= _expeditionLockerType.GetProperty("Regions", flags);
            }
        }
        if (_heistLockerType is null || _heistLockerRegionOf is null || _heistLockerStoreAffinity is null || _heistLockerLoadGameData is null)
        {
            _heistLockerType ??= FindTypeInModuleAssembly("heist", "GameServer.Modules.Heist.HeistLocker")
                ?? FindLoadedType("GameServer.Modules.Heist.HeistLocker");
            if (_heistLockerType is not null)
            {
                _heistLockerRegionOf ??= _heistLockerType.GetMethods(flags).FirstOrDefault(m => m.Name == "RegionOf" && m.IsStatic
                    && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(uint));
                _heistLockerStoreAffinity ??= _heistLockerType.GetMethods(flags).FirstOrDefault(m => m.Name == "StoreFromAffinityAsync" && m.IsStatic
                    && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(Player)
                    && m.GetParameters()[1].ParameterType == typeof(byte) && m.GetParameters()[2].ParameterType == typeof(uint));
                _heistLockerLoadGameData ??= _heistLockerType.GetMethods(flags).FirstOrDefault(m => m.Name == "LoadGameData" && m.IsStatic
                    && m.GetParameters().Length == 0);
                _heistLockerRegions ??= _heistLockerType.GetProperty("Regions", flags);
            }
        }
        _expeditionLockerDirectStore ??= FindDirectLockerStore(_expeditionLockerType, flags);
        _heistLockerDirectStore ??= FindDirectLockerStore(_heistLockerType, flags);
        ResolveDeepwaterLockerApis();
        EnsureLockerDataLoaded(expedition: true);
        EnsureLockerDataLoaded(expedition: false);
        return LockerReady(expedition: true) && LockerReady(expedition: false);
    }

    static MethodInfo? FindDirectLockerStore(Type? type, BindingFlags flags)
    {
        if (type is null) return null;
        foreach (var m in type.GetMethods(flags))
        {
            if (!m.IsStatic || (m.Name != "Store" && m.Name != "StoreAsync")) continue;
            var ps = m.GetParameters();
            if (ps.Length == 2 && ps[0].ParameterType == typeof(Player) && ps[1].ParameterType == typeof(uint)) return m;
            if (ps.Length == 3 && ps[0].ParameterType == typeof(Player)
                && ((ps[1].ParameterType == typeof(byte) && ps[2].ParameterType == typeof(uint))
                    || (ps[1].ParameterType == typeof(uint) && ps[2].ParameterType == typeof(byte)))) return m;
        }
        return null;
    }

    static void ResolveDeepwaterLockerApis()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        if (_deepwaterLockerType is null)
        {
            _deepwaterLockerType = FindTypeInModuleAssembly("deepwater", "GameServer.Modules.Deepwater.DeepwaterLocker")
                ?? FindLoadedType("GameServer.Modules.Deepwater.DeepwaterLocker")
                ?? FindLoadedTypeBySimpleName("DeepwaterLocker");
        }
        if (_deepwaterLockerType is not null)
        {
            _deepwaterLockerRegionOf ??= _deepwaterLockerType.GetMethods(flags).FirstOrDefault(m => m.Name == "RegionOf" && m.IsStatic
                && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(uint));
            _deepwaterLockerStoreAffinity ??= _deepwaterLockerType.GetMethods(flags).FirstOrDefault(m => m.Name == "StoreFromAffinityAsync" && m.IsStatic
                && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(Player)
                && m.GetParameters()[1].ParameterType == typeof(byte) && m.GetParameters()[2].ParameterType == typeof(uint));
            _deepwaterLockerLoadGameData ??= _deepwaterLockerType.GetMethods(flags).FirstOrDefault(m => m.Name == "LoadGameData" && m.IsStatic
                && m.GetParameters().Length == 0);
            _deepwaterLockerRegions ??= _deepwaterLockerType.GetProperty("Regions", flags);
            _deepwaterLockerDirectStore ??= FindDirectLockerStore(_deepwaterLockerType, flags);
        }
        if (_deepwaterLockerType is null || _deepwaterLockerLoadGameData is null) return;
        if (LockerRegionCount(_deepwaterLockerRegions) > 0)
        {
            _deepwaterLockerDataLoaded = true;
            _deepwaterLockerLoadError = null;
            return;
        }
        long now = Environment.TickCount64;
        if (now < _deepwaterLockerNextLoadTick) return;
        _deepwaterLockerNextLoadTick = now + 5000;
        try
        {
            _deepwaterLockerLoadGameData.Invoke(null, null);
            if (LockerRegionCount(_deepwaterLockerRegions) > 0)
            {
                _deepwaterLockerDataLoaded = true;
                _deepwaterLockerLoadError = null;
            }
            else
            {
                _deepwaterLockerDataLoaded = false;
                _deepwaterLockerLoadError = "no-regions";
            }
        }
        catch (Exception e)
        {
            _deepwaterLockerDataLoaded = false;
            _deepwaterLockerLoadError = "load-error:" + e.GetBaseException().Message;
        }
    }

    static int LockerRegionCount(PropertyInfo? regions)
    {
        if (regions is null) return 0;
        try { return regions.GetValue(null) is System.Collections.ICollection c ? c.Count : 0; }
        catch { return 0; }
    }

    static void EnsureLockerDataLoaded(bool expedition)
    {
        Type? type = expedition ? _expeditionLockerType : _heistLockerType;
        MethodInfo? load = expedition ? _expeditionLockerLoadGameData : _heistLockerLoadGameData;
        PropertyInfo? regions = expedition ? _expeditionLockerRegions : _heistLockerRegions;
        if (type is null || load is null) return;
        if (LockerRegionCount(regions) > 0)
        {
            if (expedition) { _expeditionLockerDataLoaded = true; _expeditionLockerLoadError = null; }
            else { _heistLockerDataLoaded = true; _heistLockerLoadError = null; }
            return;
        }
        long now = Environment.TickCount64;
        if (expedition)
        {
            if (now < _expeditionLockerNextLoadTick) return;
            _expeditionLockerNextLoadTick = now + 5000;
        }
        else
        {
            if (now < _heistLockerNextLoadTick) return;
            _heistLockerNextLoadTick = now + 5000;
        }
        try
        {
            load.Invoke(null, null);
            if (LockerRegionCount(regions) > 0)
            {
                if (expedition) { _expeditionLockerDataLoaded = true; _expeditionLockerLoadError = null; }
                else { _heistLockerDataLoaded = true; _heistLockerLoadError = null; }
            }
            else
            {
                if (expedition) { _expeditionLockerDataLoaded = false; _expeditionLockerLoadError = "no-regions"; }
                else { _heistLockerDataLoaded = false; _heistLockerLoadError = "no-regions"; }
            }
        }
        catch (Exception e)
        {
            if (expedition) { _expeditionLockerDataLoaded = false; _expeditionLockerLoadError = "load-error:" + e.GetBaseException().Message; }
            else { _heistLockerDataLoaded = false; _heistLockerLoadError = "load-error:" + e.GetBaseException().Message; }
        }
    }

    static bool LockerReady(bool expedition)
    {
        Type? type = expedition ? _expeditionLockerType : _heistLockerType;
        MethodInfo? regionOf = expedition ? _expeditionLockerRegionOf : _heistLockerRegionOf;
        MethodInfo? store = expedition ? _expeditionLockerStoreAffinity : _heistLockerStoreAffinity;
        MethodInfo? load = expedition ? _expeditionLockerLoadGameData : _heistLockerLoadGameData;
        if (type is null || regionOf is null || store is null || load is null) return false;
        bool loaded = expedition ? _expeditionLockerDataLoaded : _heistLockerDataLoaded;
        PropertyInfo? regions = expedition ? _expeditionLockerRegions : _heistLockerRegions;
        return loaded && LockerRegionCount(regions) > 0;
    }

    static string LockerUnavailableReason(bool expedition)
    {
        Type? type = expedition ? _expeditionLockerType : _heistLockerType;
        if (type is null) return "no-type";
        MethodInfo? regionOf = expedition ? _expeditionLockerRegionOf : _heistLockerRegionOf;
        MethodInfo? store = expedition ? _expeditionLockerStoreAffinity : _heistLockerStoreAffinity;
        MethodInfo? load = expedition ? _expeditionLockerLoadGameData : _heistLockerLoadGameData;
        if (regionOf is null || store is null) return "no-method";
        if (load is null) return "no-load";
        bool loaded = expedition ? _expeditionLockerDataLoaded : _heistLockerDataLoaded;
        string? error = expedition ? _expeditionLockerLoadError : _heistLockerLoadError;
        if (!loaded) return string.IsNullOrWhiteSpace(error) ? "no-regions" : error;
        PropertyInfo? regions = expedition ? _expeditionLockerRegions : _heistLockerRegions;
        if (LockerRegionCount(regions) <= 0) return "no-regions";
        return "unavailable";
    }

    static string LockerBindingStatus(bool expedition)
    {
        if (LockerReady(expedition)) return "bound";
        string reason = LockerUnavailableReason(expedition).Replace('\r', ' ').Replace('\n', ' ').Replace(',', ';');
        if (reason.Length > 64) reason = reason[..64];
        return $"missing({reason})";
    }

    static bool LockerHasRegion(MethodInfo? regionOf, uint typeHash)
    {
        if (regionOf is null) return false;
        try { return regionOf.Invoke(null, new object?[] { typeHash }) is not null; }
        catch { return false; }
    }

    // Expedition reroll currencies and artifacts are the StackableCurrency entries in ExpeditionStorageLayout.
    static bool IsExpeditionLockerCurrency(ItemCatalog.BaseType type)
    {
        ResolveLockerApis();
        if (_expeditionLockerStoreAffinity is null || !LockerReady(expedition: true) || type.Class != "StackableCurrency") return false;
        return LockerHasRegion(_expeditionLockerRegionOf, type.Hash);
    }

    static bool IsHeistRogueMarker(ItemCatalog.BaseType type)
    {
        ResolveLockerApis();
        if (_heistLockerStoreAffinity is null) return false;
        return string.Equals(type.Id, "Metadata/Items/Heist/HeistCoin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(type.Name, "Rogue's Marker", StringComparison.OrdinalIgnoreCase);
    }

    static string LockerItemText(ItemCatalog.BaseType type, string? metadata) =>
        $"{type.Class}|{type.Id}|{type.Name}|{metadata ?? ""}";

    static bool IsHeistContractItem(ItemCatalog.BaseType type, string? metadata)
    {
        string text = LockerItemText(type, metadata);
        return text.Contains("HeistContract", StringComparison.OrdinalIgnoreCase)
            || (text.Contains("Heist", StringComparison.OrdinalIgnoreCase) && text.Contains("Contract", StringComparison.OrdinalIgnoreCase));
    }

    static bool IsHeistBlueprintItem(ItemCatalog.BaseType type, string? metadata)
    {
        string text = LockerItemText(type, metadata);
        return text.Contains("HeistBlueprint", StringComparison.OrdinalIgnoreCase)
            || (text.Contains("Heist", StringComparison.OrdinalIgnoreCase) && text.Contains("Blueprint", StringComparison.OrdinalIgnoreCase));
    }

    static bool IsExpeditionLogbookItem(ItemCatalog.BaseType type, string? metadata)
    {
        string text = LockerItemText(type, metadata);
        return text.Contains("ExpeditionLogbook", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Logbook", StringComparison.OrdinalIgnoreCase);
    }

    static bool IsDeepwaterChartItem(ItemCatalog.BaseType type, string? metadata)
    {
        string text = LockerItemText(type, metadata);
        return text.Contains("DeepwaterChart", StringComparison.OrdinalIgnoreCase)
            || (text.Contains("Deepwater", StringComparison.OrdinalIgnoreCase) && text.Contains("Chart", StringComparison.OrdinalIgnoreCase));
    }

    static bool IsDeadMansSulphurItem(ItemCatalog.BaseType type, string? metadata)
    {
        string text = LockerItemText(type, metadata);
        return text.Contains("Dead Man", StringComparison.OrdinalIgnoreCase)
            || text.Contains("DeadMan", StringComparison.OrdinalIgnoreCase);
    }

    // 1 = HeistLocker, 2 = ExpeditionLocker, 3 = DeepwaterLocker, 0 = no specialized locker.
    static int SpecializedLockerRoute(ItemCatalog.BaseType type, string? metadata, SettingsModel s)
    {
        if (s.MapVacuumFilters.VacuumHeistContracts && IsHeistContractItem(type, metadata)) return 1;
        if (s.MapVacuumFilters.VacuumHeistBlueprints && IsHeistBlueprintItem(type, metadata)) return 1;
        if (s.MapVacuumFilters.VacuumExpeditionLogbooks && IsExpeditionLogbookItem(type, metadata)) return 2;
        bool chart = IsDeepwaterChartItem(type, metadata);
        bool sulphur = IsDeadMansSulphurItem(type, metadata);
        if ((chart || sulphur) && (s.MapVacuumFilters.VacuumDeepwaterCharts || (sulphur && s.LootVacuum.CurrencyVacuumEnabled))) return 3;
        return 0;
    }

    async Task<(bool Stored, string Reason)> TryInvokeDirectLockerStoreAsync(Player player, MethodInfo method, byte affinity, uint inventoryItemId)
    {
        try
        {
            var ps = method.GetParameters();
            object?[] args;
            if (ps.Length == 2 && ps[0].ParameterType == typeof(Player) && ps[1].ParameterType == typeof(uint))
                args = [player, inventoryItemId];
            else if (ps.Length == 3 && ps[0].ParameterType == typeof(Player) && ps[1].ParameterType == typeof(byte) && ps[2].ParameterType == typeof(uint))
                args = [player, affinity, inventoryItemId];
            else if (ps.Length == 3 && ps[0].ParameterType == typeof(Player) && ps[1].ParameterType == typeof(uint) && ps[2].ParameterType == typeof(byte))
                args = [player, inventoryItemId, affinity];
            else return (false, "direct-store-signature");
            object? raw = method.Invoke(null, args);
            object? result = await AwaitReflectionTaskResultAsync(raw);
            if (result is null) return method.ReturnType == typeof(void) ? (true, "") : (false, "null-result");
            if (result is bool ok) return ok ? (true, "") : (false, "locker-refused-or-full");
            return GetBoolMember(result, "Stored") ? (true, "") : (false, "locker-refused-or-full");
        }
        catch (Exception e)
        {
            return (false, "error: " + e.GetBaseException().Message);
        }
    }

    // Hard blacklist for gear: no weapon, armour, jewellery, flask, jewel or similar may ever be vacuumed,
    // including when its name/component happens to contain a currency keyword such as "Omen" (e.g. Omen Wand).
    static readonly string[] EquipmentClassTokens =
    [
        "Wand", "Sceptre", "Dagger", "Sword", "Axe", "Mace", "Bow", "Staff", "Claw", "Quiver", "Shield",
        "Helmet", "Body Armour", "Gloves", "Boots", "Belt", "Ring", "Amulet", "Flask", "Jewel",
        "Tincture", "Trinket", "Relic", "Weapon", "Armour", "Equipment"
    ];
    static readonly string[] EquipmentPathPrefixes =
    [
        "Metadata/Items/Weapons/", "Metadata/Items/Armours/", "Metadata/Items/Rings/",
        "Metadata/Items/Amulets/", "Metadata/Items/Belts/", "Metadata/Items/Flasks/",
        "Metadata/Items/Jewels/", "Metadata/Items/Quivers/", "Metadata/Items/Shields/",
        "Metadata/Items/Tinctures/", "Metadata/Items/Trinkets/", "Metadata/Items/Relics/"
    ];

    static bool IsEquipmentPath(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (string prefix in EquipmentPathPrefixes)
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || text.Contains("/" + prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    static bool IsEquipmentItem(ItemCatalog.BaseType type)
    {
        string cls = type.Class ?? "";
        foreach (string token in EquipmentClassTokens)
            if (cls.Contains(token, StringComparison.OrdinalIgnoreCase)) return true;
        if (IsEquipmentPath(type.Id)) return true;
        foreach (string? component in type.Components)
            if (IsEquipmentPath(component)) return true;
        return false;
    }

    // Hard LootVacuum exclusions for items that have no dedicated Affinity tab: Forbidden/Research Tomes,
    // Sanctum relics, Alva's chronicles (Itemised Temple) and similar quest/account items.
    static bool IsLootVacuumHardExcluded(ItemCatalog.BaseType type)
    {
        // Expanded Currencies owns all Forbidden Crafting orbs (including Forbidden Orb of Siphoning):
        // never let the quest/account-item exclusion block them from the Expanded Currencies route.
        if (IsForbiddenCraftingOrb(type, null!)) return false;
        static bool Blocked(string? text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (text.Contains("Metadata/Items/Sanctum/", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Metadata/Items/Incursion/", StringComparison.OrdinalIgnoreCase)
                || text.Contains("ForbiddenTome", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Forbidden Tome", StringComparison.OrdinalIgnoreCase)
                || text.Contains("SanctumKey", StringComparison.OrdinalIgnoreCase)
                || text.Contains("SanctumFloor", StringComparison.OrdinalIgnoreCase)
                || text.Contains("ItemisedTemple", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Metadata/Items/Charms", StringComparison.OrdinalIgnoreCase)
                || text.Contains("WildwoodCharm", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Wildwood Charm", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Chronicle", StringComparison.OrdinalIgnoreCase))
                return true;
            return text.Contains("Sanctum", StringComparison.OrdinalIgnoreCase)
                && (text.Contains("Relic", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("Tome", StringComparison.OrdinalIgnoreCase));
        }
        if (Blocked(type.Id) || Blocked(type.Name)) return true;
        foreach (var component in type.Components)
            if (component is not null && Blocked(component)) return true;
        string cls = type.Class ?? "";
        return cls.Contains("Sanctum", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Relic", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Chronicle", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("Charm", StringComparison.OrdinalIgnoreCase)
            || cls.Contains("QuestItem", StringComparison.OrdinalIgnoreCase);
    }

    // Forbidden Crafting orbs use modded metadata/names (ForbiddenCraft, Forbidden Craft variants)
    // and must be offered to Expanded Currencies before any stash-tab fallback.
    static bool IsForbiddenCraftingOrb(ItemCatalog.BaseType type, Item item)
    {
        static bool Matches(string? text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.Contains("ForbiddenCraft", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Forbidden Craft", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Forbidden_Craft", StringComparison.OrdinalIgnoreCase)
                || text.Contains("ForbiddenOrb", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Forbidden Orb", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Forbidden_Orb", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Siphoning", StringComparison.OrdinalIgnoreCase);
        }
        if (Matches(type.Id) || Matches(type.Name)) return true;
        foreach (var component in type.Components)
            if (component is not null && Matches(component)) return true;
        return false;
    }

    // True for custom/modded currencies owned by Expanded Currencies (including Forbidden Crafting orbs).
    static bool IsModdedExpandedCurrency(ItemCatalog.BaseType type, Item item)
    {
        if (IsForbiddenCraftingOrb(type, item)) return true;
        if (IsEquipmentItem(type)) return false;
        static bool HasModdedMetadata(string? text) =>
            !string.IsNullOrEmpty(text)
            && (text.Contains("LocalExile", StringComparison.OrdinalIgnoreCase)
                || text.Contains("ModdedCurrency", StringComparison.OrdinalIgnoreCase)
                || text.Contains("CustomCurrency", StringComparison.OrdinalIgnoreCase)
                || text.Contains("ExpandedCurrenc", StringComparison.OrdinalIgnoreCase));
        if (HasModdedMetadata(type.Id) || HasModdedMetadata(type.Name)) return true;
        foreach (var component in type.Components)
            if (component is not null && HasModdedMetadata(component)) return true;
        static bool HasExpandedToken(string? text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.Contains("ReliquaryKey", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Reliquary Key", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Voidborn", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Tattoo", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Rune", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Scrying", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Recombinator", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Reflecting Mist", StringComparison.OrdinalIgnoreCase)
                || text.Contains("ReflectingMist", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Omen", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Ducat", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Barya", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Siphoning", StringComparison.OrdinalIgnoreCase)
                || text.Contains("ForbiddenOrb", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Forbidden Orb", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Forbidden_Orb", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Report", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Special", StringComparison.OrdinalIgnoreCase)
                || text.Contains("ModOrb", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Mod Orb", StringComparison.OrdinalIgnoreCase)
                || text.Contains("MOD ORBS", StringComparison.OrdinalIgnoreCase);
        }
        if (HasExpandedToken(type.Id) || HasExpandedToken(type.Name)) return true;
        foreach (var component in type.Components)
            if (component is not null && HasExpandedToken(component)) return true;
        return false;
    }

    // Expanded Currencies owns the final accept/reject decision via tryDepositItem; the vacuum only
    // broadens the pickup filter to all currency-like stacks and custom/mod-metadata stackables.
    bool IsExpandedCurrencyCandidate(ItemCatalog.BaseType type, Item item)
    {
        if (IsForbiddenCraftingOrb(type, item)) return true;
        if (type.Class == "Map" || type.Class == "DivinationCard" || CurrencyEffects.IsMap(item, type)) return false;
        if (IsSkillGem(type) || type.Quest is not null || IsNecropolisCoffin(type, item)) return false;
        static bool HasModdedMetadata(string? text) =>
            !string.IsNullOrEmpty(text)
            && (text.Contains("LocalExile", StringComparison.OrdinalIgnoreCase)
                || text.Contains("ModdedCurrency", StringComparison.OrdinalIgnoreCase)
                || text.Contains("CustomCurrency", StringComparison.OrdinalIgnoreCase)
                || text.Contains("ExpandedCurrenc", StringComparison.OrdinalIgnoreCase));
        bool moddedMetadata = HasModdedMetadata(type.Id) || HasModdedMetadata(type.Name);
        foreach (var component in type.Components)
            if (component is not null && HasModdedMetadata(component)) { moddedMetadata = true; break; }
        // Modded/Expanded currencies may use classes like Relic that the generic equipment blacklist
        // rejects; let tryDepositItem decide for explicit modded metadata before those filters.
        if (moddedMetadata) return true;
        if (IsModdedExpandedCurrency(type, item)) return true;
        if (IsEquipmentItem(type)) return false;
        if (IsLootVacuumHardExcluded(type)) return false;
        // Universal delegate-driven routing: with ModdedCurrencyToExpandedStash enabled, every item
        // that survives the blacklist/equipment filters is offered to Expanded Currencies first;
        // tryDepositItem is the authoritative accept/reject check.
        if (Settings().LootVacuum.ModdedCurrencyToExpandedStash) return true;
        static bool HasCurrencyMetadata(string? text) =>
            !string.IsNullOrEmpty(text)
            && (text.Contains("ExpandedCurrenc", StringComparison.OrdinalIgnoreCase)
                || text.Contains("ModdedCurrency", StringComparison.OrdinalIgnoreCase)
                || text.Contains("CustomCurrency", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Currency", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Ducat", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Barya", StringComparison.OrdinalIgnoreCase)
                || text.Contains("ReflectingMist", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Reflecting Mist", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Tattoo", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Omen", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Rune", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Report", StringComparison.OrdinalIgnoreCase)
                || text.Contains("ForbiddenOrb", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Forbidden Orb", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Siphoning", StringComparison.OrdinalIgnoreCase));
        if (type.Class == "StackableCurrency"
            || (type.Class?.Contains("Currency", StringComparison.OrdinalIgnoreCase) ?? false)
            || (type.Class?.Contains("Tattoo", StringComparison.OrdinalIgnoreCase) ?? false)
            || (type.Class?.Contains("Omen", StringComparison.OrdinalIgnoreCase) ?? false)
            || (type.Class?.Contains("Rune", StringComparison.OrdinalIgnoreCase) ?? false)
            || (type.Class?.Contains("Report", StringComparison.OrdinalIgnoreCase) ?? false))
            return true;
        if (HasCurrencyMetadata(type.Id) || HasCurrencyMetadata(type.Name)) return true;
        foreach (var component in type.Components)
            if (component is not null && HasCurrencyMetadata(component)) return true;
        return false;
    }

    static PlayerInventories? FindPlayerInventories(Player player)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var roots = new List<object>();
        try { if (player.Instance is { } inst) roots.Add(inst); } catch { }
        roots.Add(player);
        try { if (Program.PlayerOf(player) is { } modPlayer) roots.Add(modPlayer); } catch { }
        foreach (object root in roots)
        {
            if (root is PlayerInventories direct) return direct;
            foreach (string name in new[] { "Inventories", "PlayerInventories", "Inventory", "Items", "ItemInventories" })
            {
                try { if (GetMemberValue(root, name) is PlayerInventories hit) return hit; } catch { }
            }
            foreach (var prop in root.GetType().GetProperties(flags))
            {
                if (prop.GetIndexParameters().Length != 0 || !typeof(PlayerInventories).IsAssignableFrom(prop.PropertyType)) continue;
                try { if (prop.GetValue(root) is PlayerInventories hit) return hit; } catch { }
            }
            foreach (var field in root.GetType().GetFields(flags))
            {
                if (!typeof(PlayerInventories).IsAssignableFrom(field.FieldType)) continue;
                try { if (field.GetValue(root) is PlayerInventories hit) return hit; } catch { }
            }
        }
        if (ResolveInventoryAccessor() is { } accessor)
        {
            try { if (accessor.Invoke(null, new object?[] { player }) is PlayerInventories hit) return hit; } catch { }
        }
        return null;
    }

    static MethodInfo? ResolveInventoryAccessor()
    {
        if (_inventoryAccessorMethod is not null) return _inventoryAccessorMethod;
        if (_inventoryAccessorScanned) return null;
        _inventoryAccessorScanned = true;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var preferred = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "ItemsOf", "InventoriesOf", "InventoryOf", "GetInventories", "FindInventories" };
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.IsDynamic) continue;
            Type?[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types ?? []; }
            catch { continue; }
            foreach (var type in types)
            {
                if (type is null) continue;
                MethodInfo[] methods;
                try { methods = type.GetMethods(flags); } catch { continue; }
                foreach (var method in methods)
                {
                    if (method.ReturnType != typeof(PlayerInventories)) continue;
                    var parameters = method.GetParameters();
                    if (parameters.Length != 1 || parameters[0].ParameterType != typeof(Player)) continue;
                    bool byName = preferred.Contains(method.Name)
                        || (type.Name.Contains("PlayerInventories", StringComparison.OrdinalIgnoreCase)
                            && (method.Name is "Of" or "For"));
                    if (byName) return _inventoryAccessorMethod = method;
                }
            }
        }
        return null;
    }

    static List<(uint Id, ushort Stack)> SnapshotInventoryStacks(PlayerInventories inv)
    {
        var snapshot = new List<(uint Id, ushort Stack)>();
        foreach (byte row in new[] { PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory, PlayerInventories.Cursor })
            foreach (var it in inv.Items(row)) snapshot.Add((it.Id, it.Item.StackSize));
        return snapshot;
    }

    static (byte Row, uint Id, int Amount, ushort PreviousStack, bool PreExisting)? FindPickedInventoryItem(PlayerInventories inv, List<(uint Id, ushort Stack)> before, uint typeHash)
    {
        var old = new Dictionary<uint, ushort>();
        foreach (var (id, stack) in before) old[id] = stack;
        foreach (byte row in new[] { PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory, PlayerInventories.Cursor })
            foreach (var it in inv.Items(row))
            {
                if (it.Item.TypeHash != typeHash) continue;
                if (old.TryGetValue(it.Id, out ushort prev))
                {
                    if (it.Item.StackSize > prev)
                        return (row, it.Id, it.Item.StackSize - prev, prev, true);
                    continue;
                }
                return (row, it.Id, it.Item.StackSize, 0, false);
            }
        return null;
    }

    async Task<bool> RevertPickedInventoryAsync(Player player, PlayerInventories inv, byte row, uint invItemId, ushort previousStack, bool preExisting)
    {
        InventoryItem? changed = null;
        bool removed = false;
        if (preExisting)
        {
            changed = inv.SetStackSize(row, invItemId, previousStack);
        }
        else
        {
            if (inv.Remove(row, invItemId) is not null) removed = true;
        }
        if (!removed && changed is null) return false;
        try
        {
            await Program.PlayerOf(player).Send(InstanceItems.InventoryChange(
                    PlayerInventories.InventoryId(row), inv.NextRevision(row),
                    [invItemId], changed is null ? [] : [changed]),
                "0x00bf zenexile vacuum protected pickup revert");
        }
        catch (Exception e)
        {
            DebugLog($"[Vacuum] Pickup revert sync error: {e.GetBaseException().Message}");
        }
        return true;
    }

    static async Task<object?> AwaitReflectionTaskResultAsync(object? value)
    {
        if (value is Task task)
        {
            await task.ConfigureAwait(false);
            try { return task.GetType().GetProperty("Result")?.GetValue(task); } catch { return null; }
        }
        if (value is null) return null;
        Type vt = value.GetType();
        if (vt.IsGenericType && vt.GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            try
            {
                if (vt.GetMethod("AsTask")?.Invoke(value, null) is Task inner)
                {
                    await inner.ConfigureAwait(false);
                    return inner.GetType().GetProperty("Result")?.GetValue(inner);
                }
            }
            catch { }
        }
        return value;
    }

    async Task<(bool Stored, string Reason)> TryStoreToLockerAsync(Player player, MethodInfo method, byte affinity, uint inventoryItemId)
    {
        try
        {
            object? raw = method.Invoke(null, new object?[] { player, affinity, inventoryItemId });
            object? result = await AwaitReflectionTaskResultAsync(raw);
            if (result is null) return (false, "null-result");
            return GetBoolMember(result, "Stored") ? (true, "") : (false, "locker-refused-or-full");
        }
        catch (Exception e)
        {
            return (false, "error: " + e.GetBaseException().Message);
        }
    }

    void LogLockerFailureOnce(string locker, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) reason = "unknown";
        string key = locker + "|" + reason;
        lock (_lockerFailureLogLock)
        {
            if (!_lockerFailureLogged.Add(key)) return;
        }
        DebugLog($"[WARN] [Vacuum:Locker] {locker} refused: {reason}");
    }

    // Locker full/unavailable after the native pickup: move only the freshly picked amount to the preferred
    // vault/stash tabs. Existing player stacks (main inventory or ExpandedInventory/backpack) are never removed.
    async Task<(bool Stored, int Left, string? Target)> TryStashInventoryStackAsync(
        Player player, AccountStash stash, PlayerInventories inv, byte row, uint invItemId,
        ItemCatalog.BaseType type, List<int> profileTabs, List<int> generalTabs, bool expandedAvailable,
        int pickedAmount, ushort previousStack, bool preExisting)
    {
        var live = inv.Items(row).FirstOrDefault(i => i.Id == invItemId);
        if (live is null || pickedAmount <= 0) return (false, pickedAmount, null);
        int left = pickedAmount;
        int storedTotal = 0;
        int expandedStored = 0;
        string? target = null;

        async Task StoreTabsAsync(List<int> tabs)
        {
            foreach (int tab in tabs)
            {
                if (left == 0) break;
                var part = live.Item with { StackSize = (ushort)left };
                string why = "";
                var stacked = stash.AddStacked(tab, part, Game.ShapeOf, out why);
                if (stacked is null || !stacked.Any) continue;
                int stored = left - stacked.Left;
                if (stored <= 0) continue;
                string label = $"tab {tab} ({stash.NameOf(tab)})";
                await Game.SendTabChange(player, stash, tab,
                    [.. stacked.Changed.Select(i => i.Id)],
                    [.. stacked.Changed, .. stacked.Added],
                    $"0x00bf zenexile vacuum {label}: {type.Name} x{stored}");
                storedTotal += stored;
                target ??= label;
                left = stacked.Left;
            }
        }

        bool preferExpanded = left > 0
            && Settings().LootVacuum.ModdedCurrencyToExpandedStash
            && IsExpandedCurrencyCandidate(type, live.Item);
        bool expandedEligible = (preferExpanded || (expandedAvailable
                && (IsModdedExpandedCurrency(type, live.Item) || (Settings().LootVacuum.ModdedCurrencyToExpandedStash && IsExpandedCurrencyCandidate(type, live.Item)))))
            && left > 0 && !LooksLikeMapItem(type, live.Item);
        if (expandedEligible)
        {
            int before = left;
            if (await TryDepositExpandedAsync(player, live.Item with { StackSize = (ushort)left }))
            {
                storedTotal += before;
                expandedStored += before;
                target = "ExpandedCurrencies";
                left = 0;
            }
        }
        // ExpandedCurrencies is preferred, never a hard blocker: rejected/disabled items fall back to tabs.
        if (left > 0) await StoreTabsAsync(profileTabs);
        if (left > 0) await StoreTabsAsync(generalTabs);
        if (storedTotal <= 0) return (false, pickedAmount, null);

        // Remove only the freshly picked delta: restore a pre-existing stack to its previous size and
        // delete a newly created pickup stack. Any unstored remainder is returned to ground by the caller.
        InventoryItem? changed = null;
        bool removed = false;
        if (preExisting)
        {
            changed = inv.SetStackSize(row, invItemId, previousStack);
        }
        else
        {
            if (inv.Remove(row, invItemId) is not null) removed = true;
        }
        if (removed || changed is not null)
        {
            try
            {
                await Program.PlayerOf(player).Send(InstanceItems.InventoryChange(
                        PlayerInventories.InventoryId(row), inv.NextRevision(row),
                        [invItemId], changed is null ? [] : [changed]),
                    "0x00bf zenexile vacuum locker fallback inventory sync");
            }
            catch (Exception e)
            {
                DebugLog($"[Vacuum] Locker fallback inventory sync error: {e.GetBaseException().Message}");
            }
        }
        if (expandedStored > 0 && storedTotal == expandedStored) target = "ExpandedCurrencies";
        return (true, left, target);
    }

    // ====================================================================================
    // Loot Vacuum — exact cyvsterrules scheme: ConditionalWeakTable<Player, Box>, 0.5 s tick
    // ====================================================================================

    const double VacuumEvery = 0.50;
    sealed class VacuumBox
    {
        public double Seconds;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly Dictionary<string, double> CategoryFullUntil = new(StringComparer.Ordinal);
        public readonly Dictionary<string, double> LastFullNotifyByItem = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, double> LastSkipLogByBaseId = new(StringComparer.OrdinalIgnoreCase);
    }
    static readonly ConditionalWeakTable<Player, VacuumBox> _vacuumClock = new();

    static bool VacuumActive(SettingsModel s) =>
        s.LootVacuum.CurrencyVacuumEnabled || s.MapVacuumFilters.MapVacuumEnabled
        || s.LootVacuum.EssenceVacuum || s.LootVacuum.FragmentVacuum || s.LootVacuum.DelveVacuum
        || s.LootVacuum.BlightVacuum || s.LootVacuum.DeliriumVacuum || s.LootVacuum.BreachVacuum
        || s.LootVacuum.UltimatumVacuum || s.LootVacuum.DivinationCardVacuum;

    async Task VacuumTick(Player player, double seconds)
    {
        if (!VacuumActive(Settings())) return;
        // No vacuum scanning in towns, hideouts, active Heist robberies or Deepwater dives.
        if (IsTownOrHideoutArea(player)) return;
        if (IsActiveHeistOrDeepwaterArea(player)) return;
        if (_disposed || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0
            || !player.Connection.PlayerSent || !Game.CurrentGameRules) return;
        if (Game.HardcoreProgressBlocked(player) || !GameEvents.AllowsLoot(player)) return;

        _lastPlayer = player;
        var box = _vacuumClock.GetOrCreateValue(player);
        box.Seconds += Math.Max(0, seconds);
        if (box.Seconds < VacuumEvery || !box.Gate.Wait(0)) return;
        try
        {
            box.Seconds = 0;
            var s = Settings();
            if (!VacuumActive(s)) return;
            await VacuumGroundItems(player, _states.GetOrCreateValue(player), box, s, seconds);
        }
        catch (Exception e)
        {
            _mod.Log($"ZenExile vacuum error: {e.Message}");
            DebugLog($"ZenExile vacuum error: {e}");
        }
        finally { box.Gate.Release(); }
    }

    // ====================================================================================
    // Stash tab selection (special affinity tabs first, then general; maps: affinity only)
    // ====================================================================================

    static readonly HashSet<byte> GeneralTabs = [0, 1, 7];
    static readonly HashSet<string> ExcludedTabKindNames = new(StringComparer.OrdinalIgnoreCase)
    { "Normal", "Premium", "Quad", "Folder" };
    static readonly ConcurrentDictionary<byte, string?> _tabKindNameCache = new();
    static HashSet<byte>? _mapTabKinds;

    static string? ResolveTabKindName(byte kind)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try { types = asm.GetTypes(); } catch { continue; }
            foreach (var type in types)
            {
                if (!type.IsEnum) continue;
                if (!type.Name.Equals("StashTabType", StringComparison.OrdinalIgnoreCase)
                    && !type.Name.Equals("InventoryType", StringComparison.OrdinalIgnoreCase)) continue;
                try { return Enum.GetName(type, kind); } catch { }
            }
        }
        return null;
    }

    static bool IsMapTypeName(string? name) =>
        !string.IsNullOrEmpty(name)
        && (name.Equals("Map", StringComparison.OrdinalIgnoreCase)
            || name.Equals("MapTab", StringComparison.OrdinalIgnoreCase)
            || name.Equals("MapStash", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".Map", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("MapTab", StringComparison.OrdinalIgnoreCase));

    static HashSet<byte> MapTabKinds()
    {
        if (_mapTabKinds is not null) return _mapTabKinds;
        var kinds = new HashSet<byte>();
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try { types = asm.GetTypes(); } catch { continue; }
            foreach (var type in types)
            {
                if (!type.IsEnum) continue;
                if (!type.Name.Equals("StashTabType", StringComparison.OrdinalIgnoreCase)
                    && !type.Name.Equals("InventoryType", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var name in Enum.GetNames(type))
                {
                    if (!IsMapTypeName(name)) continue;
                    try
                    {
                        object raw = Enum.Parse(type, name);
                        ulong value = Convert.ToUInt64(raw, CultureInfo.InvariantCulture);
                        if (value <= byte.MaxValue) kinds.Add((byte)value);
                    }
                    catch { }
                }
            }
        }
        return _mapTabKinds = kinds;
    }

    static bool IsMapTabKind(byte kind) => MapTabKinds().Contains(kind);

    static bool TabObjectLooksLikeMap(object? tab)
    {
        if (tab is null) return false;
        if (tab is string text) return IsMapTypeName(text);
        if (tab is Enum enumValue) return IsMapTypeName(enumValue.ToString());
        string typeName = tab.GetType().Name;
        if (typeName.Contains("MapTab", StringComparison.OrdinalIgnoreCase)
            || typeName.Contains("MapStash", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var name in new[] { "Type", "TabType", "InventoryType", "StashTabType", "Kind", "TabKind", "TypeName", "Name", "Affinity", "TabAffinity" })
        {
            object? value;
            try { value = GetMemberValue(tab, name); } catch { continue; }
            if (value is null) continue;
            bool affinity = name.Contains("Affinity", StringComparison.OrdinalIgnoreCase);
            if (value is string vs && (IsMapTypeName(vs) || (affinity && vs.Contains("Map", StringComparison.OrdinalIgnoreCase)))) return true;
            if (value is Enum ve && (IsMapTypeName(ve.ToString()) || (affinity && ve.ToString().Contains("Map", StringComparison.OrdinalIgnoreCase)))) return true;
            if (!affinity)
            {
                if (value is byte vb && IsMapTabKind(vb)) return true;
                if (value is int vi && vi >= 0 && vi <= byte.MaxValue && IsMapTabKind((byte)vi)) return true;
            }
        }
        return false;
    }

    static bool TabMetadataLooksLikeMap(AccountStash stash, int index)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        Type stashType = stash.GetType();
        foreach (var method in stashType.GetMethods(flags))
        {
            if (method.IsStatic || method.ReturnType == typeof(void)) continue;
            var ps = method.GetParameters();
            if (ps.Length != 1) continue;
            Type pt = ps[0].ParameterType;
            if (pt != typeof(int) && pt != typeof(byte) && pt != typeof(short) && pt != typeof(uint)) continue;
            string name = method.Name;
            bool isTypeProbe = name.Contains("Type", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Kind", StringComparison.OrdinalIgnoreCase);
            bool isInfoProbe = name.Contains("Tab", StringComparison.OrdinalIgnoreCase)
                && (name.Contains("Info", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Data", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Object", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Tab", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("GetTab", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("At", StringComparison.OrdinalIgnoreCase));
            if (!isTypeProbe && !isInfoProbe) continue;
            try
            {
                object? arg = Convert.ChangeType(index, pt, CultureInfo.InvariantCulture);
                object? result = method.Invoke(stash, new object?[] { arg });
                if (result is string rs) { if (IsMapTypeName(rs)) return true; }
                else if (result is Enum re) { if (IsMapTypeName(re.ToString())) return true; }
                else if (result is byte rb) { if (IsMapTabKind(rb)) return true; }
                else if (result is not null and not bool and not int) { if (TabObjectLooksLikeMap(result)) return true; }
            }
            catch { }
        }
        foreach (var member in stashType.GetMembers(flags))
        {
            object? value;
            try
            {
                if (member is PropertyInfo prop && prop.GetIndexParameters().Length == 0) value = prop.GetValue(stash);
                else if (member is FieldInfo field) value = field.GetValue(stash);
                else continue;
            }
            catch { continue; }
            if (value is not IEnumerable seq || value is string || value is IDictionary) continue;
            try
            {
                object? tab = null;
                if (value is IList list)
                {
                    if (index >= 0 && index < list.Count) tab = list[index];
                }
                else
                {
                    int i = 0;
                    foreach (var item in seq)
                    {
                        if (i++ == index) { tab = item; break; }
                    }
                }
                if (TabObjectLooksLikeMap(tab)) return true;
            }
            catch { }
        }
        return false;
    }

    static bool IsMapTab(AccountStash stash, int index, byte? kind) =>
        (kind is byte k && IsMapTabKind(k)) || TabMetadataLooksLikeMap(stash, index);

    // Hard exclusion for Normal/Premium/Quad/Folder tabs only: every specialized tab and subtab is allowed.
    static bool IsNormalOrQuadTab(AccountStash stash, int index, byte? kind)
    {
        if (kind is byte k)
        {
            string? kindName = _tabKindNameCache.GetOrAdd(k, ResolveTabKindName);
            if (!string.IsNullOrEmpty(kindName)) return ExcludedTabKindNames.Contains(kindName);
            if (GeneralTabs.Contains(k)) return true;
        }
        try
        {
            string name = stash.NameOf(index) ?? "";
            if (ExcludedTabKindNames.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase))) return true;
        }
        catch { }
        return false;
    }

    static List<int> TabsFor(AccountStash stash, uint itemTypeHash, bool mapsOnly = false)
    {
        var special = new List<int>();

        for (int index = 0; index < stash.Count; index++)
        {
            if (!stash.IsShownTab(index)) continue;
            byte? kind = stash.TabType(index);
            if (mapsOnly)
            {
                // Maps: profile Map Tab only (type/affinity), never Normal/Quad/general tabs [0, 1, 7].
                if (!IsNormalOrQuadTab(stash, index, kind) && IsMapTab(stash, index, kind)) special.Add(index);
                continue;
            }
            if (!stash.Holds(index, itemTypeHash)) continue;
            // Strict profile isolation: Normal/Premium/Quad tabs are never fallback destinations.
            if (IsNormalOrQuadTab(stash, index, kind)) continue;
            special.Add(index);
        }
        return special;
    }

    // Standard profile tabs and general tabs [0, 1, 7] separately, so Expanded Currencies is tried before general tabs.
    static void TabsForVacuumSplit(AccountStash stash, uint itemTypeHash, out List<int> profile, out List<int> general)
    {
        profile = [];
        general = [];
        for (int index = 0; index < stash.Count; index++)
        {
            if (!stash.IsShownTab(index)) continue;
            byte? kind = stash.TabType(index);
            if (IsNormalOrQuadTab(stash, index, kind)) continue;
            if (!stash.Holds(index, itemTypeHash)) continue;
            profile.Add(index);
        }
    }

    // Map Tab is a container tab; maps are deposited into a destination sub-tab (tier I-XVI, unique,
    // guardian or nested grid 1..6) resolved by AccountStash.MapDestination / MapChildren.
    static List<int> MapTabDestinations(AccountStash stash, int mapTab, Item item)
    {
        var dests = new List<int>();
        CollectMapTabCandidates(stash, mapTab, item, dests, 0);
        return dests;
    }

    static void CollectMapTabCandidates(AccountStash stash, int tab, Item item, List<int> dests, int depth)
    {
        if (depth > 4) return;
        int destination = -1;
        try { destination = stash.MapDestination(tab, item, Game.ShapeOf); } catch { }
        if (destination >= 0 && destination < stash.Count && destination != tab && !dests.Contains(destination))
            dests.Add(destination);

        IReadOnlyList<int> children;
        try { children = stash.MapChildren(tab); } catch { return; }
        if (children.Count == 0) return;
        for (int i = 0; i < children.Count; i++)
        {
            int child = children[i];
            if (child < 0 || child == tab) continue;
            bool holds = false;
            try { holds = stash.Holds(child, item); } catch { }
            if (holds && !dests.Contains(child)) dests.Add(child);
        }
        for (int i = 0; i < children.Count; i++)
        {
            int child = children[i];
            if (child < 0 || child == tab || depth >= 4) continue;
            IReadOnlyList<int> grandchildren = [];
            try { grandchildren = stash.MapChildren(child); } catch { }
            if (grandchildren.Count > 0) CollectMapTabCandidates(stash, child, item, dests, depth + 1);
        }
    }

    static bool TryReadDepositTabIndex(object? entry, out int index)
    {
        index = -1;
        if (entry is null) return false;
        if (entry is int i) { index = i; return true; }
        // Native DepositTabsFor returns IReadOnlyList<(int Tab, byte Type)>.
        if (entry is ValueTuple<int, byte> pair) { index = pair.Item1; return true; }
        if (entry is ITuple tuple && tuple.Length > 0 && tuple[0] is int ti) { index = ti; return true; }
        try { index = Convert.ToInt32(entry, CultureInfo.InvariantCulture); return true; }
        catch { return false; }
    }

    // Maps: native GameEvents.DepositTabsFor (T1-T17, uniques, Shaper/Elder/Sirus, special map subtabs) first;
    // fallback searches stash.Tabs for TabType/Affinity == Map. Normal/Quad/general tabs are always filtered out.
    static List<int> TabsForVacuum(Player player, AccountStash stash, Item item, bool mapsOnly)
    {
        if (!mapsOnly) return TabsFor(stash, item.TypeHash, false);

        var result = new List<int>();
        var seen = new HashSet<int>();
        object? raw = null;
        try { raw = GameEvents.DepositTabsFor(player, stash, item); } catch { raw = null; }
        if (raw is IEnumerable<int> nativeInts)
        {
            foreach (int index in nativeInts)
            {
                if (index < 0 || index >= stash.Count || !seen.Add(index)) continue;
                byte? kind = stash.TabType(index);
                if (IsNormalOrQuadTab(stash, index, kind)) continue;
                result.Add(index);
            }
        }
        else if (raw is IEnumerable seq)
        {
            foreach (object? entry in seq)
            {
                if (!TryReadDepositTabIndex(entry, out int index)) continue;
                if (index < 0 || index >= stash.Count || !seen.Add(index)) continue;
                byte? kind = stash.TabType(index);
                if (IsNormalOrQuadTab(stash, index, kind)) continue;
                result.Add(index);
            }
        }
        if (result.Count > 0) return result;

        // Fallback: no usable native tabs -> search TabType/Affinity == Map, still excluding Normal/Quad tabs.
        foreach (int index in TabsFor(stash, item.TypeHash, mapsOnly: true))
            if (seen.Add(index)) result.Add(index);
        return result;
    }

    void NotifyStashFull(Player player, VacuumBox box, string key, string itemName, string itemClass, string reason)
    {
        double now = Game.AreaTime(player);
        string throttleKey = key + "|" + reason;
        if (box.LastFullNotifyByItem.TryGetValue(throttleKey, out double last) && now >= last && now - last < 15.0) return;
        box.LastFullNotifyByItem[throttleKey] = now;
        static string B(bool v) => v ? "true" : "false";
        var l = Settings().LootVacuum;
        var m = Settings().MapVacuumFilters;
        DebugLog(FormattableString.Invariant(
            $"[WARN] StashFull: item='{itemName}' class='{itemClass}' reason='{reason}' flags(Cur={B(l.CurrencyVacuumEnabled)},Map={B(m.MapVacuumEnabled)},Div={B(l.DivinationCardVacuum)},Ess={B(l.EssenceVacuum)},Frag={B(l.FragmentVacuum)},Exp={B(l.ModdedCurrencyToExpandedStash)},HeistC={B(m.VacuumHeistContracts)},HeistB={B(m.VacuumHeistBlueprints)},ExpLog={B(m.VacuumExpeditionLogbooks)},DwChart={B(m.VacuumDeepwaterCharts)})"));
        try { Program.PlayerOf(player).Tell($"[ZenExile] Stash full for {itemName} — left on ground."); }
        catch { }
    }

    // ====================================================================================
    // Headhunter stolen-mod blocking via reflection (real removal from StolenMods)
    // ====================================================================================

    void ResolveHhReflection()
    {
        if (_hhReflectionResolved) return;
        _hhReflectionResolved = true;
        try
        {
            var stolenType = AppDomain.CurrentDomain.GetAssemblies()
                .SelectMany(a => a.GetTypes())
                .FirstOrDefault(t => t.Name == "StolenMods");
            if (stolenType is null) return;

            _stolenStacksField = stolenType.GetField("_stacks", BindingFlags.NonPublic | BindingFlags.Instance);
            _stolenLockField = stolenType.GetField("_lock", BindingFlags.NonPublic | BindingFlags.Instance);
            _stolenChangedField = stolenType.GetField("_changed", BindingFlags.NonPublic | BindingFlags.Instance);
            _stolenStatsMethod = stolenType.GetMethod("Stats", BindingFlags.Public | BindingFlags.Instance);
        }
        catch { }
    }

    // StolenMods.Stats is a method: IReadOnlyDictionary<uint, int> Stats(StolenMods? other = null)
    static IReadOnlyDictionary<uint, int>? GetStolenStats(object stolen)
    {
        try
        {
            if (_stolenStatsMethod is null) return null;
            // Stats has one optional parameter: reflection must pass the argument explicitly.
            var result = _stolenStatsMethod.Invoke(stolen, new object?[] { null });
            return result as IReadOnlyDictionary<uint, int>;
        }
        catch { return null; }
    }

    static bool _hhRarityResolved;
    static System.Reflection.MemberInfo? _hhRarityDirect;
    static System.Reflection.MemberInfo? _hhRarityContainer;
    static System.Reflection.MemberInfo? _hhRarityNested;
    static System.Reflection.MemberInfo? FindHhRarityMember(Type t, string name)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        return (System.Reflection.MemberInfo?)t.GetProperty(name, flags) ?? t.GetField(name, flags);
    }
    static object? ReadHhRarityMember(object target, System.Reflection.MemberInfo member) =>
        member is System.Reflection.PropertyInfo p ? p.GetValue(target) : ((System.Reflection.FieldInfo)member).GetValue(target);
    static bool IsBelowRareHhKill(KillContext kill)
    {
        if (!_hhRarityResolved)
        {
            _hhRarityResolved = true;
            var kt = kill.GetType();
            _hhRarityDirect = FindHhRarityMember(kt, "Rarity") ?? FindHhRarityMember(kt, "MonsterRarity");
            if (_hhRarityDirect is null)
            {
                foreach (var name in new[] { "Monster", "Victim", "Target", "Entity", "KilledMonster", "Killed" })
                {
                    var container = FindHhRarityMember(kt, name);
                    if (container is null) continue;
                    _hhRarityContainer = container;
                    var mt = container is System.Reflection.PropertyInfo cp ? cp.PropertyType : ((System.Reflection.FieldInfo)container).FieldType;
                    if (mt.IsGenericType) mt = mt.GetGenericArguments()[0];
                    _hhRarityNested = FindHhRarityMember(mt, "Rarity") ?? FindHhRarityMember(mt, "MonsterRarity");
                    if (_hhRarityNested is not null) break;
                }
            }
        }
        object? value;
        if (_hhRarityDirect is not null)
            value = ReadHhRarityMember(kill, _hhRarityDirect);
        else if (_hhRarityContainer is not null && _hhRarityNested is not null)
        {
            var container = ReadHhRarityMember(kill, _hhRarityContainer);
            if (container is null) return false;
            value = ReadHhRarityMember(container, _hhRarityNested);
        }
        else return false;
        string? rarity = value?.ToString();
        return string.Equals(rarity, "Normal", StringComparison.OrdinalIgnoreCase)
            || string.Equals(rarity, "Magic", StringComparison.OrdinalIgnoreCase);
    }
    void OnKillStripHh(KillContext kill)
    {
        var s = Settings();
        if (!s.HeadhunterFilter.HhNoShroudWalker && !s.HeadhunterFilter.HhNoIcePrison
            && !s.HeadhunterFilter.HhNoTemporalBubble && !s.HeadhunterFilter.HhNoEchoist
            && !s.HeadhunterFilter.HhNoManaSiphoner && !s.HeadhunterFilter.HhNoMagmaBarrier
            && !s.HeadhunterFilter.HhNoTrickster) return;
        if (IsBelowRareHhKill(kill)) return;
        if (_disposed) return;
        if (!Game.KilledByPlayerOrOwned(kill)) return;

        var player = kill.Player;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;

        StripBlockedHhMods(player, s);
    }

    // ====================================================================================
    // Player leaving / disconnect cleanup
    // ====================================================================================

    Task OnPlayerLeaving(Player player, string _)
    {
        if (_states.TryGetValue(player, out PlayerState? state))
        {
            try { EmitAreaSummary(player, state, state.LastAreaId); } catch { }
        }
        RemovePlayerState(player);
        return Task.CompletedTask;
    }
}
