using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using LocalExile.Client.Sdk.Raw;

namespace ZenExile.Client;

public sealed class ZenExileAutoOpenGroup
{
    [JsonPropertyName("AutoOpenEnabled")] public bool AutoOpenEnabled { get; set; } = false;
    [JsonPropertyName("AutoOpenRadius")] public int AutoOpenRadius { get; set; } = 45;
    [JsonPropertyName("AutoOpenStrongboxes")] public bool AutoOpenStrongboxes { get; set; }
    [JsonPropertyName("AutoOpenEssences")] public bool AutoOpenEssences { get; set; }
}

public sealed class ZenExileCharacterVisualsGroup
{
    [JsonPropertyName("FixedCharSize")] public bool FixedCharSize { get; set; } = false;
}

public sealed class ZenExileLootVacuumGroup
{
    [JsonPropertyName("CurrencyVacuumEnabled")] public bool CurrencyVacuumEnabled { get; set; } = false;
    [JsonPropertyName("ModdedCurrencyToExpandedStash")] public bool ModdedCurrencyToExpandedStash { get; set; } = false;
    [JsonPropertyName("CurrencyVacuumRadius")] public int CurrencyVacuumRadius { get; set; } = 60;
    [JsonPropertyName("EssenceVacuum")] public bool EssenceVacuum { get; set; } = false;
    [JsonPropertyName("FragmentVacuum")] public bool FragmentVacuum { get; set; } = false;
    [JsonPropertyName("DelveVacuum")] public bool DelveVacuum { get; set; } = false;
    [JsonPropertyName("BlightVacuum")] public bool BlightVacuum { get; set; } = false;
    [JsonPropertyName("DeliriumVacuum")] public bool DeliriumVacuum { get; set; } = false;
    [JsonPropertyName("BreachVacuum")] public bool BreachVacuum { get; set; } = false;
    [JsonPropertyName("UltimatumVacuum")] public bool UltimatumVacuum { get; set; } = false;
    [JsonPropertyName("DivinationCardVacuum")] public bool DivinationCardVacuum { get; set; } = false;
}

public sealed class ZenExileMapVacuumFiltersGroup
{
    [JsonPropertyName("MapVacuumEnabled")] public bool MapVacuumEnabled { get; set; } = false;
    [JsonPropertyName("MapVacuumRadius")] public int MapVacuumRadius { get; set; } = 60;
    [JsonPropertyName("MapVacuumMinTier")] public int MapVacuumMinTier { get; set; } = 1;
    [JsonPropertyName("VacuumNormalMaps")] public bool VacuumNormalMaps { get; set; } = false;
    [JsonPropertyName("VacuumCorruptedNormalMaps")] public bool VacuumCorruptedNormalMaps { get; set; } = false;
    [JsonPropertyName("VacuumMagicMaps")] public bool VacuumMagicMaps { get; set; } = false;
    [JsonPropertyName("VacuumCorruptedMagicMaps")] public bool VacuumCorruptedMagicMaps { get; set; } = false;
    [JsonPropertyName("VacuumRareMaps")] public bool VacuumRareMaps { get; set; } = false;
    [JsonPropertyName("VacuumCorruptedRareMaps")] public bool VacuumCorruptedRareMaps { get; set; } = false;
    [JsonPropertyName("VacuumUniqueMaps")] public bool VacuumUniqueMaps { get; set; } = false;
    [JsonPropertyName("VacuumCorruptedUniqueMaps")] public bool VacuumCorruptedUniqueMaps { get; set; } = false;
    [JsonPropertyName("VacuumNightmareMaps")] public bool VacuumNightmareMaps { get; set; } = false;
    [JsonPropertyName("VacuumCorruptedNightmareMaps")] public bool VacuumCorruptedNightmareMaps { get; set; } = false;
    [JsonPropertyName("VacuumGuardianMaps")] public bool VacuumGuardianMaps { get; set; } = false;
    [JsonPropertyName("VacuumCorruptedGuardianMaps")] public bool VacuumCorruptedGuardianMaps { get; set; } = false;
    [JsonPropertyName("VacuumExpeditionLogbooks")] public bool VacuumExpeditionLogbooks { get; set; } = false;
    [JsonPropertyName("VacuumHeistContracts")] public bool VacuumHeistContracts { get; set; } = false;
    [JsonPropertyName("VacuumHeistBlueprints")] public bool VacuumHeistBlueprints { get; set; } = false;
    [JsonPropertyName("VacuumDeepwaterCharts")] public bool VacuumDeepwaterCharts { get; set; } = false;
}

public sealed class ZenExileHeadhunterFilterGroup
{
    [JsonPropertyName("HhNoShroudWalker")] public bool HhNoShroudWalker { get; set; } = false;
    [JsonPropertyName("HhNoIcePrison")] public bool HhNoIcePrison { get; set; } = false;
    [JsonPropertyName("HhNoTemporalBubble")] public bool HhNoTemporalBubble { get; set; }
    [JsonPropertyName("HhNoEchoist")] public bool HhNoEchoist { get; set; }
    [JsonPropertyName("HhNoManaSiphoner")] public bool HhNoManaSiphoner { get; set; }
    [JsonPropertyName("HhNoMagmaBarrier")] public bool HhNoMagmaBarrier { get; set; }
    [JsonPropertyName("HhNoTrickster")] public bool HhNoTrickster { get; set; }
}

