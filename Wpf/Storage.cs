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

internal sealed class Preferences
{
    public static readonly string[] StandardTabs = ["currency","crypto","weather","notes","tasks","system","timer"];
    public static readonly string[] Tabs = [..StandardTabs, "network", "reminders", "clipboard", "split", "dota"];
    public bool ClipPaused { get; set; }
    public bool TaskTools { get; set; }
    public bool HideClips { get; set; } = true;
    public bool Snow { get; set; }
    public bool AlarmEnabled { get; set; } = true;
    public int AlarmVolume { get; set; } = 55;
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
    public Preferences Copy() => (Preferences)MemberwiseClone();

    public void Normalize()
    {
        ViewShortcut ??= "";
        if (Modules == null || Currencies == null || MetricsShown == null || City == null ||
            Currencies.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException();
        Lang = Lang == "en" ? "en" : "ru";
        if (Theme is not ("light" or "navy" or "glass" or "amoled")) Theme = "dark";
        AlarmVolume = Math.Clamp(AlarmVolume,0,100);
        if (Lat == null || Lon == null) Lat = Lon = null;
        Modules = Modules.Intersect(Tabs).ToArray();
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
    public Profile Copy() => new() { Settings = Settings.Copy(), Notes = Notes, Tasks = [..Tasks], Reminders = [..Reminders] };
}

internal sealed class Storage(string folder)
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    public string Folder => folder;
    public string StatePath => Path.Combine(folder, "profile.json");
    string CachePath => Path.Combine(folder, "cache.json");
    public Profile Load()
    {
        if (!File.Exists(StatePath)) return new();
        var profile = JsonSerializer.Deserialize<Profile>(File.ReadAllBytes(StatePath), Options)
                      ?? throw new InvalidDataException();
        if (profile.Settings == null || profile.Tasks?.Any(t => t?.Text == null) == true) throw new InvalidDataException();
        profile.Settings.Normalize();
        if (profile.Reminders == null || profile.Reminders.Any(r => r?.Text == null) || profile.Tasks is null || profile.Notes is null) throw new InvalidDataException();
        return profile;
    }

    public Cache LoadCache()
    {
        try { return JsonSerializer.Deserialize<Cache>(File.ReadAllBytes(CachePath), Options)?.Validate() ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(Profile data) => Write(StatePath, data);
    public void SaveCache(Cache data) => Write(CachePath, data);
    public void Backup()
    {
        if (File.Exists(StatePath))
            File.Copy(StatePath, Path.Combine(folder, $"profile-before-import-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}.json"));
    }

    void Write<T>(string target, T data)
    {
        Directory.CreateDirectory(folder);
        var tmp = target + ".tmp";
        File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(data, Options));
        if (File.Exists(target)) File.Replace(tmp, target, target == StatePath ? target + ".bak" : null);
        else File.Move(tmp, target);
    }
}

internal static class Legacy
{
    static readonly string[] Names = ["widget_config.json","widget_notes.json","widget_tasks.json","widget_cache.json"];
    public static bool Exists(string folder) => Names.Any(n => File.Exists(Path.Combine(folder, n)));
    static JsonElement Read(string path)
    {
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream);
        return doc.RootElement.Clone();
    }
    static T Get<T>(this JsonElement e, string key, T fallback) =>
        e.TryGetProperty(key, out var item) && item.ValueKind != JsonValueKind.Null
            ? item.Deserialize<T>(Storage.Options) ?? fallback : fallback;
    public static (Profile,Cache) Import(string folder, Profile current, Cache cache, double dpi)
    {
        if (!Exists(folder)) throw new FileNotFoundException();
        var data = current.Copy();
        string FileAt(int i) => Path.Combine(folder, Names[i]);
        if (File.Exists(FileAt(0)))
        {
            var c = Read(FileAt(0));
            var p = data.Settings;
            p.Modules = c.Get("modules", p.Modules).Concat(p.Modules.Except(Preferences.StandardTabs)).Distinct().ToArray();
            p.MetricsShown = c.Get("metrics", p.MetricsShown);
            p.Currencies = c.Get("currencies", p.Currencies);
            p.Lang = c.Get("lang", p.Lang);
            p.Theme = c.Get("theme", p.Theme);
            p.Topmost = c.Get("topmost", p.Topmost);
            p.Width = c.Get("width", p.Width);
            p.Height = c.Get("height", p.Height);
            if (c.TryGetProperty("x", out var x) && x.ValueKind == JsonValueKind.Number) p.X = x.GetDouble() / dpi;
            if (c.TryGetProperty("y", out var y) && y.ValueKind == JsonValueKind.Number) p.Y = y.GetDouble() / dpi;
            p.City = c.Get("city", p.City);
            bool sameCity = p.City == current.Settings.City;
            p.Lat = c.Get<double?>("lat", sameCity ? p.Lat : null);
            p.Lon = c.Get<double?>("lon", sameCity ? p.Lon : null);
            p.TimerSeconds = c.Get("timer_seconds", c.TryGetProperty("minutes", out var min)
                ? checked(min.GetInt32() * 60) : p.TimerSeconds);
            p.Normalize();
        }
        if (File.Exists(FileAt(1))) data.Notes = Read(FileAt(1)).GetProperty("text").GetString() ?? throw new InvalidDataException();
        if (File.Exists(FileAt(2)))
            data.Tasks = Read(FileAt(2)).EnumerateArray().Select(t => new Todo(
                t.GetProperty("text").GetString() ?? throw new InvalidDataException(),
                t.GetProperty("done").GetBoolean())).ToList();
        var copy = new Cache { Currency = cache.Currency, Crypto = cache.Crypto,
            Weather = cache.Weather?.Data.City == data.Settings.City ? cache.Weather : null, Charts = new(cache.Charts) };
        if (File.Exists(FileAt(3)))
        {
            // Отсутствие или повреждение необязательного кеша не мешает переносу личных данных.
            try
            {
                var old = Read(FileAt(3));
                static DateTimeOffset Stamp(JsonElement e) => DateTimeOffset.FromUnixTimeSeconds((long)e.Get("fetched", 0d));
                if (old.TryGetProperty("currency", out var rates))
                    copy.Currency = new(Stamp(rates), rates.Deserialize<Rates>(Storage.Options) ?? throw new JsonException());
                if (old.TryGetProperty("crypto", out var crypto))
                    copy.Crypto = new(Stamp(crypto), crypto.GetProperty("rows").EnumerateArray().Select(r =>
                        new Price(r[0].GetString()!, r[1].GetDouble(), r[2].GetDouble())).ToArray());
                if (old.TryGetProperty("weather", out var w) && w.Get("city", "") == data.Settings.City)
                    copy.Weather = new(Stamp(w), Feed.ReadWeather(data.Settings.City, w.GetProperty("now"),
                        w.GetProperty("days").EnumerateArray().Select(r => new Day(r[0].Deserialize<DateOnly>(),
                            r[1].GetInt32(), r[2].GetDouble(), r[3].GetDouble())).ToArray()));
            }
            catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException
                or KeyNotFoundException or ArgumentException or IndexOutOfRangeException) { }
        }
        return (data, copy.Validate());
    }
}
