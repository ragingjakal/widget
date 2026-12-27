using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace DesktopWidget;

internal static class ShopFeed
{
    internal record Offer(string Section,string Id,string Name,string[] Terms,string Image,string Price,string Ends,int Width,string Contents);
    internal record Rotation(string Date,string Hash,DateTimeOffset Expires,bool Stale,string Attribution,Offer[] Items);
    record Saved(string? Tag,Rotation Shop);
    static readonly HttpClient Http=new(new HttpClientHandler {AutomaticDecompression=DecompressionMethods.All,AllowAutoRedirect=false})
        {Timeout=TimeSpan.FromSeconds(15),MaxResponseContentBufferSize=12_000_000};
    static readonly Dictionary<string,DateTimeOffset> Retry=new();
    static JsonElement Field(this JsonElement node,string key) =>
        node.ValueKind==JsonValueKind.Object && node.TryGetProperty(key,out var v) ? v : default;
    static string Value(this JsonElement node,string key) => node.Field(key).ToString();
    static IEnumerable<JsonElement> ArrayOf(this JsonElement node,string key) =>
        node.Field(key).ValueKind==JsonValueKind.Array ? node.Field(key).EnumerateArray() : [];
    static string First(params string[] values) => values.FirstOrDefault(x=>!string.IsNullOrWhiteSpace(x)) ?? "";
    static string End(string date) => DateTimeOffset.TryParse(date,out var end) ? end.UtcDateTime.ToString("dd.MM HH:mm 'UTC'") : "";

    internal static Rotation Parse(byte[] bytes,bool alternate)
    {
        using var doc=JsonDocument.Parse(bytes);
        var root=doc.RootElement;
        var data=root.GetProperty("data");
        var offers=new List<Offer>();
        string attribution="", hash=data.Value("hash");
        var date=data.GetProperty(alternate?"shopDate":"date").GetString()!;
        var expires=alternate ? data.GetProperty("expiresAt").GetDateTimeOffset() :
            new DateTimeOffset(data.GetProperty("date").GetDateTimeOffset().UtcDateTime.Date.AddDays(1));
        if (alternate)
        {
            attribution=root.GetProperty("meta").GetProperty("attribution").Value("url");
            if (!Uri.TryCreate(attribution,UriKind.Absolute,out var link) || link.Scheme!="https" || link.Host!="itemshop.gg")
                throw new InvalidDataException();
            foreach (var section in data.ArrayOf("sections").Where(s=>s.Field("upcoming").ValueKind!=JsonValueKind.True))
            foreach (var item in section.ArrayOf("items"))
            {
                var price=item.Field("price");
                var names=item.ArrayOf("contents").Select(x=>x.Value("name")).Where(x=>x!="").ToArray();
                var name=item.Value("name");
                offers.Add(new(section.Value("title"),item.Value("id"),name,[name,..names],
                    item.Field("images").Value("card"),First(price.Value("label"),price.Value("amount")+" "+price.Value("currency")),
                    End(First(item.Field("availability").Value("until"),section.Value("endsAt"))),
                    names.Length>1 ? 2 : 1,string.Join(", ",names)));
            }
        }
        else
        {
            if (hash=="") throw new InvalidDataException();
            foreach (var item in data.ArrayOf("entries").OrderByDescending(x=>x.Field("layout").Field("rank").ValueKind==JsonValueKind.Number
                ? x.Field("layout").Field("rank").GetInt32() : -1)
                .ThenByDescending(x=>x.Value("layoutId"),StringComparer.Ordinal)
                .ThenByDescending(x=>x.GetProperty("sortPriority").GetInt32()))
            {
                var parts=new[]{"brItems","tracks","cars","instruments","legoKits","jamTracks"}.SelectMany(k=>item.ArrayOf(k)).ToArray();
                var names=parts.Select(x=>First(x.Value("name"),x.Value("title"))).Where(x=>x!="").ToArray();
                var bundle=item.Field("bundle");
                var name=First(bundle.Value("name"),names.FirstOrDefault()??"",item.Value("offerTag"));
                if (name=="") continue;
                var first=parts.FirstOrDefault();
                var images=first.Field("images");
                var art=First(bundle.Value("image"),item.Field("newDisplayAsset").ArrayOf("renderImages").FirstOrDefault().Value("image"),
                    images.Value("featured"),images.Value("icon"),images.Value("large"),images.Value("small"),first.Value("albumArt"));
                var width=int.TryParse(item.Value("tileSize").Split('_').ElementAtOrDefault(1),out int span)?Math.Clamp(span,1,4):1;
                offers.Add(new(item.Field("layout").Value("name"),item.Value("offerId"),name,[name,..names],art,
                    item.GetProperty("finalPrice").GetInt32()+" V-Bucks",End(item.Value("outDate")),width,
                    names.Length>1 ? string.Join(", ",names) : ""));
            }
        }
        if (offers.Count is 0 or >2500 || offers.Any(o=>o.Id=="" || o.Name=="")) throw new InvalidDataException();
        return new(date,hash,expires,data.Field("stale").ValueKind==JsonValueKind.True,attribution,offers.ToArray());
    }