public sealed class ZenExileSettings
{
    [JsonPropertyName("AutoOpen")] public ZenExileAutoOpenGroup AutoOpen { get; set; } = new();
    [JsonPropertyName("CharacterVisuals")] public ZenExileCharacterVisualsGroup CharacterVisuals { get; set; } = new();
    [JsonPropertyName("LootVacuum")] public ZenExileLootVacuumGroup LootVacuum { get; set; } = new();
    [JsonPropertyName("MapVacuumFilters")] public ZenExileMapVacuumFiltersGroup MapVacuumFilters { get; set; } = new();
    [JsonPropertyName("HeadhunterFilter")] public ZenExileHeadhunterFilterGroup HeadhunterFilter { get; set; } = new();
}

// LECE ModSettingsService and this POCO share Group.Option keys; the embedded settings.json supplies the grouped schema while this class remains the typed value container and fallback.
public sealed class ZenExileLceSettings
{
    [JsonPropertyName("AutoOpen.AutoOpenEnabled")] public bool AutoOpenEnabled { get; set; } = false;
    [JsonPropertyName("AutoOpen.AutoOpenRadius")] public int AutoOpenRadius { get; set; } = 45;
    [JsonPropertyName("AutoOpen.AutoOpenStrongboxes")] public bool AutoOpenStrongboxes { get; set; }
    [JsonPropertyName("AutoOpen.AutoOpenEssences")] public bool AutoOpenEssences { get; set; }
    [JsonPropertyName("CharacterVisuals.FixedCharSize")] public bool FixedCharSize { get; set; } = false;
    [JsonPropertyName("LootVacuum.CurrencyVacuumEnabled")] public bool CurrencyVacuumEnabled { get; set; } = false;
    [JsonPropertyName("LootVacuum.ModdedCurrencyToExpandedStash")] public bool ModdedCurrencyToExpandedStash { get; set; } = false;
    [JsonPropertyName("LootVacuum.CurrencyVacuumRadius")] public int CurrencyVacuumRadius { get; set; } = 60;
    [JsonPropertyName("LootVacuum.EssenceVacuum")] public bool EssenceVacuum { get; set; } = false;
    [JsonPropertyName("LootVacuum.FragmentVacuum")] public bool FragmentVacuum { get; set; } = false;
    [JsonPropertyName("LootVacuum.DelveVacuum")] public bool DelveVacuum { get; set; } = false;
    [JsonPropertyName("LootVacuum.BlightVacuum")] public bool BlightVacuum { get; set; } = false;
    [JsonPropertyName("LootVacuum.DeliriumVacuum")] public bool DeliriumVacuum { get; set; } = false;
    [JsonPropertyName("LootVacuum.BreachVacuum")] public bool BreachVacuum { get; set; } = false;
    [JsonPropertyName("LootVacuum.UltimatumVacuum")] public bool UltimatumVacuum { get; set; } = false;
    [JsonPropertyName("LootVacuum.DivinationCardVacuum")] public bool DivinationCardVacuum { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.MapVacuumEnabled")] public bool MapVacuumEnabled { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.MapVacuumRadius")] public int MapVacuumRadius { get; set; } = 60;
    [JsonPropertyName("MapVacuumFilters.MapVacuumMinTier")] public int MapVacuumMinTier { get; set; } = 1;
    [JsonPropertyName("MapVacuumFilters.VacuumNormalMaps")] public bool VacuumNormalMaps { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.VacuumCorruptedNormalMaps")] public bool VacuumCorruptedNormalMaps { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.VacuumMagicMaps")] public bool VacuumMagicMaps { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.VacuumCorruptedMagicMaps")] public bool VacuumCorruptedMagicMaps { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.VacuumRareMaps")] public bool VacuumRareMaps { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.VacuumCorruptedRareMaps")] public bool VacuumCorruptedRareMaps { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.VacuumUniqueMaps")] public bool VacuumUniqueMaps { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.VacuumCorruptedUniqueMaps")] public bool VacuumCorruptedUniqueMaps { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.VacuumNightmareMaps")] public bool VacuumNightmareMaps { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.VacuumCorruptedNightmareMaps")] public bool VacuumCorruptedNightmareMaps { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.VacuumGuardianMaps")] public bool VacuumGuardianMaps { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.VacuumCorruptedGuardianMaps")] public bool VacuumCorruptedGuardianMaps { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.VacuumExpeditionLogbooks")] public bool VacuumExpeditionLogbooks { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.VacuumHeistContracts")] public bool VacuumHeistContracts { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.VacuumHeistBlueprints")] public bool VacuumHeistBlueprints { get; set; } = false;
    [JsonPropertyName("MapVacuumFilters.VacuumDeepwaterCharts")] public bool VacuumDeepwaterCharts { get; set; } = false;
    [JsonPropertyName("HeadhunterFilter.HhNoShroudWalker")] public bool HhNoShroudWalker { get; set; } = false;
    [JsonPropertyName("HeadhunterFilter.HhNoIcePrison")] public bool HhNoIcePrison { get; set; } = false;
    [JsonPropertyName("HeadhunterFilter.HhNoTemporalBubble")] public bool HhNoTemporalBubble { get; set; }
    [JsonPropertyName("HeadhunterFilter.HhNoEchoist")] public bool HhNoEchoist { get; set; }
    [JsonPropertyName("HeadhunterFilter.HhNoManaSiphoner")] public bool HhNoManaSiphoner { get; set; }
    [JsonPropertyName("HeadhunterFilter.HhNoMagmaBarrier")] public bool HhNoMagmaBarrier { get; set; }
    [JsonPropertyName("HeadhunterFilter.HhNoTrickster")] public bool HhNoTrickster { get; set; }

    public ZenExileSettings ToSettings() => new()
    {
        AutoOpen = new ZenExileAutoOpenGroup
        {
            AutoOpenEnabled = AutoOpenEnabled,
            AutoOpenRadius = Math.Clamp(AutoOpenRadius, 5, 200),
            AutoOpenStrongboxes = AutoOpenStrongboxes,
            AutoOpenEssences = AutoOpenEssences,
        },
        CharacterVisuals = new ZenExileCharacterVisualsGroup { FixedCharSize = FixedCharSize },
        LootVacuum = new ZenExileLootVacuumGroup
        {
            CurrencyVacuumEnabled = CurrencyVacuumEnabled,
            ModdedCurrencyToExpandedStash = ModdedCurrencyToExpandedStash,
            CurrencyVacuumRadius = Math.Clamp(CurrencyVacuumRadius, 5, 200),
            EssenceVacuum = EssenceVacuum,
            FragmentVacuum = FragmentVacuum,
            DelveVacuum = DelveVacuum,
            BlightVacuum = BlightVacuum,
            DeliriumVacuum = DeliriumVacuum,
            BreachVacuum = BreachVacuum,
            UltimatumVacuum = UltimatumVacuum,
            DivinationCardVacuum = DivinationCardVacuum,
        },
        MapVacuumFilters = new ZenExileMapVacuumFiltersGroup
        {
            MapVacuumEnabled = MapVacuumEnabled,
            MapVacuumRadius = Math.Clamp(MapVacuumRadius, 5, 200),
            MapVacuumMinTier = Math.Clamp(MapVacuumMinTier, 1, 17),
            VacuumNormalMaps = VacuumNormalMaps,
            VacuumCorruptedNormalMaps = VacuumCorruptedNormalMaps,
            VacuumMagicMaps = VacuumMagicMaps,
            VacuumCorruptedMagicMaps = VacuumCorruptedMagicMaps,
            VacuumRareMaps = VacuumRareMaps,
            VacuumCorruptedRareMaps = VacuumCorruptedRareMaps,
            VacuumUniqueMaps = VacuumUniqueMaps,
            VacuumCorruptedUniqueMaps = VacuumCorruptedUniqueMaps,
            VacuumNightmareMaps = VacuumNightmareMaps,
            VacuumCorruptedNightmareMaps = VacuumCorruptedNightmareMaps,
            VacuumGuardianMaps = VacuumGuardianMaps,
            VacuumCorruptedGuardianMaps = VacuumCorruptedGuardianMaps,
            VacuumExpeditionLogbooks = VacuumExpeditionLogbooks,
            VacuumHeistContracts = VacuumHeistContracts,
            VacuumHeistBlueprints = VacuumHeistBlueprints,
            VacuumDeepwaterCharts = VacuumDeepwaterCharts,
        },
        HeadhunterFilter = new ZenExileHeadhunterFilterGroup
        {
            HhNoShroudWalker = HhNoShroudWalker,
            HhNoIcePrison = HhNoIcePrison,
            HhNoTemporalBubble = HhNoTemporalBubble,
            HhNoEchoist = HhNoEchoist,
            HhNoManaSiphoner = HhNoManaSiphoner,
            HhNoMagmaBarrier = HhNoMagmaBarrier,
            HhNoTrickster = HhNoTrickster,
        },
    };
}

