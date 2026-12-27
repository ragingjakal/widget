using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using static DesktopWidget.Checks;
using static DesktopWidget.MidwayData;

namespace DesktopWidget;

internal sealed partial class MainWindow
{
    void CheckMidway()
    {
        string folder=Path.Combine(store.Folder,"catalog-test");
        Directory.CreateDirectory(folder);
        var db=new MidwayData(folder);
        Assert(db.Current.Heroes.Count==31 && db.Current.Heroes.Values.All(h=>h.Items.Length>0 &&
            h.Souvenirs.Length>0&&h.Augments.Length>=2&&h.Relics.Length>0),"31 recommendations");
        static IEnumerable<Guide> Builds(Guide g)=>g.Variants();
        var kunkka=db.Current.Heroes["Kunkka"];
        Assert(db.Current.SchemaVersion==2 && kunkka.Id=="torrent-ghostship" &&
            kunkka.Variants().Any(g=>g.Id=="tidebringer"),"Kunkka variants");
        Assert(Builds(db.Current.Heroes["Legion Commander"]).All(g=>!g.Items.Contains("Crimson Guard")),"LC items");
        var bundledTitle=db.Current.Heroes["Snapfire"].Title;
        var guides=db.Current.Heroes.Values.SelectMany(Builds);
        Assert(guides.SelectMany(g=>g.Augments).All(a=>a.Contains(" • ")),"complete augment IDs");
        foreach(var guide in guides)
            Assert(guide.Items.Length is >=1 and <=9 && guide.Items.Distinct().Count()==guide.Items.Length &&
                guide.Items.All(n=>db.Catalog["items"][n].Hint.Length>0),"build items");
        var index=new MidwaySearch.Index(db,db.Catalog.SelectMany(pair=>pair.Value.Keys.Select(n=>new Pick(pair.Key,n))));
        void First(string q,string answer)=>Assert(index.Find(q).FirstOrDefault()?.Name==answer,"search "+q);
        foreach(var q in new[]{"Octarine","OCT","октарин"," ОКТАРИН  - кор ","octarien","октaрин","octarime","щсе","oktarin","octarine-core"})
            First(q,"Octarine Core");
        First("бабка","Snapfire");
        First("бкб","Black King Bar");
        First("спред шутер","Spread Shooter");
        First("spred shooter","Spread Shooter");
        First("балиста","Ballista");
        First("шреддер","Lil' Shredder • число атак");
        First("щсефкшту","Octarine Core");
        Assert(index.Find("ОКТАРИН-КОР","items").Single().Name=="Octarine Core","type filter");
        Assert(index.Find("длитльность","augments").Any(),"augment typo");
        Assert(index.Find("sp").Take(4).Count()>1,"ambiguous");
        var schema=File.ReadAllText(Bundled("dota-meta.schema.json"));
        var sample=File.ReadAllText(Bundled("dota-meta.example.json"));
        var prompt=Prompt();
        var parts=prompt.Split('\n');
        Assert(JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(schema),
            JsonSerializer.Deserialize<JsonElement>(parts.First(l=>l.StartsWith("{")))),"schema in prompt");
        Assert(JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(sample),
            JsonSerializer.Deserialize<JsonElement>(parts.Last())),"example in prompt");
        var patch=db.ReadMeta(Bundled("dota-meta.example.json"));
        var original=patch.Heroes["Snapfire"];
        Assert(patch.SchemaVersion==2 && original.Id.Length>0 && original.Alternatives is null,"single v2 example");
        var mine=new Presets(1,new(){["Axe"]=[new("items","Проба","тест")]});
        db.SaveMine(mine);
        patch.Heroes["Snapfire"]=original with {Title="Тест"};
        db.Update(patch);
        Assert(new MidwayData(folder).Current.Heroes["Snapfire"].Title=="Тест","partial import persisted");
        var full=Path.Combine(folder,"roundtrip.json");
        db.Export(full,true);
        var exported=db.ReadMeta(full);
        Assert(exported.SchemaVersion==2 && exported.Heroes.Count==31 &&
            Builds(exported.Heroes["Kunkka"]).Select(g=>g.Id).SequenceEqual(Builds(kunkka).Select(g=>g.Id)),"round trip");
        var serialized=JsonNode.Parse(File.ReadAllText(full))!;
        Assert((int)serialized["schemaVersion"]! ==2 &&
            serialized["heroes"]!["Kunkka"]!["alternatives"]!.AsArray().All(a=>!a!.AsObject().ContainsKey("alternatives")),"flat export");
        serialized["schemaVersion"]=1;
        foreach(var entry in serialized["heroes"]!.AsObject())
        {
            entry.Value!.AsObject().Remove("id");
            entry.Value!.AsObject().Remove("alternatives");
        }
        var oldFolder=Path.Combine(folder,"v1");
        var oldPath=Path.Combine(oldFolder,"Midway","meta.json");
        Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
        File.WriteAllText(oldPath,serialized.ToJsonString(new JsonSerializerOptions {
            Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        var upgraded=new MidwayData(oldFolder);
        Assert(upgraded.Warning=="" && upgraded.Current.SchemaVersion==2 &&
            upgraded.Current.Heroes.Values.All(g=>g.Id=="legacy" && g.Alternatives is null) &&
            upgraded.Current.Heroes["Snapfire"].Title=="Тест","load complete v1 profile");
        upgraded.Update(new Meta(2,new(){["Kunkka"]=kunkka}));
        var reopened=new MidwayData(oldFolder);
        Assert(reopened.Warning=="" && reopened.Current.Heroes["Kunkka"].Id==kunkka.Id &&
            reopened.Current.Heroes["Snapfire"].Id=="legacy","persist mixed profile");
        db.Update(db.ReadMeta(db.Active+".bak"));
        Assert(db.Current.Heroes["Snapfire"].Title==bundledTitle && db.ReadPresets(db.Personal).Heroes["Axe"][0].Note=="тест","rollback independent");
        var bad=Path.Combine(folder,"bad.json");
        void Reject(string text,bool personal=false)
        {
            File.WriteAllText(bad,text);
            try { if(personal) db.ReadPresets(bad); else db.ReadMeta(bad); }
            catch(Exception e) when(e is JsonException or InvalidDataException or FormatException) { Assert(true,"rejected"); return; }
            throw new Exception("accepted invalid JSON: "+text[..Math.Min(80,text.Length)]);
        }
        Reject("{");
        Reject(sample.Insert(sample.IndexOf('{')+1,"\"schemaVersion\":2,"));
        var root=JsonNode.Parse(sample)!;
        var snap=root["heroes"]!["Snapfire"]!.AsObject();
        root["schemaVersion"]=3;
        Reject(root.ToJsonString());
        root["schemaVersion"]=1;
        Reject(root.ToJsonString());
        snap.Remove("id");
        File.WriteAllText(bad,root.ToJsonString());
        var migrated=db.ReadMeta(bad);
        var legacy=migrated.Heroes["Snapfire"];
        Assert(migrated.SchemaVersion==2 && legacy.Id=="legacy" && legacy.Alternatives is null &&
            legacy.Title==original.Title && legacy.Items.SequenceEqual(original.Items),"v1 upgrade");
        var oldItems=snap["items"]!.DeepClone();
        snap["items"]=new JsonArray();
        File.WriteAllText(bad,root.ToJsonString());
        var isolated=new MidwayData(Path.Combine(folder,"empty-v1"));
        var incomplete=isolated.ReadMeta(bad);
        isolated.Update(incomplete);
        var emptyExport=Path.Combine(folder,"empty-v1-export.json");
        isolated.Export(emptyExport,true);
        var imported=db.ReadMeta(emptyExport).Heroes["Snapfire"];
        Assert(imported.Id=="legacy" && imported.Items.Length==0 &&
            imported.Augments.SequenceEqual(original.Augments),"empty v1 items survive export");
        snap["items"]=oldItems;
        root["schemaVersion"]=2;
        Reject(root.ToJsonString());
        foreach(var id in new[]{"","Axe","9start","bad_id","abc\n",new string('a',41)})
        {
            snap["id"]=id;
            Reject(root.ToJsonString());
        }
        snap["id"]=original.Id;
        var alt=snap.DeepClone().AsObject();
        snap["alternatives"]=new JsonArray(alt);
        Reject(root.ToJsonString());
        alt.Remove("id");
        Reject(root.ToJsonString());
        alt["id"]=new string('x',40);
        alt["alternatives"]=new JsonArray();
        Reject(root.ToJsonString());
        alt.Remove("alternatives");
        alt["items"]=new JsonArray();
        Reject(root.ToJsonString());
        var items=db.Catalog["items"].Keys.Take(10).ToArray();
        alt["items"]=JsonSerializer.SerializeToNode(items);
        Reject(root.ToJsonString());
        alt["items"]=JsonSerializer.SerializeToNode(items[..9]);
        snap["items"]=new JsonArray("Daedalus");
        File.WriteAllText(bad,root.ToJsonString());
        var limits=db.ReadMeta(bad).Heroes["Snapfire"];
        Assert(limits.Items.Length==1 && limits.Alternatives!.Single().Items.SequenceEqual(items[..9]),"1–9 items");
        snap["alternatives"]!.AsArray().Add(alt.DeepClone());
        Reject(root.ToJsonString());
        Reject(sample.Replace("Snapfire","BadHero"));
        Reject(sample.Replace("Daedalus","NoItem"));
        Reject(sample.Replace("Spread Shooter","BadSouvenir"));
        Reject(sample.Replace(original.Date,"2026-02-31"));
        Reject(sample.Replace("https://","file://"));
        var unpaired=JsonNode.Parse(sample)!;
        unpaired["heroes"]!["Snapfire"]!["report"]="https://example.org";
        Reject(unpaired.ToJsonString());
        Reject(new string(' ',262145));
        db.Export(Path.Combine(folder,"mine.json"),false);
        var saved=File.ReadAllText(db.Personal);
        Reject(saved.Replace("\"items\"","\"script\""),true);
        Reject(saved.Replace("\"png\": \"\"","\"png\": \"not-png\""),true);
        File.WriteAllText(db.Personal,"{");
        var recovered=new MidwayData(folder);
        Assert(recovered.PersonalBroken,"detect corrupt preset");
        recovered.SaveMine(recovered.ReadPresets(Path.Combine(folder,"mine.json")),true);
        Assert(recovered.Mine.Heroes.Count==1 && File.ReadAllText(Directory.GetFiles(db.Folder,"*.broken").Single())=="{","preserve broken file");
        File.WriteAllText(db.Active,"broken");
        var fallback=new MidwayData(folder);
        Assert(fallback.Warning!="" && fallback.Current.Heroes.Count==31,"corrupt meta fallback");
        fallback.Update(fallback.ReadMeta(db.Active+".bak"));
        Assert(fallback.Warning=="" && fallback.Current.Heroes["Snapfire"].Title=="Тест","recover from backup");
    }
}
