using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Wanwei;

// A token contains Wi-Fi credentials. It must never be serialized into reports,
// exception messages, diagnostic output, command lines, or clipboard history.
internal sealed class LocalWifiJoin
{
    internal required string SessionId { get; init; }
    internal required string Challenge { get; init; }
    internal required string ExpiresAtUtc { get; init; }
    internal required DateTimeOffset Deadline { get; init; }
    internal required string PhonePin { get; init; }
    internal required string Ssid { get; set; }
    internal required string Passphrase { get; set; }
    internal required int SecurityType { get; init; }
    internal void ClearCredentials() { Ssid = ""; Passphrase = ""; }
    public override string ToString() => "LocalWifiJoin [credentials omitted]";
}

internal static class PairingTokens
{
    internal const int MaxTokenCharacters = 4096;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    internal static LocalWifiJoin ParseJoin(string token, DateTimeOffset now)
    {
        using var doc = Decode(token, "WWJ1.");
        var fields = Fields(doc.RootElement, ["schema", "sessionId", "challenge", "expiresAtUtc", "ssid", "passphrase", "securityType", "phonePin"]);
        if (String(fields, "schema") != "wanwei.lohs.join/1") throw Invalid();
        string session = String(fields, "sessionId"), challenge = String(fields, "challenge"), expiry = String(fields, "expiresAtUtc"), pin = String(fields, "phonePin");
        if (!Guid.TryParseExact(session, "D", out var id) || id == Guid.Empty || id.ToString("D") != session || !Hex(challenge, 32) || !Hex(pin, 64)) throw Invalid();
        var deadline = Expiry(expiry);
        if (deadline <= now || deadline - now > TimeSpan.FromSeconds(330)) throw Invalid();
        if (fields["securityType"].ValueKind != JsonValueKind.Number || !fields["securityType"].TryGetInt32(out int security) || security is not (1 or 2)) throw Invalid();
        string ssid = String(fields, "ssid"), pass = String(fields, "passphrase");
        try { LocalWifiClientPolicy.ValidateRequest(ssid, pass, security); }
        catch { throw Invalid(); }
        return new() { SessionId = session, Challenge = challenge, ExpiresAtUtc = expiry, Deadline = deadline,
            PhonePin = pin, Ssid = ssid, Passphrase = pass, SecurityType = security };
    }

    internal static string Confirm(LocalWifiJoin join, string windowsPin, IPAddress local, IPAddress remote, int prefixLength)
    {
        if (!Hex(windowsPin, 64) || !Hex(join.PhonePin, 64) || !Hex(join.Challenge, 32) || prefixLength is < 1 or > 30) throw Invalid();
        // Reuse the transport's subnet rules, including network/broadcast and
        // multicast exclusions, rather than accepting a caller-provided label.
        _ = LocalWifiFixturePathPolicy.Select(Guid.NewGuid(), 1, [new(local, prefixLength)], [remote]);
        return Encode("WWC1.", new { schema = "wanwei.lohs.confirm/1", sessionId = join.SessionId,
            challenge = join.Challenge, phonePin = join.PhonePin, windowsPin,
            localAddress = local.ToString(), remoteAddress = remote.ToString(), prefixLength,
            expiresAtUtc = join.ExpiresAtUtc });
    }

    internal static void ValidateConfirmation(string token, LocalWifiJoin join, string expectedWindowsPin, IPAddress expectedLocal, IPAddress expectedRemote, int expectedPrefix)
    {
        using var doc = Decode(token, "WWC1.");
        var fields = Fields(doc.RootElement, ["schema", "sessionId", "challenge", "phonePin", "windowsPin", "localAddress", "remoteAddress", "prefixLength", "expiresAtUtc"]);
        if (String(fields, "schema") != "wanwei.lohs.confirm/1" || String(fields, "sessionId") != join.SessionId ||
            String(fields, "challenge") != join.Challenge || String(fields, "phonePin") != join.PhonePin ||
            String(fields, "windowsPin") != expectedWindowsPin || String(fields, "expiresAtUtc") != join.ExpiresAtUtc ||
            String(fields, "localAddress") != expectedLocal.ToString() || String(fields, "remoteAddress") != expectedRemote.ToString() ||
            fields["prefixLength"].ValueKind != JsonValueKind.Number || !fields["prefixLength"].TryGetInt32(out int prefix) || prefix != expectedPrefix) throw Invalid();
        _ = Confirm(join, expectedWindowsPin, expectedLocal, expectedRemote, expectedPrefix);
    }

    internal static string Encode(string prefix, object value)
    {
        string token = prefix + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        if (token.Length > MaxTokenCharacters) throw Invalid();
        return token;
    }

    private static JsonDocument Decode(string token, string prefix)
    {
        if (token.Length > MaxTokenCharacters || !token.StartsWith(prefix, StringComparison.Ordinal)) throw Invalid();
        string encoded = token[prefix.Length..];
        if (encoded.Length == 0 || encoded.Length % 4 == 1 || encoded.Any(c => !(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_'))) throw Invalid();
        byte[] bytes;
        try { bytes = Convert.FromBase64String(encoded.Replace('-', '+').Replace('_', '/') + new string('=', (4 - encoded.Length % 4) % 4)); }
        catch { throw Invalid(); }
        try
        {
            if (Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_') != encoded) throw Invalid();
            return JsonDocument.Parse(Utf8.GetString(bytes), new JsonDocumentOptions { MaxDepth = 3 });
        }
        catch { throw Invalid(); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static Dictionary<string, JsonElement> Fields(JsonElement value, string[] names)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid();
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
            if (!names.Contains(property.Name, StringComparer.Ordinal) || !result.TryAdd(property.Name, property.Value)) throw Invalid();
        if (result.Count != names.Length) throw Invalid();
        return result;
    }
    private static string String(Dictionary<string, JsonElement> fields, string name)
    {
        try { return fields[name].ValueKind == JsonValueKind.String ? fields[name].GetString()! : throw Invalid(); }
        catch { throw Invalid(); }
    }
    private static bool Hex(string text, int length) => text.Length == length && text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static DateTimeOffset Expiry(string value)
    {
        string[] formats = ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"];
        if (value.Length is < 20 or > 28 || value[^1] != 'Z' || value.Length != 20 &&
            (value[19] != '.' || value[20..^1].Length == 0 || value[20..^1].Any(c => c is < '0' or > '9')) ||
            !DateTimeOffset.TryParseExact(value, formats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var expiry)) throw Invalid();
        return expiry;
    }
    private static P0Exception Invalid() => new("LOCAL_WIFI_PAIRING_CODE_INVALID");
}
