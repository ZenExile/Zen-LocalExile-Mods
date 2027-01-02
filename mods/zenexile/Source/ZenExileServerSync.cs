using System.Buffers.Binary;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace LocalExile.Mods.ZenExile;

internal static class ZenExileServerSync
{
    internal const string Channel = "zenexile";
    internal const string SyncMessageType = "ZenExileSettingsSync";
    internal const string AckMessageType = "ZenExileSyncAck";
    private const string LiveFileName = "zenexile_live_settings.json";
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions LiveJsonOptions = new() { WriteIndented = true };

    internal static string ResolveDataDirectory(IModContext mod)
    {
        try
        {
            PropertyInfo? prop = mod.GetType().GetProperty("ModDataDirectory", BindingFlags.Public | BindingFlags.Instance);
            if (prop?.GetValue(mod) is string dir && !string.IsNullOrWhiteSpace(dir)) return dir;
        }
        catch { }
        return Path.GetFullPath(Path.Combine(mod.Folder, "..", "..", "..", "data", "mods", mod.Manifest.Id));
    }

    internal static string LiveSettingsPath(IModContext mod) => Path.Combine(ResolveDataDirectory(mod), LiveFileName);

    internal static ZenExileMod.SettingsModel LoadOrSeedLiveSettings(IModContext mod, ZenExileMod.SettingsModel fallback)
    {
        string path = LiveSettingsPath(mod);
        try
        {
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                using JsonDocument doc = JsonDocument.Parse(json);
                if (TryApply(doc.RootElement, fallback, out ZenExileMod.SettingsModel loaded))
                {
                    mod.Log($"LIVE_SETTINGS loaded '{path}'");
                    return loaded;
                }
                mod.Log($"LIVE_SETTINGS ignored invalid structure '{path}'; seeding current defaults");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            mod.Log($"LIVE_SETTINGS load failed '{path}': {ex.GetType().Name}: {ex.Message}");
        }
        WriteLiveSettings(mod, fallback);
        return fallback;
    }

