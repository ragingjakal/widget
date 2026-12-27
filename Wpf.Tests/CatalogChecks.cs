using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static DesktopWidget.WidgetUpdate;
using static DesktopWidget.Checks;

namespace DesktopWidget;

internal static class CatalogChecks
{
    internal static void Run(string temp)
    {
        static void Reject(Action action, string reason)
        {
            try { action(); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or CryptographicException)
            {
                Assert(true, reason);
                return;
            }
            throw new Exception("Accepted invalid input: " + reason);
        }

        string[] ordered = ["1.2.0-e.1","1.2.0-e.2","1.2.0","2.0.0-beta.1","2.0.0-beta.2",
            "2.0.0-beta.10","2.0.0-e.1","2.0.0","2.0.1-beta.1","2.0.1"];
        Assert(ordered.Reverse().OrderBy(Parse).SequenceEqual(ordered), "SemVer numeric precedence");
        Assert(Display("1.2.0-e.2") == "1.2.e2" && Display(FirstBeta) == FirstBeta, "display labels");
        Assert(PackageName("wpf", BridgeVersion) == "DesktopWidget-1.2.e3-win-x64.zip", "legacy ZIP");
        Assert(PackageName("wpf", FirstBeta) == "DesktopWidget-1.5.0-beta.1-win-x64.zip", "modern ZIP");
        Assert(Upgrade(BridgeVersion, FirstBeta) && Upgrade(BridgeVersion, "1.5.1-beta.1") && !Upgrade(BridgeVersion,"1.4.4-beta.1") &&
            !Upgrade(FirstBeta, BridgeVersion) && !Upgrade("2.0.0", FirstBeta) &&
            Upgrade(FirstBeta, "2.0.0") && !Upgrade(FirstBeta, "1.2.0"), "bridge floor and stable crossing");
        foreach (var invalid in new[] {"2.0.0-beta.01","2.0.0-beta.0","2.0.0-e.0","01.1.1","1.2.e2",
            "2.0.0-beta.1+other"," 1.2.0","1.2.1-e.2","1.2.0\n","1.２.0"})
            Reject(() => Parse(invalid), invalid);

        try
        {
            FetchCatalog("wpf", "beta", new CancellationToken(true)).GetAwaiter().GetResult();
            throw new Exception("Cancellation ignored");
        }
        catch (OperationCanceledException) { Assert(true, "cancel before HTTP"); }

        // Only in-memory test credentials. Production verification always loads publisher.pem.
        using var key = RSA.Create(2048);
        using var other = RSA.Create(2048);
        const long now = 1800000000;
        var item = new Entry(FirstBeta, FirstBeta, "2027-01-15", "modern", new string('A',64),
            Releases + "widget-beta/DesktopWidget-1.5.0-beta.1-win-x64.zip");
        var old = new Entry("1.2.0-e.2", "1.2.e2", "2026-01-01", "history", "", "");
        var c = new Catalog(1, "DesktopWidget", "wpf", "beta", "win-x64", 12, now, now + 86400, [old,item]);
        byte[] EnvelopeOf(byte[] payload, string domain = "DesktopWidget|catalog|1\n")
        {
            byte[] message = [.. Encoding.ASCII.GetBytes(domain), .. payload];
            byte[] signature = key.SignData(message, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            return JsonSerializer.SerializeToUtf8Bytes(new Envelope(Convert.ToBase64String(payload), Convert.ToBase64String(signature)));
        }
        byte[] Pack(Catalog catalog) => EnvelopeOf(JsonSerializer.SerializeToUtf8Bytes(catalog));
        Catalog Check(byte[] bytes) => Validate(bytes, "wpf", "beta", now, key);
        var bytes = Pack(c);
        var first = Check(bytes);
        Assert(first.Entries.SequenceEqual(c.Entries), "signed metadata");
        var verified = new Verified(first, bytes);
        Assert(verified.Latest(BridgeVersion)?.Item == item && verified.Latest(FirstBeta) == null &&
            verified.Latest("2.0.0") == null, "automatic selection only advances");
        Assert(verified.Choices.Single(x => x.Item == old).Historical, "history is informational");
        Reject(() => VerifyModern(bytes, "wpf", "beta"), "test key not trusted by production");
        Reject(() => Validate(bytes, "wpf", "beta", now, other), "different public key");
        Reject(() => Validate(bytes, "python", "stable", now, key), "wrong generation");
        Reject(() => Validate(bytes, "wpf", "stable", now, key), "wrong channel");
        Reject(() => Validate(bytes, "wpf", "beta", c.ExpiresAt, key), "cache expired");
        Reject(() => Check(new byte[CatalogLimit + 1]), "oversized envelope");
        var envelope = Read<Envelope>(bytes);
        Reject(() => Check(JsonSerializer.SerializeToUtf8Bytes(envelope with { Signature = "?" })), "base64");
        Reject(() => Check(JsonSerializer.SerializeToUtf8Bytes(envelope with {
            Payload = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(c with {Sequence = 99}))
        })), "tampered sequence");
        Reject(() => Check(EnvelopeOf(JsonSerializer.SerializeToUtf8Bytes(c), "DesktopWidget|launcher|1\n")), "domain");
        Reject(() => Check(EnvelopeOf([32, .. JsonSerializer.SerializeToUtf8Bytes(c)])), "noncanonical whitespace");
        Reject(() => Check(EnvelopeOf(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(c)
            .Replace("\"Schema\":1", "\"Schema\":1,\"Schema\":1")))), "duplicate property");
        foreach (var invalid in new[] { c with { Product = "Other" }, c with { Schema = 2 }, c with { Platform = "win-arm64" },
            c with { Generation = "python" }, c with { Channel = "stable" }, c with { Sequence = 0 },
            c with { IssuedAt = now + 301 }, c with { ExpiresAt = now + 32 * 86400 },
            c with { Entries = [] }, c with { Entries = [old,old] }, c with { Entries = [null!] } })
            Reject(() => Check(Pack(invalid)), "catalog constraints");
        foreach (var invalid in new[] { item with { Url = item.Url + "?test" }, item with { Sha256 = new string('a',64) },
            item with { Version = "2.0.0" }, item with { Label = "1.2.e2" }, item with { Kind = "history" },
            item with { Date = "2026-02-29" }, item with { Kind = "other" }, old with { Kind = "modern" },
            old with { Version = BridgeVersion, Label = "1.2.e3" } })
            Reject(() => Check(Pack(c with { Entries = [invalid] })), "entry constraints");

