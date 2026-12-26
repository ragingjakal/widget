using System.IO;
using System.Text.Json;
using static DesktopWidget.Checks;

namespace DesktopWidget;

internal static class ProfileChecks
{
    internal static void Run(string root)
    {
        static void Reject(Action action)
        {
            try { action(); throw new Exception("Damaged input accepted"); }
            catch(Exception e) when (e is IOException or InvalidDataException or JsonException)
            { Assert(true,"rejected"); }
        }
        var s = new Storage(root);
        Assert(s.FirstRun,"first run");
        const string old = """{"settings":{"modules":["tasks","notes"],"city":"Тест"},"notes":"original"}""";
        File.WriteAllText(s.StatePath,old);
        var p = s.Load();
        p.Settings.CityPromptSeen = true;
        var copy = p.Settings.Copy();
        copy.Modules[0] = "dota";
        Assert(p.Settings.Modules[0]=="tasks","copy");
        s.Save(p);
        Assert(File.ReadAllText(Directory.GetFiles(root,"profile.before-v2.*").Single())==old,"snapshot");
        Assert(!File.ReadAllText(s.StatePath).Contains("city_prompt_seen"),"old projection");
        var first = File.ReadAllText(s.Side);
        s.Save(s.Load());
        Assert(File.ReadAllText(s.Side)==first && !File.Exists(s.Journal),"idempotent");
        File.WriteAllText(s.StatePath,old.Replace("original","edit").Replace("tasks","timer"));
        Reject(()=>s.Save(p));
        p = s.Load();
        Assert(p.Settings.CityPromptSeen && p.Notes=="edit" && p.Settings.Modules[0]=="timer","merge edits");
        s.AfterLegacyWrite = ()=>throw new IOException("power loss");
        p.Notes = "recover";
        p.Settings.CityPromptSeen=false;
        Reject(()=>s.Save(p));
        Assert(File.Exists(s.Journal),"pending");
        s = new Storage(root);
        p = s.Load();
        Assert(!p.Settings.CityPromptSeen && p.Notes=="recover" && !File.Exists(s.Journal),"resume");
        foreach (var path in new[]{s.StatePath,s.Side,s.Journal})
        {
            var bytes = File.Exists(path) ? File.ReadAllBytes(path) : null;
            File.WriteAllText(path,"{");
            Reject(()=>s.Load());
            Reject(()=>s.Save(p));
            Assert(File.ReadAllText(path)=="{","corruption preserved");
            if (bytes==null) File.Delete(path); else File.WriteAllBytes(path,bytes);
        }
        File.WriteAllText(s.StatePath,"""{"notes":"one","notes":"two"}""");
        Reject(()=>s.Load());
    }
}
