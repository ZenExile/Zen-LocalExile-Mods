using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using LocalExile.Client.Sdk.Raw;

namespace ZenMap.Client;

/// <summary>
/// Settings model for the stock Esc -&gt; MODS (LECE MCM) menu.
/// LECE ModSettingsService infers the schema directly from this POCO (JsonPropertyName / camelCase keys), so no settings.json file on disk is required.
/// </summary>
public sealed class ZenMapSettings
{
    [JsonPropertyName("fullMapReveal")]
    public bool FullMapReveal { get; set; } = true;
}

/// <summary>Client-to-server NMOD payload on the <c>zenmap</c> channel.</summary>
public sealed record ZenMapSettingsSync(bool FullMapReveal);

/// <summary>Server-to-client NMOD acknowledgement with the stored value and the current area id.</summary>
public sealed record ZenMapSyncAck(bool FullMapReveal, string? AreaId);

/// <summary>
/// ZenMap 1.0.1 client mod. Sends the fullMapReveal setting to the server half over LECE's NMOD
/// bridge so the server can set the native <c>Stat.MapMinimapRevealed</c> area stat when the next
/// area instance is created. No code patches, no memory scans, no ImGui overlay.
/// </summary>
public sealed class ZenMapClientMod : IClientMod, IDisposable
{
    private const string LogFileName = "ZenMap_debug.log";
    private const string SyncMessageType = "ZenMapSettingsSync";
    private const string AckMessageType = "ZenMapSyncAck";

    private const int MaxLogLines = 30;
    private const int MaxLogFileBytes = 4096;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _logLock = new();
    private int _logLineCount;

    private IClientContext? _context;
    private INetChannel? _net;
    private IDisposable? _ackHandler;
    private ZenMapSettings _settings = new();
    private string? _logPath;
    private bool _fileLoggingAvailable;
    private bool _unloading;
    private string? _activeAreaId;


    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _unloading = false;
        _fileLoggingAvailable = false;
        _logPath = Path.Combine(context.ModDataDirectory, LogFileName);

        try
        {
            Directory.CreateDirectory(context.ModDataDirectory);
        }
        catch (Exception ex)
        {
            context.Logger.Warn($"ZenMap could not create data directory '{context.ModDataDirectory}': {ex.Message}");
        }

        ResetLog("mod load");
        ReloadSettings("Load");

        _net = context.Net;
        try
        {
            _ackHandler = _net.OnGameThread<ZenMapSyncAck>(OnServerAck, AckMessageType);
        }
        catch (Exception ex)
        {
            Log(FormattableString.Invariant($"SERVER_SYNC error='ack handler {ex.GetType().Name}: {ex.Message}'"));
        }

        context.Settings.Changed += OnSettingsChanged;
        context.Game.Lifecycle.AreaEntered += OnAreaEntered;
        context.Game.Lifecycle.AreaLeft += OnAreaLeft;

        Log(FormattableString.Invariant($"MOD_LOAD ZenMap 1.0.1 client initialized (fullMapReveal={_settings.FullMapReveal}; NMOD settings sync + native server MapMinimapRevealed 1328 at instance creation)."));
        context.Logger.Info("ZenMap 1.0.1 loaded: server MapMinimapRevealed instance-creation sync active.");

        SendSettingsToServer("Load");

