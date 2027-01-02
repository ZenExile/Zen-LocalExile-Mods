using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace ZenMap.Server;

/// <summary>
/// ZenMap 1.0.1 server half: native map reveal through <c>Stat.MapMinimapRevealed</c> (1328) in
/// the area stats sent when a new non-town/non-hideout instance is created (the Heist/Mirage path).
/// Per-character settings arrive from the LECE client over the <c>NMOD</c> bridge and apply to the
/// next opened area; no live area-stat updates are sent to an already loaded map.
/// </summary>
public sealed class ZenMapServerMod : IMod, IDisposable
{
    private const string SyncMessageType = "ZenMapSettingsSync";
    private const string AckMessageType = "ZenMapSyncAck";

    private readonly List<IDisposable> _hooks = [];
    private readonly ConcurrentDictionary<string, PlayerSettings> _settings = new(StringComparer.OrdinalIgnoreCase);
    private IModContext? _mod;
    private string _owner = "zenmap";

    public void Load(IModContext mod)
    {
        ArgumentNullException.ThrowIfNull(mod);
        _mod = mod;
        _owner = mod.Manifest.Id;

        _hooks.Add(Client.OnRuleset(_owner, Client.DefaultRulesetId, OnRuleset));
        _hooks.Add(InstanceEvents.AreaStats.Add(_owner, OnAreaStats));
        mod.Log("ZenMap 1.0.1 server initialized: MapMinimapRevealed (1328) instance-creation AreaStats hook + NMOD settings bridge ready.");
    }

    public void Dispose()
    {
        foreach (IDisposable hook in _hooks)
        {
            hook.Dispose();
        }

        _hooks.Clear();
    }

    private IReadOnlyDictionary<uint, int>? OnAreaStats(AreaStatsRequest request)
    {
        if (IsTownOrHideout(request.Area))
        {
            return null;
        }

        PlayerSettings settings = SettingsFor(request.Character);
        _mod?.Log(FormattableString.Invariant(
            $"AreaStats area=0x{request.Area:x4} character='{request.Character}' fullMapReveal={settings.FullMapReveal} -> MapMinimapRevealed={(settings.FullMapReveal ? 1 : 0)}"));
        return settings.FullMapReveal
            ? new Dictionary<uint, int> { [Stat.MapMinimapRevealed] = 1 }
            : null;
    }

    private async Task<bool> OnRuleset(IClientChannel channel, ReadOnlyMemory<byte> payload)
    {
        if (!Envelope.TryDecode(payload.Span, out string channelName, out string messageType, out string json)
            || !string.Equals(channelName, Envelope.Channel, StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.Equals(messageType, SyncMessageType, StringComparison.Ordinal))
        {
            return false;
        }

        Player player = channel.Player;
        string character = player.Character.Name ?? string.Empty;
        PlayerSettings current = SettingsFor(character);
        bool fullMapReveal = current.FullMapReveal;

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                fullMapReveal = ReadBool(document.RootElement, "FullMapReveal", fullMapReveal);
            }
        }
        catch (JsonException ex)
        {
            _mod?.Log(FormattableString.Invariant($"NMOD_SYNC rejected character='{character}': {ex.Message}"));
            return true;
        }

        var updated = new PlayerSettings(fullMapReveal);
        _settings[character] = updated;
        _mod?.Log(FormattableString.Invariant(
            $"NMOD_SYNC character='{character}' fullMapReveal={updated.FullMapReveal} (applies to next opened area)"));

