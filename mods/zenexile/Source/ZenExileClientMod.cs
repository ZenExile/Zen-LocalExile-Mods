using System.Globalization;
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

// LECE stores user-settings.json as flat "Group.Option" keys. Keep this DTO 1:1 with settings.json.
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
            AutoOpenRadius = AutoOpenRadius,
            AutoOpenStrongboxes = AutoOpenStrongboxes,
            AutoOpenEssences = AutoOpenEssences,
        },
        CharacterVisuals = new ZenExileCharacterVisualsGroup { FixedCharSize = FixedCharSize },
        LootVacuum = new ZenExileLootVacuumGroup
        {
            CurrencyVacuumEnabled = CurrencyVacuumEnabled,
            ModdedCurrencyToExpandedStash = ModdedCurrencyToExpandedStash,
            CurrencyVacuumRadius = CurrencyVacuumRadius,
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
            MapVacuumRadius = MapVacuumRadius,
            MapVacuumMinTier = MapVacuumMinTier,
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
    private ZenExileSettings _settings = new();
    private string _settingsSnapshot = string.Empty;
    private string? _lastSentSnapshot;
    private string? _lastSyncError;
    private string? _settingsFilePath;
    private DateTime _settingsFileStampUtc;
    private long _settingsFileLength = -1;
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
        _settingsFilePath = Path.Combine(context.ModDataDirectory, "user-settings.json");
        try { Directory.CreateDirectory(context.ModDataDirectory); }
        catch (Exception ex) { context.Logger.Warn($"ZenExile could not create data directory '{context.ModDataDirectory}': {ex.Message}"); }

        ResetLog("mod load");
        ReloadSettings("Load");

        _net = context.Net;
        try { _ackHandler = _net.OnGameThread<ZenExileSyncAck>(OnServerAck, AckMessageType); }
        catch (Exception ex) { Log(FormattableString.Invariant($"SERVER_SYNC error='ack handler {ex.GetType().Name}: {ex.Message}'")); }

        context.Settings.Changed += OnSettingsChanged;
        context.Game.Lifecycle.AreaEntered += OnAreaEntered;
        _pollTimer = new Timer(_ => PollSettingsSnapshot(), null, 1000, 1000);

        Log(FormattableString.Invariant($"MOD_LOAD ZenExile 1.1.0 client initialized: {Describe(_settings)}"));
        context.Logger.Info("ZenExile 1.1.0 loaded: live NMOD settings sync active (direct LECE user-settings.json watch + 1s snapshot poll).");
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
            if (_unloading) return;
            SendSettingsToServer("Poll");
        }
        finally { Interlocked.Exchange(ref _polling, 0); }
    }

    private bool ReloadSettings(string reason)
    {
        if (_context is not { } ctx) return false;
        ZenExileSettings loaded;
        if (TryReadSettingsFile(out ZenExileLceSettings? fileSettings))
        {
            if (fileSettings is null) return false;
            loaded = fileSettings.ToSettings();
        }
        else
        {
            try
            {
                ZenExileLceSettings lce = ctx.Settings.Load<ZenExileLceSettings>() ?? new ZenExileLceSettings();
                loaded = lce.ToSettings();
            }
            catch (Exception ex)
            {
                Log(FormattableString.Invariant($"SETTINGS_CHANGED reason='{reason}' error='load failed: {ex}'"));
                return false;
            }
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
    }

    // LECE's Context.Settings.Load<T>() can return cached values after Esc -> MODS. The flat
    // user-settings.json in ModDataDirectory is authoritative, so poll its stamp/content directly.
    private bool TryReadSettingsFile(out ZenExileLceSettings? settings)
    {
        settings = null;
        string? path = _settingsFilePath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
        try
        {
            var info = new FileInfo(path);
            DateTime stamp = info.LastWriteTimeUtc;
            long length = info.Length;
            if (stamp == _settingsFileStampUtc && length == _settingsFileLength) return true;
            string json = File.ReadAllText(path, Encoding.UTF8);
            ZenExileLceSettings? parsed = JsonSerializer.Deserialize<ZenExileLceSettings>(json);
            if (parsed is null) return true;
            _settingsFileStampUtc = stamp;
            _settingsFileLength = length;
            settings = parsed;
            return true;
        }
        catch (Exception ex)
        {
            Log(FormattableString.Invariant($"SETTINGS_FILE error='read failed: {ex.GetType().Name}: {ex.Message}'"));
            return true;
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
                sb.AppendLine("=== ZenExile 1.1.0 client log ===");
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
