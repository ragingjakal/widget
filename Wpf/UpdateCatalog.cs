using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DesktopWidget;

internal static partial class WidgetUpdate
{
    internal const string BridgeVersion = "1.2.0-e.3", FirstBeta = "1.5.0-beta.1";
    internal static readonly string VersionText = Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
    internal static bool Beta => Parse(VersionText).Channel == "beta";
    internal static string Label => Display(VersionText);
    internal static string Display(string version) => version.Replace(".0-e.", ".e");

    internal readonly record struct Number(int Major, int Minor, int Patch, int Rank, int N) : IComparable<Number>
    {
        public string Channel => Rank == 2 ? "stable" : "beta";
        public int CompareTo(Number other) => (Major, Minor, Patch, Rank, N)
            .CompareTo((other.Major, other.Minor, other.Patch, other.Rank, other.N));
    }
    internal static Number Parse(string version)
    {
        var match = Regex.Match(version ?? "",
            @"\A(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})(?:-(beta|e)\.([1-9][0-9]{0,8}))?\z");
        if (!match.Success || (match.Groups[4].Value == "e" && match.Groups[3].Value != "0"))
            throw new InvalidDataException("Invalid package version");
        int Part(int n) => int.Parse(match.Groups[n].Value, CultureInfo.InvariantCulture);
        return new(Part(1), Part(2), Part(3), match.Groups[4].Value switch { "beta" => 0, "e" => 1, _ => 2 },
            match.Groups[5].Success ? Part(5) : 0);
    }
    internal static bool Upgrade(string current, string target) =>
        Parse(target).Rank!=1 && Parse(target).CompareTo(Parse(FirstBeta))>=0 &&
        Parse(target).CompareTo(Parse(current))>0;

    internal sealed record Release(string Channel, string Version, string Sha256, string Signature)
    {
        public string FileName => PackageName("wpf", Version);
    }

    internal sealed record Entry(string Version, string Label, string Date, string Kind, string Sha256, string Url);
    internal sealed record Catalog(int Schema, string Product, string Generation, string Channel, string Platform,
        long Sequence, long IssuedAt, long ExpiresAt, Entry[] Entries);
    internal sealed record Envelope(string Payload, string Signature);
    internal sealed record Verified(Catalog Catalog, byte[] Bytes)
    {
        internal Choice[] Choices => Catalog.Entries.Select(e => new Choice(this, e)).ToArray();
        internal Choice? Latest(string current) => Choices
            .Where(x => x.Item.Kind == "modern" && x.Generation == "wpf" && Upgrade(current, x.Item.Version))
            .OrderByDescending(x => Parse(x.Item.Version)).FirstOrDefault();
    }
    internal sealed record Choice(Verified Source, Entry Item)
    {
        public string Generation => Source.Catalog.Generation;
        public string Channel => Source.Catalog.Channel;
        public bool Historical => Item.Kind == "history";
        public bool SideBySide => Generation == "python" || Item.Kind == "launcher";
    }