        string? currentAreaId = context.Game.Lifecycle.CurrentAreaId;
        if (!string.IsNullOrWhiteSpace(currentAreaId))
        {
            BeginArea(currentAreaId, context.Game.Lifecycle.CurrentArea, "Load(existing area)");
        }
        else
        {
            Log(FormattableString.Invariant($"=== AREA_ENTERED areaId='none' isMap=False fullMapReveal={_settings.FullMapReveal} ==="));
        }
    }

    public void Unload()
    {
        if (_unloading)
        {
            return;
        }

        _unloading = true;

        if (_context is { } ctx)
        {
            ctx.Game.Lifecycle.AreaEntered -= OnAreaEntered;
            ctx.Game.Lifecycle.AreaLeft -= OnAreaLeft;
            ctx.Settings.Changed -= OnSettingsChanged;
        }

        _ackHandler?.Dispose();
        _ackHandler = null;
        _net = null;

        _context = null;
    }

    public void Dispose()
    {
        _ackHandler?.Dispose();
        _ackHandler = null;
        _net = null;
        GC.SuppressFinalize(this);
    }

    private void OnSettingsChanged()
    {
        if (_unloading)
        {
            return;
        }

        ReloadSettings("Settings.Changed (Esc -> MODS Apply/Save)");
        SendSettingsToServer("Settings.Changed");
    }

    private void ReloadSettings(string reason)
    {
        if (_context is not { } ctx)
        {
            return;
        }

        ZenMapSettings loaded;
        try
        {
            loaded = ctx.Settings.Load<ZenMapSettings>() ?? new ZenMapSettings();
        }
        catch (Exception ex)
        {
            loaded = new ZenMapSettings();
            Log(FormattableString.Invariant($"SETTINGS_CHANGED reason='{reason}' error='load failed: {ex}'"));
        }

        _settings = loaded;
        Log(FormattableString.Invariant(
            $"SETTINGS_CHANGED reason='{reason}' fullMapReveal={loaded.FullMapReveal}"));
    }

    private void SendSettingsToServer(string reason)
    {
        if (_unloading || _net is not { } net)
        {
            return;
        }

        try
        {
            var sync = new ZenMapSettingsSync(_settings.FullMapReveal);
            net.Send(sync, SyncMessageType);
        }
        catch (Exception ex)
        {
            Log(FormattableString.Invariant($"SERVER_SYNC error='send failed reason={reason} {ex.GetType().Name}: {ex.Message}'"));
        }
    }

    private void OnServerAck(ZenMapSyncAck ack)
    {
        if (_unloading)
        {
            return;
        }

        Log(FormattableString.Invariant(
            $"SERVER_SYNC fullMapReveal={ack.FullMapReveal} areaId='{ack.AreaId ?? "unknown"}' (fullMapReveal applies to next opened area)"));
    }

    private void OnAreaEntered(AreaEventArgs e)
    {
        if (_unloading || _context is not { } ctx)
        {
            return;
        }

        AreaInfo? info = e.Area ?? ctx.Game.Lifecycle.CurrentArea;
        string areaId = info?.AreaId ?? e.AreaId ?? ctx.Game.Lifecycle.CurrentAreaId ?? "unknown";
        BeginArea(areaId, info, "AreaEntered");
    }

    private void OnAreaLeft(string areaId)
    {
        if (_unloading)
        {
            return;
        }

        _activeAreaId = null;
    }

    private void BeginArea(string? areaId, AreaInfo? info, string source)
    {
        if (_unloading || _context is null)
        {
            return;
        }

        areaId = !string.IsNullOrWhiteSpace(areaId) ? areaId : info?.AreaId ?? "unknown";
        _activeAreaId = areaId;
        bool isMap = !IsTownOrHideout(areaId, info);

        ResetLog($"area enter: {areaId} ({source})");
        Log(FormattableString.Invariant(
            $"=== AREA_ENTERED areaId='{areaId}' isMap={isMap} fullMapReveal={_settings.FullMapReveal} ==="));

        SendSettingsToServer($"AreaEntered:{areaId}");
    }

    private static bool IsTownOrHideout(string areaId, AreaInfo? info)
    {
        if (info is not null)
        {
            return info.IsTown || info.IsHideout || info.IsGuildHideout;
        }

        return areaId.Contains("town", StringComparison.OrdinalIgnoreCase)
            || areaId.Contains("hideout", StringComparison.OrdinalIgnoreCase);
    }

    private void ResetLog(string reason)
    {
        lock (_logLock)
        {
            if (_logPath is null)
            {
                _fileLoggingAvailable = false;
                return;
            }

            try
            {
                string? directory = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var sb = new StringBuilder();
                sb.AppendLine("=== ZenMap 1.0.1 log ===");
                sb.Append("resetReason: ").AppendLine(reason);
                sb.Append("resetUtc: ").AppendLine(DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                sb.AppendLine("Format: compact log (max 30 lines / 4 KB), overwritten on mod load and area enter.");
                File.WriteAllText(_logPath, sb.ToString(), Utf8NoBom);
                _fileLoggingAvailable = true;
                _logLineCount = 4;
            }
            catch (Exception ex)
            {
                _fileLoggingAvailable = false;
                _logLineCount = 0;
                _context?.Logger.Warn($"ZenMap could not reset log '{_logPath}': {ex.Message}");
            }
        }
    }

    private void Log(string message)
    {
        string line = FormattableString.Invariant($"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff}Z] {message}");
        lock (_logLock)
        {
            if (!_fileLoggingAvailable || _logPath is null)
            {
                return;
            }

            try
            {
                long currentLength = File.Exists(_logPath) ? new FileInfo(_logPath).Length : 0;
                int lineBytes = Utf8NoBom.GetByteCount(line) + Utf8NoBom.GetByteCount(Environment.NewLine);
                if (_logLineCount >= MaxLogLines || currentLength + lineBytes > MaxLogFileBytes)
                {
                    return;
                }

                File.AppendAllText(_logPath, line + Environment.NewLine, Utf8NoBom);
                _logLineCount++;
            }
            catch (Exception)
            {
                _fileLoggingAvailable = false;
            }
        }
    }
}