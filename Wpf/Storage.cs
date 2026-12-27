using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopWidget;

internal sealed record Todo(string Text, bool Done);
internal sealed record Quote(string Code, string Id, string Name, string En, int Nominal, double Value, double Diff);
internal sealed record Price(string Code, double Value, double Change);
internal sealed record Day(DateOnly Date, int Code, double High, double Low);
internal sealed record Weather(string City, int Code, double Temperature, double Feels,
    double Wind, double Humidity, double Pressure, Day[] Days);
internal sealed record Sample(DateOnly Date, double Value);
internal sealed record Rates(string Date, Quote[] Rows);
internal sealed record Snapshot<T>(DateTimeOffset Updated, T Data);

internal sealed class Cache
{
    public Snapshot<Rates>? Currency { get; set; }
    public Snapshot<Price[]>? Crypto { get; set; }
    public Snapshot<Weather>? Weather { get; set; }
    public Dictionary<string, Snapshot<Sample[]>> Charts { get; set; } = new();

    public Cache Validate()
    {
        if (Currency?.Data?.Rows is not { Length: > 0 } quotes ||
            quotes.Any(q => q is null || string.IsNullOrEmpty(q.Code) || string.IsNullOrEmpty(q.Id)
                || q.Name == null || q.Nominal < 1 || !double.IsFinite(q.Value) || !double.IsFinite(q.Diff)) ||
            quotes.Select(q => q.Code).Distinct().Count() != quotes.Length) Currency = null;
        if (Crypto?.Data is not { Length: > 0 } prices ||
            prices.Any(p => p == null || p.Code == null || !double.IsFinite(p.Value) || !double.IsFinite(p.Change))) Crypto = null;
        if (Weather?.Data?.Days is not { Length: 3 } days || days.Any(d => d == null)) Weather = null;
        Charts ??= new();
        foreach (var (key, saved) in Charts.ToArray())
            if (saved?.Data is not { Length: >= 2 } points || points.Any(p => p == null || !double.IsFinite(p.Value)))
                Charts.Remove(key);
        return this;
    }
}

internal sealed partial class Preferences
{
    public static readonly string[] StandardTabs = ["currency","crypto","weather","notes","tasks","system","timer"];
    public static readonly string[] Tabs = [..StandardTabs, "network", "reminders", "clipboard", "dota", "calculator", "json", "fortnite", "paint"];
    public bool CityPromptSeen { get; set; }
    public bool? ClipConsent { get; set; }
    public bool ClipBackground { get; set; } = true;
    public bool ClipPaused { get; set; }
    public bool TaskTools { get; set; }
    public bool HideClips { get; set; } = true;
    public int SnowHeight { get; set; }
    [JsonIgnore] public bool Snow { get; set; }
    public bool AlarmEnabled { get; set; } = true;
    public int AlarmVolume { get; set; } = 55;
    [JsonIgnore] public bool Blizzard { get; set; }
    public bool ProbeGateway { get; set; }
    public static readonly string[] Metrics = ["cpu","gpu","ram","disk","battery"];
    public static readonly string[] Defaults = ["USD","EUR","CNY","GBP","KZT"];
    public string[] Modules { get; set; } = [..StandardTabs];
    public string[] Currencies { get; set; } = [..Defaults];
    public string[] MetricsShown { get; set; } = [..Metrics];
    public string Lang { get; set; } = "ru";
    public string Theme { get; set; } = "dark";
    public bool Topmost { get; set; }
    public string ViewShortcut { get; set; } = "";
    public string City { get; set; } = "";
    public double? Lat { get; set; }
    public double? Lon { get; set; }
    public int TimerSeconds { get; set; } = 300;
    public double Width { get; set; } = 354;
    public double Height { get; set; } = 344;
    public double? X { get; set; }
    public double? Y { get; set; }
    public Preferences Copy()
    {
        var clone = JsonSerializer.Deserialize<Preferences>(JsonSerializer.SerializeToUtf8Bytes(this, Storage.Options), Storage.Options)!;
        clone.Snow = Snow;
        clone.Blizzard = Blizzard;
        return clone;
    }

    public void Normalize()
    {
        ViewShortcut ??= "";
        if (Modules == null || Currencies == null || MetricsShown == null || City == null ||
            Currencies.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException();
        Lang = Lang == "en" ? "en" : "ru";
        if (Theme is not ("light" or "navy" or "glass" or "amoled")) Theme = "dark";
        AlarmVolume = Math.Clamp(AlarmVolume,0,100);
        if (Lat == null || Lon == null) Lat = Lon = null;
        Modules = Tabs.Intersect(Modules).ToArray();
        if (Modules.Length == 0) Modules = ["currency"];
        MetricsShown = MetricsShown.Intersect(Metrics).ToArray();
        Currencies = Currencies.Select(x => x.ToUpperInvariant()).Distinct().ToArray();
        Width = Math.Max(Width, 280);
        Height = Math.Max(Height, 260);
        TimerSeconds = Math.Clamp(TimerSeconds, 1, 359999);
        if (Lat is < -90 or > 90 || Lon is < -180 or > 180) Lat = Lon = null;
    }
}

internal sealed class Profile
{
    public Preferences Settings { get; set; } = new();
    public string Notes { get; set; } = "";
    public List<Todo> Tasks { get; set; } = new();
    public List<Reminder> Reminders { get; set; } = new();
}

internal sealed partial class Storage(string folder)
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowDuplicateProperties = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    public string Folder => folder;
    public string StatePath => Path.Combine(folder, "profile.json");
    string CachePath => Path.Combine(folder, "cache.json");
    public Cache LoadCache()
    {
        try { return JsonSerializer.Deserialize<Cache>(File.ReadAllBytes(CachePath), Options)?.Validate() ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void SaveCache(Cache data) => Atomic(CachePath, JsonSerializer.SerializeToUtf8Bytes(data, Options));
}