public sealed record ZenExileSettingsSync(
    ZenExileAutoOpenGroup AutoOpen,
    ZenExileCharacterVisualsGroup CharacterVisuals,
    ZenExileLootVacuumGroup LootVacuum,
    ZenExileMapVacuumFiltersGroup MapVacuumFilters,
    ZenExileHeadhunterFilterGroup HeadhunterFilter);

public sealed record ZenExileSyncAck(bool Applied, string? Character, string? AreaId);

internal static class ZenExileEmbeddedSettings
{
    private const string SchemaFileName = "settings.json";
    private const string ResourceSuffix = ".settings.json";

#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void Initialize()
    {
        try
        {
            string directory = Path.GetDirectoryName(typeof(ZenExileEmbeddedSettings).Assembly.Location) ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(directory)) EnsureSchemaFile(directory);
        }
        catch { }
    }
#pragma warning restore CA2255

    internal static void EnsureSchemaFile(string modDirectory)
    {
        if (string.IsNullOrWhiteSpace(modDirectory)) return;
        var assembly = typeof(ZenExileEmbeddedSettings).Assembly;
        string? resourceName = null;
        foreach (string candidate in assembly.GetManifestResourceNames())
        {
            if (candidate.EndsWith(ResourceSuffix, StringComparison.OrdinalIgnoreCase)) { resourceName = candidate; break; }
        }
        if (resourceName is null) return;
        using Stream? stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null) return;
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string json = reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        Directory.CreateDirectory(modDirectory);
        string target = Path.Combine(modDirectory, SchemaFileName);
        string temp = target + ".tmp." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        File.WriteAllText(temp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temp, target, overwrite: true);
    }

    internal static void TryReloadSchema(IClientContext context)
    {
        try
        {
            object service = context.Settings;
            MethodInfo? reload = service.GetType().GetMethod(
                "LoadSchemaFromDisk",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                types: new[] { typeof(string) },
                modifiers: null);
            if (reload is null) return;
            string title = service.GetType().GetProperty("ModId")?.GetValue(service) as string ?? "ZenExile";
            reload.Invoke(service, new object?[] { title });
        }
        catch { }
    }
}

