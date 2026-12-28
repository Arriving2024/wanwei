using System.Net;
using System.Text;
using System.Text.Json;

namespace Wanwei;

internal static class PairingTokenSelfTests
{
    internal static void Run(Action<string, bool> check)
    {
        var now = new DateTimeOffset(2026, 10, 20, 0, 0, 0, TimeSpan.Zero);
        string session = "b31cde41-cc59-486f-8c1d-dcf1f356af41", challenge = new('a', 32), pin = new('b', 64), windowsPin = new('c', 64);
        Dictionary<string, object> Values() => new() { ["schema"] = "wanwei.lohs.join/1", ["sessionId"] = session,
            ["challenge"] = challenge, ["expiresAtUtc"] = "2026-10-20T00:05:00Z", ["ssid"] = "Wanwei-Test",
            ["passphrase"] = "fixture-passphrase", ["securityType"] = 1, ["phonePin"] = pin };
        string Join(Dictionary<string, object>? values = null) => PairingTokens.Encode("WWJ1.", values ?? Values());
        bool Reject(Action action) { try { action(); return false; } catch (P0Exception error) { return error.Code == "LOCAL_WIFI_PAIRING_CODE_INVALID"; } catch { return false; } }
        bool Changed(string field, object value) { var values = Values(); values[field] = value; return Reject(() => PairingTokens.ParseJoin(Join(values), now)); }
        string Raw(string json) => "WWJ1." + Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var join = PairingTokens.ParseJoin(Join(), now);
        check("Visible LOHS join roundtrip exact session", join.SessionId == session && join.Challenge == challenge && join.PhonePin == pin && join.Deadline == now.AddMinutes(5));
        check("Visible LOHS token ToString omits secrets", !join.ToString().Contains(join.Ssid) && !join.ToString().Contains(join.Passphrase));
        check("Visible LOHS rejects schema mismatch", Changed("schema", "wanwei.lohs.join/2"));
        check("Visible LOHS rejects absent field", Reject(() => { var value = Values(); value.Remove("phonePin"); PairingTokens.ParseJoin(Join(value), now); }));
        check("Visible LOHS rejects unknown field", Changed("unknown", true));
        string json = JsonSerializer.Serialize(Values());
        check("Visible LOHS rejects duplicate field", Reject(() => PairingTokens.ParseJoin(Raw(json[..^1] + ",\"phonePin\":\"" + pin + "\"}"), now)));
        check("Visible LOHS rejects whitespace token", Reject(() => PairingTokens.ParseJoin(" " + Join(), now)));
        check("Visible LOHS rejects padded token", Reject(() => PairingTokens.ParseJoin(Join() + "=", now)));
        check("Visible LOHS rejects wrong prefix", Reject(() => PairingTokens.ParseJoin(Join().Replace("WWJ1.", "WWC1."), now)));
        check("Visible LOHS rejects oversized token", Reject(() => PairingTokens.ParseJoin("WWJ1." + new string('A', 4092), now)));
        check("Visible LOHS rejects invalid UTF8", Reject(() => PairingTokens.ParseJoin("WWJ1." + Convert.ToBase64String(new byte[] { 0xff, 0xfe }).TrimEnd('=').Replace('+', '-').Replace('/', '_'), now)));
        check("Visible LOHS rejects array JSON", Reject(() => PairingTokens.ParseJoin(Raw("[]"), now)));
        check("Visible LOHS rejects empty UUID", Changed("sessionId", Guid.Empty.ToString()));
        check("Visible LOHS rejects non-UUID", Changed("sessionId", "invalid"));
        check("Visible LOHS rejects uppercase UUID", Changed("sessionId", session.ToUpperInvariant()));
        check("Visible LOHS rejects uppercase challenge", Changed("challenge", new string('A', 32)));
        check("Visible LOHS rejects short challenge", Changed("challenge", new string('a', 31)));
        check("Visible LOHS rejects uppercase pin", Changed("phonePin", new string('B', 64)));
        check("Visible LOHS rejects short pin", Changed("phonePin", new string('b', 63)));
        check("Visible LOHS rejects expired code", Changed("expiresAtUtc", "2026-10-20T00:00:00Z"));
        check("Visible LOHS rejects expiry beyond skew limit", Changed("expiresAtUtc", "2026-10-20T00:05:31Z"));
        check("Visible LOHS rejects non-UTC expiry", Changed("expiresAtUtc", "2026-10-20T00:05:00+00:00"));
        check("Visible LOHS rejects date-only expiry", Changed("expiresAtUtc", "2026-10-20"));
        check("Visible LOHS rejects empty fractional expiry", Changed("expiresAtUtc", "2026-10-20T00:05:00.Z"));
        check("Visible LOHS rejects string security", Changed("securityType", "1"));
        check("Visible LOHS rejects open security", Changed("securityType", 0));
        check("Visible LOHS rejects pure SAE security", Changed("securityType", 3));
        var transition = Values(); transition["securityType"] = 2;
        check("Visible LOHS accepts SAE transition security", PairingTokens.ParseJoin(Join(transition), now).SecurityType == 2);
        check("Visible LOHS rejects blank SSID", Changed("ssid", ""));
        check("Visible LOHS rejects UTF8 SSID over 32 bytes", Changed("ssid", new string('网', 11)));
        check("Visible LOHS rejects short passphrase", Changed("passphrase", "short"));
        check("Visible LOHS rejects non-ASCII passphrase", Changed("passphrase", "不是有效密码字符"));
        check("Visible LOHS rejects non-string SSID", Changed("ssid", 42));
        var local = IPAddress.Parse("192.168.43.2"); var remote = IPAddress.Parse("192.168.43.1");
        string confirm = PairingTokens.Confirm(join, windowsPin, local, remote, 24);
        PairingTokens.ValidateConfirmation(confirm, join, windowsPin, local, remote, 24);
        check("Visible LOHS confirmation roundtrip", confirm.StartsWith("WWC1.", StringComparison.Ordinal));
        check("Visible LOHS confirmation binds Windows identity", Reject(() => PairingTokens.ValidateConfirmation(confirm, join, new string('d', 64), local, remote, 24)));
        check("Visible LOHS confirmation binds local endpoint", Reject(() => PairingTokens.ValidateConfirmation(confirm, join, windowsPin, remote, remote, 24)));
        check("Visible LOHS confirmation binds remote endpoint", Reject(() => PairingTokens.ValidateConfirmation(confirm, join, windowsPin, local, local, 24)));
        check("Visible LOHS confirmation binds prefix", Reject(() => PairingTokens.ValidateConfirmation(confirm, join, windowsPin, local, remote, 25)));
        var otherValues = Values(); otherValues["challenge"] = new string('d', 32);
        var other = PairingTokens.ParseJoin(Join(otherValues), now);
        check("Visible LOHS confirmation binds challenge", Reject(() => PairingTokens.ValidateConfirmation(confirm, other, windowsPin, local, remote, 24)));
        otherValues = Values(); otherValues["phonePin"] = new string('e', 64); other = PairingTokens.ParseJoin(Join(otherValues), now);
        check("Visible LOHS confirmation binds phone identity", Reject(() => PairingTokens.ValidateConfirmation(confirm, other, windowsPin, local, remote, 24)));
        otherValues = Values(); otherValues["sessionId"] = "3c09f6c0-5dde-4e4f-afcf-aa677743f354"; other = PairingTokens.ParseJoin(Join(otherValues), now);
        check("Visible LOHS confirmation binds session", Reject(() => PairingTokens.ValidateConfirmation(confirm, other, windowsPin, local, remote, 24)));
        otherValues = Values(); otherValues["expiresAtUtc"] = "2026-10-20T00:05:00.000Z"; other = PairingTokens.ParseJoin(Join(otherValues), now);
        check("Visible LOHS confirmation binds exact expiry string", Reject(() => PairingTokens.ValidateConfirmation(confirm, other, windowsPin, local, remote, 24)));
        check("Visible LOHS ordinary mode never fixture-preauthorizes", !LocalWifiUserPolicy.OperatorFixturePreauthorized);
        var cleanup = new P0TransferStatus { CleanupFinished = true, SocketClosed = true, TemporaryFileCleanupConfirmed = true };
        check("Visible LOHS confirmed cleanup permits another task", LocalWifiUserPolicy.CleanupConfirmed(cleanup));
        cleanup.SocketClosed = false;
        check("Visible LOHS finished phase cannot hide unclosed socket", !LocalWifiUserPolicy.CleanupConfirmed(cleanup));
        cleanup.SocketClosed = true; cleanup.TemporaryFileCleanupConfirmed = false;
        check("Visible LOHS finished phase cannot hide partial file cleanup failure", !LocalWifiUserPolicy.CleanupConfirmed(cleanup));
        cleanup.TemporaryFileCleanupConfirmed = true; cleanup.RendezvousControlClosed = false;
        check("Visible LOHS unconfirmed control cleanup blocks another task", !LocalWifiUserPolicy.CleanupConfirmed(cleanup));
        check("Visible LOHS port minimum", LocalWifiUserPolicy.ValidPort("1", out int low) && low == 1);
        check("Visible LOHS port maximum", LocalWifiUserPolicy.ValidPort("65535", out int high) && high == 65535);
        check("Visible LOHS rejects port zero", !LocalWifiUserPolicy.ValidPort("0", out _));
        check("Visible LOHS rejects port overflow", !LocalWifiUserPolicy.ValidPort("65536", out _));
        check("Visible LOHS rejects signed port", !LocalWifiUserPolicy.ValidPort("+1", out _));
        using (var cancellation = new CancellationTokenSource())
        using (var decision = new LocalWifiOfferDecision(cancellation.Token))
        {
            check("Visible LOHS OFFER starts undecided", !decision.Task.IsCompleted);
            cancellation.Cancel();
            check("Visible LOHS cancelled OFFER defaults reject", decision.Task.IsCompletedSuccessfully && !decision.Task.Result);
            check("Visible LOHS cancelled OFFER cannot later accept", !decision.TrySetResult(true));
        }
        using (var decision = new LocalWifiOfferDecision(CancellationToken.None))
        {
            check("Visible LOHS explicit OFFER rejection", decision.TrySetResult(false) && !decision.Task.Result);
            check("Visible LOHS rejected OFFER cannot later accept", !decision.TrySetResult(true));
        }
        using (var decision = new LocalWifiOfferDecision(CancellationToken.None))
            check("Visible LOHS explicit OFFER acceptance", decision.TrySetResult(true) && decision.Task.Result);
        var disposed = new LocalWifiOfferDecision(CancellationToken.None); disposed.Dispose();
        check("Visible LOHS disposed OFFER defaults reject", disposed.Task.IsCompletedSuccessfully && !disposed.Task.Result);
        join.ClearCredentials();
        check("Visible LOHS clears reusable credential references", join.Ssid == "" && join.Passphrase == "");
        check("Visible LOHS visible CLI accepts no credentials", Options.Parse(["--local-wifi-user"]).Mode == "local-wifi-user");
        bool badOptions; try { Options.Parse(["--local-wifi-user", "--seconds", "1"]); badOptions = false; } catch (ArgumentException) { badOptions = true; }
        check("Visible LOHS CLI cannot extend code deadline", badOptions);
    }
}