        await SendAckAsync(channel, updated, player.Layout.Id).ConfigureAwait(false);
        return true;
    }

    private async Task SendAckAsync(IClientChannel channel, PlayerSettings settings, string areaId)
    {
        if (!channel.Connected)
        {
            return;
        }

        try
        {
            string json = JsonSerializer.Serialize(new
            {
                settings.FullMapReveal,
                AreaId = areaId,
            });
            await channel.SendRuleset(Client.DefaultRulesetId, Envelope.Encode(AckMessageType, json), log: null).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            _mod?.Log(FormattableString.Invariant($"ACK_ERROR area='{areaId}': {ex.GetType().Name}: {ex.Message}"));
        }
    }

    private PlayerSettings SettingsFor(string? character) =>
        !string.IsNullOrWhiteSpace(character) && _settings.TryGetValue(character, out PlayerSettings? settings)
            ? settings
            : PlayerSettings.Default;

    private static bool IsTownOrHideout(ushort areaHash) =>
        WaypointCatalog.Areas.IsTown(areaHash) || HideoutCatalog.ByArea(areaHash) is not null;

    private static bool ReadBool(JsonElement root, string name, bool fallback)
    {
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return property.Value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => fallback,
            };
        }

        return fallback;
    }

    private sealed record PlayerSettings(bool FullMapReveal)
    {
        public static readonly PlayerSettings Default = new(true);
    }
}

/// <summary>
/// LECE <c>NMOD</c> host-rule frame on the <c>zenmap</c> channel, matching the client channel codec:
/// <c>[u32 magic][u16 version][u16+channel][u16+type][u32+json][i64 sequence]</c>, big-endian.
/// </summary>
internal static class Envelope
{
    public const string Channel = "zenmap";
    private const uint Magic = 0x4E4D4F44u; // "NMOD"
    private const ushort Version = 1;
    private static long _sequence;

    public static byte[] Encode(string messageType, string payloadJson)
    {
        byte[] channelBytes = Encoding.UTF8.GetBytes(Channel);
        byte[] typeBytes = Encoding.UTF8.GetBytes(messageType);
        byte[] payloadBytes = Encoding.UTF8.GetBytes(payloadJson);

        int total = 4 + 2 + 2 + channelBytes.Length + 2 + typeBytes.Length + 4 + payloadBytes.Length + 8;
        byte[] buffer = new byte[total];
        Span<byte> span = buffer;
        int offset = 0;

        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(offset, 4), Magic);
        offset += 4;
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), Version);
        offset += 2;
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), checked((ushort)channelBytes.Length));
        offset += 2;
        channelBytes.CopyTo(span.Slice(offset, channelBytes.Length));
        offset += channelBytes.Length;
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), checked((ushort)typeBytes.Length));
        offset += 2;
        typeBytes.CopyTo(span.Slice(offset, typeBytes.Length));
        offset += typeBytes.Length;
        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(offset, 4), (uint)payloadBytes.Length);
        offset += 4;
        payloadBytes.CopyTo(span.Slice(offset, payloadBytes.Length));
        offset += payloadBytes.Length;
        BinaryPrimitives.WriteInt64BigEndian(span.Slice(offset, 8), Interlocked.Increment(ref _sequence));
        return buffer;
    }

    public static bool TryDecode(
        ReadOnlySpan<byte> frame,
        out string channel,
        out string messageType,
        out string payloadJson)
    {
        channel = string.Empty;
        messageType = string.Empty;
        payloadJson = string.Empty;
        if (frame.Length < 22)
        {
            return false;
        }

        int offset = 0;
        if (BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(offset, 4)) != Magic)
        {
            return false;
        }

        offset += 6; // magic + protocol version

        ushort channelLen = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(offset, 2));
        offset += 2;
        if (offset + channelLen + 2 > frame.Length)
        {
            return false;
        }

        channel = Encoding.UTF8.GetString(frame.Slice(offset, channelLen));
        offset += channelLen;

        ushort typeLen = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(offset, 2));
        offset += 2;
        if (offset + typeLen + 4 > frame.Length)
        {
            return false;
        }

        messageType = Encoding.UTF8.GetString(frame.Slice(offset, typeLen));
        offset += typeLen;

        uint payloadLen = BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(offset, 4));
        offset += 4;
        if (payloadLen > int.MaxValue || offset + (long)payloadLen + 8 > frame.Length)
        {
            return false;
        }

        payloadJson = Encoding.UTF8.GetString(frame.Slice(offset, (int)payloadLen));
        return true;
    }
}