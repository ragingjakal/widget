using System.IO;
using System.Text.Json;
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
        Assert(db.Current.Heroes.Values.SelectMany(g=>g.Augments).All(a=>a.Contains(" • ")),"complete augment IDs");
        foreach(var guide in db.Current.Heroes.Values)
            Assert(guide.Items.Distinct().Count()==8 && guide.Items.All(n=>db.Catalog["items"][n].Hint.Length>0)
                && guide.Relics.Distinct().Count()>=2 && guide.Souvenirs.Distinct().Count()>=2,"expanded build");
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
        var mine=new Presets(1,new(){["Axe"]=[new("items","Проба","тест")]});
        db.SaveMine(mine);
        patch.Heroes["Snapfire"]=original with {Title="Тест"};
        db.Update(patch);
        Assert(new MidwayData(folder).Current.Heroes["Snapfire"].Title=="Тест","partial import persisted");
        var full=Path.Combine(folder,"roundtrip.json");
        db.Export(full,true);
        Assert(db.ReadMeta(full).Heroes.Values.Count(h=>h.Items.Length==8)==31,"round trip");
        db.Update(db.ReadMeta(db.Active+".bak"));
        Assert(db.Current.Heroes["Snapfire"].Title==original.Title && db.ReadPresets(db.Personal).Heroes["Axe"][0].Note=="тест","rollback independent");
        var bad=Path.Combine(folder,"bad.json");
        void Reject(string text,bool personal=false)
        {
            File.WriteAllText(bad,text);
            try { if(personal) db.ReadPresets(bad); else db.ReadMeta(bad); }
            catch(Exception e) when(e is JsonException or InvalidDataException or FormatException) { Assert(true,"rejected"); return; }
            throw new Exception("accepted invalid JSON: "+text[..Math.Min(80,text.Length)]);
        }
        Reject("{");
        Reject(sample.Replace("\"schemaVersion\": 1","\"schemaVersion\": 2"));
        Reject(sample.Replace("\"schemaVersion\": 1","\"schemaVersion\": 1, \"schemaVersion\": 1"));
        Reject(sample.Replace("Snapfire","BadHero"));
        Reject(sample.Replace("Daedalus","NoItem"));
        Reject(sample.Replace("Spread Shooter","BadSouvenir"));
        Reject(sample.Replace("2026-12-26","2026-02-31"));
        Reject(sample.Replace("https://","file://"));
        Reject(sample.Replace("\"report\": \"\"","\"report\": \"https://example.org\""));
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