    internal static void WriteLiveSettings(IModContext mod, ZenExileMod.SettingsModel settings)
    {
        string path = LiveSettingsPath(mod);
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonSerializer.Serialize(settings, LiveJsonOptions) + Environment.NewLine, Utf8NoBom);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            mod.Log($"LIVE_SETTINGS save failed '{path}': {ex.GetType().Name}: {ex.Message}");
        }
    }

    internal static async Task<bool> HandleSyncAsync(
        IModContext mod,
        IClientChannel channel,
        ReadOnlyMemory<byte> payload,
        Func<ZenExileMod.SettingsModel> getCurrent,
        Func<ZenExileMod.SettingsModel, ZenExileMod.SettingsModel> apply)
    {
        if (!Envelope.TryDecode(payload.Span, out string channelName, out string messageType, out string json)
            || !string.Equals(channelName, Channel, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(messageType, SyncMessageType, StringComparison.Ordinal))
        {
            return false;
        }

        Player player = channel.Player;
        string character = player.Character.Name ?? string.Empty;
        ZenExileMod.SettingsModel updated;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (!TryApply(document.RootElement, getCurrent(), out updated))
            {
                mod.Log(FormattableString.Invariant($"NMOD_SYNC rejected character='{character}': root is not a settings object"));
                return true;
            }
        }
        catch (JsonException ex)
        {
            mod.Log(FormattableString.Invariant($"NMOD_SYNC rejected character='{character}': {ex.Message}"));
            return true;
        }

        updated = apply(updated);
        WriteLiveSettings(mod, updated);
        mod.Log(FormattableString.Invariant(
            $"NMOD_SYNC character='{character}' applied live: autoOpen={updated.AutoOpen.AutoOpenEnabled}/{updated.AutoOpen.AutoOpenRadius} fixedSize={updated.CharacterVisuals.FixedCharSize} currency={updated.LootVacuum.CurrencyVacuumEnabled}/{updated.LootVacuum.CurrencyVacuumRadius} map={updated.MapVacuumFilters.MapVacuumEnabled}/{updated.MapVacuumFilters.MapVacuumRadius}/tier{updated.MapVacuumFilters.MapVacuumMinTier} hh={updated.HeadhunterFilter.HhNoShroudWalker},{updated.HeadhunterFilter.HhNoIcePrison},{updated.HeadhunterFilter.HhNoTemporalBubble},{updated.HeadhunterFilter.HhNoEchoist},{updated.HeadhunterFilter.HhNoManaSiphoner},{updated.HeadhunterFilter.HhNoMagmaBarrier},{updated.HeadhunterFilter.HhNoTrickster}"));
        await SendAckAsync(mod, channel, character, player.Layout.Id).ConfigureAwait(false);
        return true;
    }

    private static async Task SendAckAsync(IModContext mod, IClientChannel channel, string character, string areaId)
    {
        if (!channel.Connected) return;
        try
        {
            string json = JsonSerializer.Serialize(new { Applied = true, Character = character, AreaId = areaId });
            await channel.SendRuleset(Client.DefaultRulesetId, Envelope.Encode(AckMessageType, json), log: null).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            mod.Log(FormattableString.Invariant($"ACK_ERROR area='{areaId}': {ex.GetType().Name}: {ex.Message}"));
        }
    }

    private static bool TryApply(JsonElement root, ZenExileMod.SettingsModel current, out ZenExileMod.SettingsModel updated)
    {
        updated = current;
        if (root.ValueKind != JsonValueKind.Object) return false;
        if (TryProp(root, "settings", out JsonElement wrapped) && wrapped.ValueKind == JsonValueKind.Object) root = wrapped;

        ZenExileMod.AutoOpenGroup ao = current.AutoOpen;
        if (TryProp(root, "AutoOpen", out JsonElement aoEl) && aoEl.ValueKind == JsonValueKind.Object)
        {
            ao = new ZenExileMod.AutoOpenGroup(
                ReadBool(aoEl, "AutoOpenEnabled", ao.AutoOpenEnabled),
                (int)Math.Clamp(ReadDouble(aoEl, "AutoOpenRadius", ao.AutoOpenRadius), 5, 200),
                ReadBool(aoEl, "AutoOpenStrongboxes", ao.AutoOpenStrongboxes),
                ReadBool(aoEl, "AutoOpenEssences", ao.AutoOpenEssences));
        }

        ZenExileMod.CharacterVisualsGroup cv = current.CharacterVisuals;
        if (TryProp(root, "CharacterVisuals", out JsonElement cvEl) && cvEl.ValueKind == JsonValueKind.Object)
        {
            cv = new ZenExileMod.CharacterVisualsGroup(ReadBool(cvEl, "FixedCharSize", cv.FixedCharSize));
        }

        ZenExileMod.LootVacuumGroup lv = current.LootVacuum;
        if (TryProp(root, "LootVacuum", out JsonElement lvEl) && lvEl.ValueKind == JsonValueKind.Object)
        {
            lv = new ZenExileMod.LootVacuumGroup(
                ReadBool(lvEl, "CurrencyVacuumEnabled", lv.CurrencyVacuumEnabled),
                ReadBool(lvEl, "ModdedCurrencyToExpandedStash", lv.ModdedCurrencyToExpandedStash),
                (int)Math.Clamp(ReadDouble(lvEl, "CurrencyVacuumRadius", lv.CurrencyVacuumRadius), 5, 200),
                ReadBool(lvEl, "EssenceVacuum", lv.EssenceVacuum),
                ReadBool(lvEl, "FragmentVacuum", lv.FragmentVacuum),
                ReadBool(lvEl, "DelveVacuum", lv.DelveVacuum),
                ReadBool(lvEl, "BlightVacuum", lv.BlightVacuum),
                ReadBool(lvEl, "DeliriumVacuum", lv.DeliriumVacuum),
                ReadBool(lvEl, "BreachVacuum", lv.BreachVacuum),
                ReadBool(lvEl, "UltimatumVacuum", lv.UltimatumVacuum),
                ReadBool(lvEl, "DivinationCardVacuum", lv.DivinationCardVacuum));
        }

        ZenExileMod.MapVacuumFiltersGroup mf = current.MapVacuumFilters;
        if (TryProp(root, "MapVacuumFilters", out JsonElement mfEl) && mfEl.ValueKind == JsonValueKind.Object)
        {
            mf = new ZenExileMod.MapVacuumFiltersGroup(
                ReadBool(mfEl, "MapVacuumEnabled", mf.MapVacuumEnabled),
                (int)Math.Clamp(ReadDouble(mfEl, "MapVacuumRadius", mf.MapVacuumRadius), 5, 200),
                (int)Math.Round(Math.Clamp(ReadDouble(mfEl, "MapVacuumMinTier", mf.MapVacuumMinTier), 1, 17)),
                ReadBool(mfEl, "VacuumNormalMaps", mf.VacuumNormalMaps),
                ReadBool(mfEl, "VacuumCorruptedNormalMaps", mf.VacuumCorruptedNormalMaps),
                ReadBool(mfEl, "VacuumMagicMaps", mf.VacuumMagicMaps),
                ReadBool(mfEl, "VacuumCorruptedMagicMaps", mf.VacuumCorruptedMagicMaps),
                ReadBool(mfEl, "VacuumRareMaps", mf.VacuumRareMaps),
                ReadBool(mfEl, "VacuumCorruptedRareMaps", mf.VacuumCorruptedRareMaps),
                ReadBool(mfEl, "VacuumUniqueMaps", mf.VacuumUniqueMaps),
                ReadBool(mfEl, "VacuumCorruptedUniqueMaps", mf.VacuumCorruptedUniqueMaps),
                ReadBool(mfEl, "VacuumNightmareMaps", mf.VacuumNightmareMaps),
                ReadBool(mfEl, "VacuumCorruptedNightmareMaps", mf.VacuumCorruptedNightmareMaps),
                ReadBool(mfEl, "VacuumGuardianMaps", mf.VacuumGuardianMaps),
                ReadBool(mfEl, "VacuumCorruptedGuardianMaps", mf.VacuumCorruptedGuardianMaps),
                ReadBool(mfEl, "VacuumExpeditionLogbooks", mf.VacuumExpeditionLogbooks),
                ReadBool(mfEl, "VacuumHeistContracts", mf.VacuumHeistContracts),
                ReadBool(mfEl, "VacuumHeistBlueprints", mf.VacuumHeistBlueprints),
                ReadBool(mfEl, "VacuumDeepwaterCharts", mf.VacuumDeepwaterCharts));
        }

        ZenExileMod.HeadhunterFilterGroup hh = current.HeadhunterFilter;
        if (TryProp(root, "HeadhunterFilter", out JsonElement hhEl) && hhEl.ValueKind == JsonValueKind.Object)
        {
            hh = new ZenExileMod.HeadhunterFilterGroup(
                ReadBool(hhEl, "HhNoShroudWalker", hh.HhNoShroudWalker),
                ReadBool(hhEl, "HhNoIcePrison", hh.HhNoIcePrison),
                ReadBool(hhEl, "HhNoTemporalBubble", hh.HhNoTemporalBubble),
                ReadBool(hhEl, "HhNoEchoist", hh.HhNoEchoist),
                ReadBool(hhEl, "HhNoManaSiphoner", hh.HhNoManaSiphoner),
                ReadBool(hhEl, "HhNoMagmaBarrier", hh.HhNoMagmaBarrier),
                ReadBool(hhEl, "HhNoTrickster", hh.HhNoTrickster));
        }

        updated = new ZenExileMod.SettingsModel(ao, cv, lv, mf, hh);
        return true;
    }

    private static bool TryProp(JsonElement obj, string name, out JsonElement value)
    {
        foreach (JsonProperty property in obj.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static bool ReadBool(JsonElement obj, string name, bool fallback)
    {
        if (!TryProp(obj, name, out JsonElement value)) return fallback;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => fallback,
        };
    }

    private static double ReadDouble(JsonElement obj, string name, double fallback)
    {
        if (!TryProp(obj, name, out JsonElement value)) return fallback;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) && double.IsFinite(number)) return number;
        if (value.ValueKind == JsonValueKind.String
            && double.TryParse(value.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number)
            && double.IsFinite(number)) return number;
        return fallback;
    }
}

