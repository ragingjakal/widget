using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DesktopWidget;

internal static class Feed
{
    static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        PooledConnectionLifetime = TimeSpan.FromMinutes(8),
        AutomaticDecompression = DecompressionMethods.All
    }) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 4_000_000 };

    static Feed()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Client.DefaultRequestHeaders.UserAgent.ParseAdd("DesktopWidget/1.0");
    }

    static async Task<byte[]> Bytes(string url, CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var reply = await Client.GetAsync(url, token).ConfigureAwait(false);
            if (attempt < 2 && (int)reply.StatusCode is 429 or 500 or 502 or 503 or 504)
            {
                var retry=reply.Headers.RetryAfter;
                var delay=retry?.Delta ?? (retry?.Date-DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(1 << attempt);
                if (delay>TimeSpan.FromSeconds(12)) reply.EnsureSuccessStatusCode();
                await Task.Delay(delay>TimeSpan.Zero?delay:TimeSpan.FromSeconds(1),token).ConfigureAwait(false);
                continue;
            }
            reply.EnsureSuccessStatusCode();
            return await reply.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        }
    }

    internal static async Task<JsonElement> Json(string url, CancellationToken token) =>
        JsonSerializer.Deserialize<JsonElement>(await Bytes(url, token).ConfigureAwait(false));
    static async Task<XElement> Xml(string url, CancellationToken token)
    {
        using var buffer = new MemoryStream(await Bytes(url, token).ConfigureAwait(false));
        return XElement.Load(buffer);
    }

    static Dictionary<string,string>? english;
    public static async Task<Rates> Currency(CancellationToken token)
    {
        const string url = "https://www.cbr-xml-daily.ru/daily_json.js";
        var daily = await Json(url, token);
        if (english is null)
        {
            try
            {
                var xml = await Xml("https://www.cbr.ru/scripts/XML_valFull.asp", token);
                english = xml.Elements("Item").ToDictionary(e => (string)e.Attribute("ID")!,
                    e => (string?)e.Element("EngName") ?? "");
            }
            catch (Exception) when (!token.IsCancellationRequested) { /* Есть код и русское название. */ }
        }
        var rows = daily.GetProperty("Valute").EnumerateObject().Select(pair =>
        {
            var v = pair.Value;
            string id = v.GetProperty("ID").GetString()!;
            double price = v.GetProperty("Value").GetDouble();
            return new Quote(pair.Name, id, v.GetProperty("Name").GetString()!,
                english?.GetValueOrDefault(id) ?? pair.Name, v.GetProperty("Nominal").GetInt32(),
                price, price - v.GetProperty("Previous").GetDouble());
        }).OrderBy(q => q.Code).ToArray();
        if (rows.Length == 0) throw new InvalidDataException();
        return new(daily.GetProperty("Date").GetString()![..10], rows);
    }

    public static async Task<Sample[]> History(string id, CancellationToken token)
    {
        var end = DateTime.Today.AddDays(1);
        var url = FormattableString.Invariant($"https://www.cbr.ru/scripts/XML_dynamic.asp?date_req1={end.AddDays(-31):dd/MM/yyyy}&date_req2={end:dd/MM/yyyy}&VAL_NM_RQ={Uri.EscapeDataString(id)}");
        var xml = await Xml(url, token);
        var samples = xml.Elements("Record").Select(r => new Sample(
            DateOnly.ParseExact((string)r.Attribute("Date")!, "dd.MM.yyyy", CultureInfo.InvariantCulture),
            double.Parse(r.Element("Value")!.Value.Replace(',', '.'), CultureInfo.InvariantCulture))).ToArray();
        return samples.Length >= 2 ? samples : throw new InvalidDataException();
    }

    static readonly Dictionary<string,string> Coins = new()
    {
        ["bitcoin"]="BTC", ["ethereum"]="ETH", ["binancecoin"]="BNB", ["solana"]="SOL",
        ["ripple"]="XRP", ["dogecoin"]="DOGE", ["the-open-network"]="TON"
    };

    public static async Task<Price[]> Crypto(CancellationToken token)
    {
        var url = $"https://api.coingecko.com/api/v3/simple/price?ids={string.Join(",",Coins.Keys)}&vs_currencies=usd&include_24hr_change=true";
        var prices = await Json(url, token);
        var rows = new List<Price>();
        foreach (var (id, code) in Coins)
            if (prices.TryGetProperty(id, out var item))
                rows.Add(new(code, item.GetProperty("usd").GetDouble(),
                    item.TryGetProperty("usd_24h_change", out var change) && change.ValueKind == JsonValueKind.Number
                        ? change.GetDouble() : 0));
        return rows.Count > 0 ? rows.ToArray() : throw new InvalidDataException();
    }

    public static async Task<bool> FindCity(Preferences p, CancellationToken token)
    {
        var url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(p.City)}&count=1&language={p.Lang}";
        var result = await Json(url, token);
        if (!result.TryGetProperty("results", out var places) || places.GetArrayLength() == 0) return false;
        p.City = places[0].GetProperty("name").GetString()!;
        p.Lat = places[0].GetProperty("latitude").GetDouble();
        p.Lon = places[0].GetProperty("longitude").GetDouble();
        return true;
    }

    public static Weather ReadWeather(string city, JsonElement now, Day[] days)
    {
        double Number(string key) => now.GetProperty(key).GetDouble();
        return new(city, (int)Number("weather_code"), Number("temperature_2m"),
            Number("apparent_temperature"), Number("wind_speed_10m"),
            Number("relative_humidity_2m"), Number("surface_pressure") * .750062, days);
    }

    public static async Task<Weather> Forecast(Preferences p, CancellationToken token)
    {
        string url = FormattableString.Invariant($"https://api.open-meteo.com/v1/forecast?latitude={p.Lat}&longitude={p.Lon}")
            + "&current=temperature_2m,apparent_temperature,relative_humidity_2m,surface_pressure,wind_speed_10m,weather_code"
            + "&daily=weather_code,temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=4&wind_speed_unit=ms";
        var result = await Json(url, token);
        var daily = result.GetProperty("daily");
        var days = Enumerable.Range(1, 3).Select(i => new Day(
            daily.GetProperty("time")[i].Deserialize<DateOnly>(), daily.GetProperty("weather_code")[i].GetInt32(),
            daily.GetProperty("temperature_2m_max")[i].GetDouble(),daily.GetProperty("temperature_2m_min")[i].GetDouble())).ToArray();
        return ReadWeather(p.City, result.GetProperty("current"), days);
    }
}