    internal static string Route(string generation, string channel)
    {
        if (generation == "python" && channel == "stable") return "widget-python-stable";
        if (generation == "wpf" && channel is "stable" or "beta") return "widget-" + channel;
        throw new InvalidDataException("Unknown release channel");
    }
    internal static string PackageName(string generation, string version) =>
        (generation == "python" ? "DesktopWidgetPython-" : "DesktopWidget-") + Display(version) + "-win-x64.zip";
    internal const string Releases = "https://github.com/ragingjakal/widget/releases/download/";
    internal const string Domain = "DesktopWidget|catalog|1\n";
    internal const int CatalogLimit = 256 * 1024;
    internal static readonly JsonSerializerOptions Strict = new()
    {
        AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true, MaxDepth = 8
    };
    internal static T Read<T>(byte[] bytes) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(bytes, Strict) ?? throw new InvalidDataException("Empty document"); }
        catch (JsonException ex) { throw new InvalidDataException("Invalid JSON", ex); }
    }

    static RSA Publisher()
    {
        using var key = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("publisher.pem")!);
        var rsa = RSA.Create();
        rsa.ImportFromPem(key.ReadToEnd());
        return rsa;
    }
    static byte[] Decode(string value)
    {
        try
        {
            var bytes = Convert.FromBase64String(value);
            if (Convert.ToBase64String(bytes) != value) throw new InvalidDataException("Non-canonical base64");
            return bytes;
        }
        catch (FormatException ex) { throw new InvalidDataException("Invalid base64", ex); }
    }
    static void CheckSignature(RSA rsa, byte[] message, string signature)
    {
        if (!rsa.VerifyData(message, Decode(signature), HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
            throw new InvalidDataException("Invalid publisher signature");
    }
    static bool IsHash(string hex) => Regex.IsMatch(hex, @"\A[A-F0-9]{64}\z");

    // Legacy e2 verifier is deliberately NOT a fallback for modern catalogs.
    internal static Release Verify(byte[] manifest, string channel)
    {
        if (manifest.Length > 8192) throw new InvalidDataException("Manifest too large");
        var r = Read<Release>(manifest);
        if (r.Channel != channel || Parse(r.Version).Channel != channel || r.Version.Contains("-beta.") || !IsHash(r.Sha256))
            throw new InvalidDataException("Invalid legacy package");
        using var rsa = Publisher();
        CheckSignature(rsa, Encoding.UTF8.GetBytes($"DesktopWidget|win-x64|{channel}|{r.Version}|{r.Sha256}"), r.Signature);
        return r;
    }

    internal static Catalog Validate(byte[] bytes, string generation, string channel, long now, RSA publisher)
    {
        if (bytes.Length > CatalogLimit) throw new InvalidDataException("Catalog too large");
        var envelope = Read<Envelope>(bytes);
        var payload = Decode(envelope.Payload);
        CheckSignature(publisher, [.. Encoding.ASCII.GetBytes(Domain), .. payload], envelope.Signature);
        var c = Read<Catalog>(payload);
        string prefix = Releases + Route(generation, channel) + "/";
        if (c.Schema != 1 || c.Product != "DesktopWidget" || c.Platform != "win-x64" ||
            c.Channel != channel || c.Generation != generation || c.Sequence <= 0 ||
            c.IssuedAt < 1 || c.IssuedAt > now + 300 || c.ExpiresAt <= now || c.ExpiresAt <= c.IssuedAt ||
            c.ExpiresAt - c.IssuedAt > 31L * 86400 || c.Entries.Length is < 1 or > 256 ||
            !payload.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(c)))
            throw new InvalidDataException("Invalid or expired catalog");
        var seen = new HashSet<string>();
        foreach (var e in c.Entries)
        {
            if (e == null || !seen.Add(e.Version) || e.Label != Display(e.Version) || e.Version == BridgeVersion ||
                Parse(e.Version).Channel != channel || !DateOnly.TryParseExact(e.Date, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
                e.Kind is not ("modern" or "history" or "launcher") ||
                (e.Kind == "modern" && generation == "wpf" && (Parse(e.Version).CompareTo(Parse(FirstBeta))<0 || Parse(e.Version).Rank == 1)) ||
                (e.Kind == "history" ? e.Sha256 != "" || e.Url != "" :
                    !IsHash(e.Sha256) || e.Url != prefix + PackageName(generation, e.Version)))
                throw new InvalidDataException("Invalid catalog entry");
        }
        return c;
    }

    internal static string StateDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopWidget.Updates");
    internal static byte[] Protect<T>(T item, string scope) => ProtectedData.Protect(
        JsonSerializer.SerializeToUtf8Bytes(item), Encoding.UTF8.GetBytes(scope), DataProtectionScope.CurrentUser);
    internal static T Unprotect<T>(byte[] bytes, string scope) where T : class =>
        Read<T>(ProtectedData.Unprotect(bytes, Encoding.UTF8.GetBytes(scope), DataProtectionScope.CurrentUser));

    internal static void AtomicWrite(string path, byte[] bytes)
    {
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(tmp, path, true);
        }
        finally { File.Delete(tmp); }
    }
    sealed record Watermark(long Sequence, string Digest);
    internal static void Accept(Catalog c, byte[] envelope, string directory)
    {
        Directory.CreateDirectory(directory);
        string scope = $"{c.Product}-{c.Generation}-{c.Channel}";
        string path = Path.Combine(directory, scope);
        using var gate = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        string digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(c)));
        // A missing watermark with a surviving cache is damage, not first use.
        if (File.Exists(path) || File.Exists(path + ".json"))
        {
            var mark = Unprotect<Watermark>(File.ReadAllBytes(path), scope);
            if (mark.Sequence > c.Sequence || (mark.Sequence == c.Sequence && mark.Digest != digest))
                throw new InvalidDataException("Stale or conflicting catalog");
        }
        AtomicWrite(path, Protect(new Watermark(c.Sequence, digest), scope));
        AtomicWrite(path + ".json", envelope);
    }
    internal static Verified VerifyModern(byte[] bytes, string generation, string channel)
    {
        using var publisher = Publisher();
        var c = Validate(bytes, generation, channel, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), publisher);
        Accept(c, bytes, StateDirectory);
        return new(c, bytes);
    }
}