public sealed class ZenExileClientMod : IClientMod, IDisposable
{
    private const string LogFileName = "ZenExile_client_debug.log";
    private const string SyncMessageType = "ZenExileSettingsSync";
    private const string AckMessageType = "ZenExileSyncAck";
    private const int MaxLogLines = 1000;
    private const int StartupLogLines = 30;
    private const int EventLogLines = 970;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _logLock = new();
    private readonly object _settingsLock = new();
    private int _logLineCount;
    private IClientContext? _context;
    private INetChannel? _net;
    private IDisposable? _ackHandler;
    private Timer? _pollTimer;
    private int _polling;
    private DateTime _lastSettingsWriteUtc = DateTime.MinValue;
    private long _lastSettingsLength = -1;
    private ZenExileSettings _settings = new();
    private string _settingsSnapshot = string.Empty;
    private string? _lastSentSnapshot;
    private string? _lastSyncError;
    private string? _logPath;
    private bool _fileLoggingAvailable;
    private volatile bool _unloading;


    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _unloading = false;
        _fileLoggingAvailable = false;
        _logPath = Path.Combine(context.ModDataDirectory, LogFileName);
        try { Directory.CreateDirectory(context.ModDataDirectory); }
        catch (Exception ex) { context.Logger.Warn($"ZenExile could not create data directory '{context.ModDataDirectory}': {ex.Message}"); }

        try { ZenExileEmbeddedSettings.EnsureSchemaFile(context.ModDirectory); }
        catch (Exception ex) { context.Logger.Warn($"ZenExile could not write embedded settings.json to '{context.ModDirectory}': {ex.Message}"); }
        ZenExileEmbeddedSettings.TryReloadSchema(context);
        ResetLog("mod load");
        ReloadSettings("Load");

        _net = context.Net;
        try { _ackHandler = _net.OnGameThread<ZenExileSyncAck>(OnServerAck, AckMessageType); }
        catch (Exception ex) { Log(FormattableString.Invariant($"SERVER_SYNC error='ack handler {ex.GetType().Name}: {ex.Message}'")); }

        context.Settings.Changed += OnSettingsChanged;
        context.Game.Lifecycle.AreaEntered += OnAreaEntered;
        _pollTimer = new Timer(_ => PollSettingsSnapshot(), null, 2500, 2500);