internal static class Envelope
{
    private const uint Magic = 0x4E4D4F44u;
    private const ushort Version = 1;
    private static long _sequence;

    public static byte[] Encode(string messageType, string payloadJson)
    {
        byte[] channelBytes = Encoding.UTF8.GetBytes(ZenExileServerSync.Channel);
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

    public static bool TryDecode(ReadOnlySpan<byte> frame, out string channel, out string messageType, out string payloadJson)
    {
        channel = string.Empty;
        messageType = string.Empty;
        payloadJson = string.Empty;
        if (frame.Length < 22) return false;
        int offset = 0;
        if (BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(offset, 4)) != Magic) return false;
        offset += 6;
        ushort channelLen = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(offset, 2));
        offset += 2;
        if (offset + channelLen + 2 > frame.Length) return false;
        channel = Encoding.UTF8.GetString(frame.Slice(offset, channelLen));
        offset += channelLen;
        ushort typeLen = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(offset, 2));
        offset += 2;
        if (offset + typeLen + 4 > frame.Length) return false;
        messageType = Encoding.UTF8.GetString(frame.Slice(offset, typeLen));
        offset += typeLen;
        uint payloadLen = BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(offset, 4));
        offset += 4;
        if (payloadLen > int.MaxValue || offset + (long)payloadLen + 8 > frame.Length) return false;
        payloadJson = Encoding.UTF8.GetString(frame.Slice(offset, (int)payloadLen));
        return true;
    }
}