        var stable = c with { Channel = "stable", Sequence = 1, Entries = [
            new("2.0.0", "2.0.0", item.Date, "modern", item.Sha256,
                Releases + "widget-stable/DesktopWidget-2.0.0-win-x64.zip")] };
        var stableBytes = Pack(stable);
        var release = Validate(stableBytes, "wpf", "stable", now, key);
        Assert(new Verified(release, stableBytes).Latest(FirstBeta)?.Item.Version == "2.0.0",
            "stable update on same core");
        var python = c with { Generation = "python", Channel = "stable", Sequence = 1,
            Entries = [new("1.0.1","1.0.1","2027-01-15","modern",item.Sha256,
                Releases + "widget-python-stable/DesktopWidgetPython-1.0.1-win-x64.zip")] };
        var pythonBytes = Pack(python);
        var py = Validate(pythonBytes, "python", "stable", now, key);
        Assert(new Verified(py, pythonBytes).Choices.Single().SideBySide, "Python isolated launcher");
        var state = Path.Combine(temp, "watermarks");
        Accept(first, bytes, state);
        Accept(release, stableBytes, state);
        Accept(first, Pack(first), state); // same payload, fresh PSS signature
        Accept(py, pythonBytes, state);
        var next = c with { Sequence = 13, Entries = [old] };
        var nextBytes = Pack(next);
        Accept(Check(nextBytes), nextBytes, state);
        Reject(() => Accept(first, bytes, state), "genuine older catalog");
        var conflict = Pack(c with { Sequence = 13 });
        Reject(() => Accept(Check(conflict), conflict, state), "equivocation");
        string path = Path.Combine(state, "DesktopWidget-wpf-beta");
        Assert(File.ReadAllBytes(path + ".json").SequenceEqual(nextBytes), "replay retained last valid cache");
        using (File.Open(path + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Reject(() => Accept(next, nextBytes, state), "concurrent writer");
        var mark = File.ReadAllBytes(path);
        mark[^1] ^= 0x40;
        File.WriteAllBytes(path, mark);
        Reject(() => Accept(next, nextBytes, state), "corrupted protected state");
        File.Delete(path);
        Reject(() => Accept(first, bytes, state), "watermark lost");
        Accept(py, pythonBytes, state);
        Assert(File.Exists(Path.Combine(state, "DesktopWidget-python-stable")), "separate generation state");
    }
}