        var ver = context.Manifest?.Version ?? "1.2.1";
        Log(FormattableString.Invariant($"MOD_LOAD ZenExile {ver} client initialized: {Describe(_settings)}"));
        context.Logger.Info($"ZenExile {ver} loaded: live NMOD settings sync active (native SDK typed settings schema + Changed watch + 1s snapshot poll).");
        SendSettingsToServer("Load");
    }

    public void Unload()
    {
        if (_unloading) return;
        _unloading = true;
        Timer? timer = Interlocked.Exchange(ref _pollTimer, null);
        timer?.Dispose();
        if (_context is { } ctx)
        {
            ctx.Settings.Changed -= OnSettingsChanged;
            ctx.Game.Lifecycle.AreaEntered -= OnAreaEntered;
        }
        _ackHandler?.Dispose();
        _ackHandler = null;
        _net = null;
        _context = null;
    }

    public void Dispose()
    {
        _unloading = true;
        Timer? timer = Interlocked.Exchange(ref _pollTimer, null);
        timer?.Dispose();
        _ackHandler?.Dispose();
        _ackHandler = null;
        _net = null;
        GC.SuppressFinalize(this);
    }

    private void OnSettingsChanged()
    {
        if (_unloading) return;
        if (ReloadSettings("Settings.Changed (Esc -> MODS)")) SendSettingsToServer("Settings.Changed");
    }

    private void PollSettingsSnapshot()
    {
        if (_unloading || _context is null) return;
        if (Interlocked.Exchange(ref _polling, 1) != 0) return;
        try
        {
            if (_unloading || _context is not { } ctx) return;
            string settingsPath = Path.Combine(ctx.ModDataDirectory, "user-settings.json");
            DateTime writeUtc = DateTime.MinValue;
            long length = -1;
            if (File.Exists(settingsPath))
            {
                writeUtc = File.GetLastWriteTimeUtc(settingsPath);
                length = new FileInfo(settingsPath).Length;
            }
            if (writeUtc == _lastSettingsWriteUtc && length == _lastSettingsLength) return;
            _lastSettingsWriteUtc = writeUtc;
            _lastSettingsLength = length;
            SendSettingsToServer("Poll");
        }
        finally { Interlocked.Exchange(ref _polling, 0); }
    }

    private bool ReloadSettings(string reason)
    {
        if (_context is not { } ctx) return false;
        ZenExileSettings loaded = CreateDefaultSettings();
        try
        {
            string userSettingsPath = Path.Combine(ctx.ModDataDirectory, "user-settings.json");
            if (File.Exists(userSettingsPath))
            {
                using JsonDocument document = JsonDocument.Parse(
                    File.ReadAllText(userSettingsPath),
                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                ApplySettingsElement(document.RootElement, loaded);
            }
            loaded.AutoOpen.AutoOpenRadius = Math.Clamp(loaded.AutoOpen.AutoOpenRadius, 5, 200);
            loaded.LootVacuum.CurrencyVacuumRadius = Math.Clamp(loaded.LootVacuum.CurrencyVacuumRadius, 5, 200);
            loaded.MapVacuumFilters.MapVacuumRadius = Math.Clamp(loaded.MapVacuumFilters.MapVacuumRadius, 5, 200);
            loaded.MapVacuumFilters.MapVacuumMinTier = Math.Clamp(loaded.MapVacuumFilters.MapVacuumMinTier, 1, 17);
        }
        catch (Exception ex)
        {
            Log(FormattableString.Invariant($"SETTINGS_CHANGED reason='{reason}' error='load failed: {ex}'"));
            return false;
        }
        string snapshot = JsonSerializer.Serialize(loaded);
        lock (_settingsLock)
        {
            if (string.Equals(_settingsSnapshot, snapshot, StringComparison.Ordinal)) return false;
            _settings = loaded;
            _settingsSnapshot = snapshot;
        }
        Log(FormattableString.Invariant($"SETTINGS_CHANGED reason='{reason}' {Describe(loaded)}"));
        return true;

        static ZenExileSettings CreateDefaultSettings()
        {
            ZenExileSettings s = new();
            s.AutoOpen.AutoOpenEnabled = true;
            s.AutoOpen.AutoOpenStrongboxes = true;
            s.AutoOpen.AutoOpenEssences = true;
            s.CharacterVisuals.FixedCharSize = true;
            s.LootVacuum.CurrencyVacuumEnabled = true;
            s.LootVacuum.ModdedCurrencyToExpandedStash = true;
            s.LootVacuum.EssenceVacuum = true;
            s.LootVacuum.FragmentVacuum = true;
            s.LootVacuum.DelveVacuum = true;
            s.LootVacuum.BlightVacuum = true;
            s.LootVacuum.DeliriumVacuum = true;
            s.LootVacuum.BreachVacuum = true;
            s.LootVacuum.UltimatumVacuum = true;
            s.LootVacuum.DivinationCardVacuum = true;
            s.MapVacuumFilters.MapVacuumEnabled = true;
            s.MapVacuumFilters.VacuumNormalMaps = true;
            s.MapVacuumFilters.VacuumCorruptedNormalMaps = true;
            s.MapVacuumFilters.VacuumMagicMaps = true;
            s.MapVacuumFilters.VacuumCorruptedMagicMaps = true;
            s.MapVacuumFilters.VacuumRareMaps = true;
            s.MapVacuumFilters.VacuumCorruptedRareMaps = true;
            s.MapVacuumFilters.VacuumUniqueMaps = true;
            s.MapVacuumFilters.VacuumCorruptedUniqueMaps = true;
            s.MapVacuumFilters.VacuumNightmareMaps = true;
            s.MapVacuumFilters.VacuumCorruptedNightmareMaps = true;
            s.MapVacuumFilters.VacuumGuardianMaps = true;
            s.MapVacuumFilters.VacuumCorruptedGuardianMaps = true;
            s.HeadhunterFilter.HhNoShroudWalker = true;
            s.HeadhunterFilter.HhNoIcePrison = true;
            s.HeadhunterFilter.HhNoTemporalBubble = true;
            s.HeadhunterFilter.HhNoEchoist = true;
            s.HeadhunterFilter.HhNoManaSiphoner = true;
            s.HeadhunterFilter.HhNoMagmaBarrier = true;
            s.HeadhunterFilter.HhNoTrickster = true;
            return s;
        }

        static void ApplySettingsElement(JsonElement element, ZenExileSettings s)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    string key = property.Name;
                    int dot = key.LastIndexOf('.');
                    if (dot >= 0) key = key[(dot + 1)..];
                    if (property.Value.ValueKind == JsonValueKind.Object)
                    {
                        if (TryGetWrappedScalar(property.Value, out JsonElement wrapped))
                            ApplySettingValue(key, wrapped, s);
                        ApplySettingsElement(property.Value, s);
                    }
                    else
                    {
                        ApplySettingValue(key, property.Value, s);
                    }
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in element.EnumerateArray())
                    ApplySettingsElement(item, s);
            }
        }

        static bool TryGetWrappedScalar(JsonElement element, out JsonElement scalar)
        {
            foreach (string name in new[] { "value", "current", "committed", "default" })
            {
                if (element.TryGetProperty(name, out scalar)
                    && scalar.ValueKind != JsonValueKind.Object
                    && scalar.ValueKind != JsonValueKind.Array)
                {
                    return true;
                }
            }
            scalar = default;
            return false;
        }

        static bool ReadBool(JsonElement value, bool fallback)
        {
            if (value.ValueKind == JsonValueKind.True) return true;
            if (value.ValueKind == JsonValueKind.False) return false;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number))
                return Math.Abs(number) > double.Epsilon;
            if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString()?.Trim(), out bool parsed))
                return parsed;
            return fallback;
        }

        static int ReadInt(JsonElement value, int fallback)
        {
            if (value.ValueKind == JsonValueKind.Number)
            {
                if (value.TryGetInt32(out int integer)) return integer;
                if (value.TryGetDouble(out double number)) return (int)Math.Round(number);
            }
            if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out int parsed))
                return parsed;
            return fallback;
        }

        static void ApplySettingValue(string key, JsonElement value, ZenExileSettings s)
        {
            int dot = key.LastIndexOf('.');
            if (dot >= 0 && dot + 1 < key.Length) key = key.Substring(dot + 1);
            switch (key)
            {
                case "AutoOpenEnabled": s.AutoOpen.AutoOpenEnabled = ReadBool(value, s.AutoOpen.AutoOpenEnabled); break;
                case "AutoOpenRadius": s.AutoOpen.AutoOpenRadius = ReadInt(value, s.AutoOpen.AutoOpenRadius); break;
                case "AutoOpenStrongboxes": s.AutoOpen.AutoOpenStrongboxes = ReadBool(value, s.AutoOpen.AutoOpenStrongboxes); break;
                case "AutoOpenEssences": s.AutoOpen.AutoOpenEssences = ReadBool(value, s.AutoOpen.AutoOpenEssences); break;
                case "FixedCharSize": s.CharacterVisuals.FixedCharSize = ReadBool(value, s.CharacterVisuals.FixedCharSize); break;
                case "CurrencyVacuumEnabled": s.LootVacuum.CurrencyVacuumEnabled = ReadBool(value, s.LootVacuum.CurrencyVacuumEnabled); break;
                case "ModdedCurrencyToExpandedStash": s.LootVacuum.ModdedCurrencyToExpandedStash = ReadBool(value, s.LootVacuum.ModdedCurrencyToExpandedStash); break;
                case "CurrencyVacuumRadius": s.LootVacuum.CurrencyVacuumRadius = ReadInt(value, s.LootVacuum.CurrencyVacuumRadius); break;
                case "EssenceVacuum": s.LootVacuum.EssenceVacuum = ReadBool(value, s.LootVacuum.EssenceVacuum); break;
                case "FragmentVacuum": s.LootVacuum.FragmentVacuum = ReadBool(value, s.LootVacuum.FragmentVacuum); break;
                case "DelveVacuum": s.LootVacuum.DelveVacuum = ReadBool(value, s.LootVacuum.DelveVacuum); break;
                case "BlightVacuum": s.LootVacuum.BlightVacuum = ReadBool(value, s.LootVacuum.BlightVacuum); break;
                case "DeliriumVacuum": s.LootVacuum.DeliriumVacuum = ReadBool(value, s.LootVacuum.DeliriumVacuum); break;
                case "BreachVacuum": s.LootVacuum.BreachVacuum = ReadBool(value, s.LootVacuum.BreachVacuum); break;
                case "UltimatumVacuum": s.LootVacuum.UltimatumVacuum = ReadBool(value, s.LootVacuum.UltimatumVacuum); break;
                case "DivinationCardVacuum": s.LootVacuum.DivinationCardVacuum = ReadBool(value, s.LootVacuum.DivinationCardVacuum); break;
                case "MapVacuumEnabled": s.MapVacuumFilters.MapVacuumEnabled = ReadBool(value, s.MapVacuumFilters.MapVacuumEnabled); break;
                case "MapVacuumRadius": s.MapVacuumFilters.MapVacuumRadius = ReadInt(value, s.MapVacuumFilters.MapVacuumRadius); break;
                case "MapVacuumMinTier": s.MapVacuumFilters.MapVacuumMinTier = ReadInt(value, s.MapVacuumFilters.MapVacuumMinTier); break;
                case "VacuumNormalMaps": s.MapVacuumFilters.VacuumNormalMaps = ReadBool(value, s.MapVacuumFilters.VacuumNormalMaps); break;
                case "VacuumCorruptedNormalMaps": s.MapVacuumFilters.VacuumCorruptedNormalMaps = ReadBool(value, s.MapVacuumFilters.VacuumCorruptedNormalMaps); break;
                case "VacuumMagicMaps": s.MapVacuumFilters.VacuumMagicMaps = ReadBool(value, s.MapVacuumFilters.VacuumMagicMaps); break;
                case "VacuumCorruptedMagicMaps": s.MapVacuumFilters.VacuumCorruptedMagicMaps = ReadBool(value, s.MapVacuumFilters.VacuumCorruptedMagicMaps); break;
                case "VacuumRareMaps": s.MapVacuumFilters.VacuumRareMaps = ReadBool(value, s.MapVacuumFilters.VacuumRareMaps); break;
                case "VacuumCorruptedRareMaps": s.MapVacuumFilters.VacuumCorruptedRareMaps = ReadBool(value, s.MapVacuumFilters.VacuumCorruptedRareMaps); break;
                case "VacuumUniqueMaps": s.MapVacuumFilters.VacuumUniqueMaps = ReadBool(value, s.MapVacuumFilters.VacuumUniqueMaps); break;
                case "VacuumCorruptedUniqueMaps": s.MapVacuumFilters.VacuumCorruptedUniqueMaps = ReadBool(value, s.MapVacuumFilters.VacuumCorruptedUniqueMaps); break;
                case "VacuumNightmareMaps": s.MapVacuumFilters.VacuumNightmareMaps = ReadBool(value, s.MapVacuumFilters.VacuumNightmareMaps); break;
                case "VacuumCorruptedNightmareMaps": s.MapVacuumFilters.VacuumCorruptedNightmareMaps = ReadBool(value, s.MapVacuumFilters.VacuumCorruptedNightmareMaps); break;
                case "VacuumGuardianMaps": s.MapVacuumFilters.VacuumGuardianMaps = ReadBool(value, s.MapVacuumFilters.VacuumGuardianMaps); break;
                case "VacuumCorruptedGuardianMaps": s.MapVacuumFilters.VacuumCorruptedGuardianMaps = ReadBool(value, s.MapVacuumFilters.VacuumCorruptedGuardianMaps); break;
                case "VacuumExpeditionLogbooks": s.MapVacuumFilters.VacuumExpeditionLogbooks = ReadBool(value, s.MapVacuumFilters.VacuumExpeditionLogbooks); break;
                case "VacuumHeistContracts": s.MapVacuumFilters.VacuumHeistContracts = ReadBool(value, s.MapVacuumFilters.VacuumHeistContracts); break;
                case "VacuumHeistBlueprints": s.MapVacuumFilters.VacuumHeistBlueprints = ReadBool(value, s.MapVacuumFilters.VacuumHeistBlueprints); break;
                case "VacuumDeepwaterCharts": s.MapVacuumFilters.VacuumDeepwaterCharts = ReadBool(value, s.MapVacuumFilters.VacuumDeepwaterCharts); break;
                case "HhNoShroudWalker": s.HeadhunterFilter.HhNoShroudWalker = ReadBool(value, s.HeadhunterFilter.HhNoShroudWalker); break;
                case "HhNoIcePrison": s.HeadhunterFilter.HhNoIcePrison = ReadBool(value, s.HeadhunterFilter.HhNoIcePrison); break;
                case "HhNoTemporalBubble": s.HeadhunterFilter.HhNoTemporalBubble = ReadBool(value, s.HeadhunterFilter.HhNoTemporalBubble); break;
                case "HhNoEchoist": s.HeadhunterFilter.HhNoEchoist = ReadBool(value, s.HeadhunterFilter.HhNoEchoist); break;
                case "HhNoManaSiphoner": s.HeadhunterFilter.HhNoManaSiphoner = ReadBool(value, s.HeadhunterFilter.HhNoManaSiphoner); break;
                case "HhNoMagmaBarrier": s.HeadhunterFilter.HhNoMagmaBarrier = ReadBool(value, s.HeadhunterFilter.HhNoMagmaBarrier); break;
                case "HhNoTrickster": s.HeadhunterFilter.HhNoTrickster = ReadBool(value, s.HeadhunterFilter.HhNoTrickster); break;
            }
        }
    }

    private void SendSettingsToServer(string reason)
    {
        if (_unloading) return;
        ReloadSettings(reason);
        if (_net is not { } net) return;
        try
        {
            ZenExileSettings current;
            string snapshot;
            lock (_settingsLock)
            {
                current = _settings;
                snapshot = JsonSerializer.Serialize(current);
                if (string.Equals(_lastSentSnapshot, snapshot, StringComparison.Ordinal)) return;
            }
            var sync = new ZenExileSettingsSync(
                current.AutoOpen,
                current.CharacterVisuals,
                current.LootVacuum,
                current.MapVacuumFilters,
                current.HeadhunterFilter);
            net.Send(sync, SyncMessageType);
            lock (_settingsLock)
            {
                _lastSentSnapshot = snapshot;
                _lastSyncError = null;
            }
            Log(FormattableString.Invariant($"SERVER_SYNC sent reason='{reason}' {Describe(current)}"));
        }
        catch (Exception ex)
        {
            string error = FormattableString.Invariant($"SERVER_SYNC error='send failed reason={reason} {ex.GetType().Name}: {ex.Message}'");
            lock (_settingsLock)
            {
                if (string.Equals(_lastSyncError, error, StringComparison.Ordinal)) return;
                _lastSyncError = error;
            }
            Log(error);
        }
    }

    private void OnServerAck(ZenExileSyncAck ack)
    {
        if (_unloading) return;
        Log(FormattableString.Invariant(
            $"SERVER_SYNC applied={ack.Applied} character='{ack.Character ?? "unknown"}' areaId='{ack.AreaId ?? "unknown"}'"));
    }

    private void OnAreaEntered(AreaEventArgs e)
    {
        if (_unloading || _context is not { } ctx) return;
        AreaInfo? info = e.Area ?? ctx.Game.Lifecycle.CurrentArea;
        string areaId = info?.AreaId ?? e.AreaId ?? ctx.Game.Lifecycle.CurrentAreaId ?? "unknown";
        ZenExileSettings current;
        lock (_settingsLock) current = _settings;
        Log(FormattableString.Invariant($"AREA_ENTERED areaId='{areaId}' {Describe(current)}"));
        SendSettingsToServer($"AreaEntered:{areaId}");
    }

    private static string Describe(ZenExileSettings s)
    {
        var a = s.AutoOpen;
        var v = s.CharacterVisuals;
        var l = s.LootVacuum;
        var m = s.MapVacuumFilters;
        var h = s.HeadhunterFilter;
        return FormattableString.Invariant(
            $"autoOpen={a.AutoOpenEnabled}/{a.AutoOpenRadius:0.##}/{a.AutoOpenStrongboxes}/{a.AutoOpenEssences} fixedSize={v.FixedCharSize} currency={l.CurrencyVacuumEnabled}/{l.CurrencyVacuumRadius:0.##} map={m.MapVacuumEnabled}/{m.MapVacuumRadius:0.##}/tier{m.MapVacuumMinTier}/maps=normal:{m.VacuumNormalMaps}/{m.VacuumCorruptedNormalMaps},magic:{m.VacuumMagicMaps}/{m.VacuumCorruptedMagicMaps},rare:{m.VacuumRareMaps}/{m.VacuumCorruptedRareMaps},unique:{m.VacuumUniqueMaps}/{m.VacuumCorruptedUniqueMaps},nightmare:{m.VacuumNightmareMaps}/{m.VacuumCorruptedNightmareMaps},guardian:{m.VacuumGuardianMaps}/{m.VacuumCorruptedGuardianMaps} extra={l.ModdedCurrencyToExpandedStash},{l.EssenceVacuum},{l.FragmentVacuum},{l.DelveVacuum},{l.BlightVacuum},{l.DeliriumVacuum},{l.BreachVacuum},{l.UltimatumVacuum},{l.DivinationCardVacuum} hh={h.HhNoShroudWalker},{h.HhNoIcePrison},{h.HhNoTemporalBubble},{h.HhNoEchoist},{h.HhNoManaSiphoner},{h.HhNoMagmaBarrier},{h.HhNoTrickster}");
    }

    private void ResetLog(string reason)
    {
        lock (_logLock)
        {
            if (_logPath is null) { _fileLoggingAvailable = false; return; }
            try
            {
                string? directory = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                var sb = new StringBuilder();
                sb.Append("=== ZenExile ").Append(_context?.Manifest?.Version ?? "1.2.1").AppendLine(" client log ===");
                sb.Append("resetReason: ").AppendLine(reason);
                sb.Append("resetUtc: ").AppendLine(DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                sb.AppendLine("Format: session log (max 1000 lines: first 30 startup + last 970 events), cleared only on mod load.");
                sb.AppendLine("---");
                File.WriteAllText(_logPath, sb.ToString(), Utf8NoBom);
                _fileLoggingAvailable = true;
                _logLineCount = 5;
            }
            catch (Exception ex)
            {
                _fileLoggingAvailable = false;
                _logLineCount = 0;
                _context?.Logger.Warn($"ZenExile could not reset log '{_logPath}': {ex.Message}");
            }
        }
    }

    private void Log(string message)
    {
        string line = FormattableString.Invariant($"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff}Z] {message}");
        lock (_logLock)
        {
            if (!_fileLoggingAvailable || _logPath is null) return;
            try { AppendLogLineLocked(line); }
            catch (Exception) { _fileLoggingAvailable = false; }
        }
    }

    private void AppendLogLineLocked(string line)
    {
        if (_logPath is null) return;
        var lines = new List<string>();
        if (File.Exists(_logPath)) lines.AddRange(File.ReadAllLines(_logPath, Encoding.UTF8));
        lines.Add(line);
        if (lines.Count > MaxLogLines)
        {
            int keepHead = Math.Min(StartupLogLines, lines.Count);
            var kept = new List<string>(MaxLogLines);
            kept.AddRange(lines.GetRange(0, keepHead));
            int tailTake = Math.Min(EventLogLines, lines.Count - keepHead);
            kept.AddRange(lines.GetRange(lines.Count - tailTake, tailTake));
            lines = kept;
        }
        File.WriteAllLines(_logPath, lines, Utf8NoBom);
        _logLineCount = lines.Count;
    }
}