    static T? Read<T>(string file) where T:class
    {
        try { return new FileInfo(file).Length<=12_000_000 ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(file)) : null; }
        catch(Exception) { return null; }
    }
    static void Cache<T>(string file,T value)
    {
        try
        {
            var bytes=JsonSerializer.SerializeToUtf8Bytes(value);
            if(bytes.Length<=12_000_000) Storage.Atomic(file,bytes);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
    }
    static async Task<Rotation> Request(string folder,string lang,CancellationToken token)
    {
        bool alternate=lang=="fallback";
        string url=alternate?"https://itemshop.gg/api/v1/shop/fortnite":"https://fortnite-api.com/v2/shop?language="+lang;
        string file=Path.Combine(folder,"shop-"+lang+".json");
        var old=Read<Saved>(file);
        for(int i=0;;i++)
        {
            lock(Retry) if (Retry.GetValueOrDefault(url)>DateTimeOffset.UtcNow) throw new HttpRequestException("Retry later");
            using var request=new HttpRequestMessage(HttpMethod.Get,url);
            if (old?.Tag!=null) request.Headers.IfNoneMatch.ParseAdd(old.Tag);
            using var response=await Http.SendAsync(request,token).ConfigureAwait(false);
            if (response.StatusCode==HttpStatusCode.NotModified && old!=null) return old.Shop;
            if ((int)response.StatusCode==429)
            {
                var wait=response.Headers.RetryAfter;
                lock(Retry) Retry[url]=wait?.Date ?? DateTimeOffset.UtcNow.Add(wait?.Delta??TimeSpan.FromMinutes(2));
            }
            if ((int)response.StatusCode>=500 && i<1) { await Task.Delay(1000,token); continue; }
            response.EnsureSuccessStatusCode();
            var bytes=await response.Content.ReadAsByteArrayAsync(token);
            var shop=Parse(bytes,alternate);
            if(!alternate)
            {
                using var document=JsonDocument.Parse(bytes);
                var names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                foreach(var entry in document.RootElement.GetProperty("data").ArrayOf("entries"))
                    foreach(var part in new[]{"brItems","tracks","cars","instruments","legoKits"}.SelectMany(k=>entry.ArrayOf(k)))
                        if(part.Value("id")!="" && First(part.Value("name"),part.Value("title")) is {Length:>0} label)
                            names[part.Value("id")]=label;
                Cache(Path.Combine(folder,"shop-labels-"+lang+".json"),names);
            }
            Cache(file,new Saved(response.Headers.ETag?.ToString(),shop));
            return shop;
        }
    }

    internal static async Task<Rotation> Load(string folder,string lang,CancellationToken token)
    {
        string file=Path.Combine(folder,"rotation-"+lang+".json");
        try
        {
            Rotation shop;
            try
            {
                shop=await Request(folder,lang,token);
                if (shop.Expires<=DateTimeOffset.UtcNow) throw new InvalidDataException();
                try
                {
                    var second=await Request(folder,lang=="ru"?"en":"ru",token);
                    if (shop.Date==second.Date && shop.Hash==second.Hash)
                    {
                        var byId=second.Items.ToLookup(x=>x.Id);
                        shop=shop with { Items=shop.Items.Select(o=>o with {
                            Terms=o.Terms.Concat(byId[o.Id].SelectMany(x=>x.Terms)).Distinct().ToArray() }).ToArray() };
                    }
                }
                catch(Exception) when(!token.IsCancellationRequested) { }
            }
            catch(Exception) when(!token.IsCancellationRequested)
            {
                shop=await Request(folder,"fallback",token);
                var labels=new[]{"ru","en"}.Select(language=>Read<Dictionary<string,string>>(
                    Path.Combine(folder,"shop-labels-"+language+".json"))).OfType<Dictionary<string,string>>().ToArray();
                shop=shop with { Items=shop.Items.Select(o=>o with {
                    Terms=o.Terms.Concat(labels.Select(names=>names.GetValueOrDefault(o.Id,""))).Where(x=>x!="").Distinct().ToArray()
                }).ToArray() };
            }
            token.ThrowIfCancellationRequested();
            Cache(file,shop);
            return shop;
        }
        catch(Exception) when(!token.IsCancellationRequested)
        {
            if (Read<Rotation>(file) is {Items.Length:>0} saved) return saved with { Stale=true };
            throw;
        }
    }

    internal static int Score(string term,string query)
    {
        if (query=="") return 0;
        if (term.Equals(query,StringComparison.OrdinalIgnoreCase)) return 0;
        if (term.Contains(query,StringComparison.OrdinalIgnoreCase)) return 1;
        if (query.Length<3 || query.Length>80) return 99;
        var word=term.ToUpperInvariant();
        var pattern=query.ToUpperInvariant();
        var previous=Enumerable.Range(0,pattern.Length+1).ToArray();
        var current=new int[previous.Length];
        int best=99;
        foreach (char c in word)
        {
            for(int i=1;i<=pattern.Length;i++)
                current[i]=Math.Min(Math.Min(previous[i]+1,current[i-1]+1),previous[i-1]+(pattern[i-1]==c?0:1));
            best=Math.Min(best,current[^1]);
            (previous,current)=(current,previous);
        }
        return best<=(pattern.Length>=6?2:1) ? best+1 : 99;
    }
}
