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
        var resume=new Storage(Directory.CreateDirectory(Path.Combine(root,"return")).FullName);
        File.WriteAllText(resume.StatePath,"""{"settings":{"modules":["notes"],"theme":"navy"},"notes":"stable edits"}""");
        File.WriteAllText(Path.Combine(resume.Folder,"modules-170.json"),"""["paint","fortnite"]""");
        var restoredTabs=resume.Load();
        Assert(restoredTabs.Notes=="stable edits" && restoredTabs.Settings.Modules.Contains("paint"),"restore extra tabs");
        resume.Save(restoredTabs);
        Assert(new Storage(resume.Folder).Load().Settings.Modules.Contains("fortnite"),"persist restored tabs");
        var removed = new Storage(Directory.CreateDirectory(Path.Combine(root,"legacy")).FullName);
        File.WriteAllText(removed.StatePath,"""{"settings":{"modules":["split"],"snow":true,"theme":"navy"},"notes":"safe"}""");
        var migrated = removed.Load();
        Assert(migrated.Settings.Modules.SequenceEqual(["currency"]) && !migrated.Settings.Snow,"obsolete only");
        migrated.Settings.Snow = true;
        migrated.Settings.Modules = ["split","tasks","notes","split"];
        migrated.Settings.Normalize();
        Assert(migrated.Settings.Copy().Snow,"session effects survive draft");
        removed.Save(migrated);
        var reopened = new Storage(removed.Folder).Load();
        Assert(!reopened.Settings.Snow && reopened.Settings.Theme=="navy","clean start preserves theme");
        Assert(reopened.Settings.Modules.SequenceEqual(["notes","tasks"]) && reopened.Notes=="safe","remove only old tab");
        foreach(bool edited in new[]{false,true})
        {
            var layouts=new Storage(Directory.CreateDirectory(Path.Combine(root,edited?"edited":"unchanged")).FullName);
            File.WriteAllText(layouts.StatePath, """
                {"settings":{"modules":["notes"],"theme":"navy","clip_paused":true,"timer_seconds":987},"notes":"fixture"}
                """.Replace("[\"notes\"]",edited?"[\"timer\",\"tasks\"]":"[\"notes\"]"));
            File.WriteAllText(layouts.Side, """
                {"schema":2,"modules":["calculator","notes"],"theme":"navy",
                 "fields":{"clip_consent":true,"clip_background":true,"city_prompt_seen":true,"layout_id":"games",
                 "layouts":[{"id":"default","name":"Default","order":["notes","calculator"],"visible":["notes","calculator"]},
                            {"id":"games","name":"Games","order":["json","dota","notes","currency"],"visible":["json","dota","currency"]}]}}
                """);
            string[] expected=edited ? new[]{"tasks","timer","json"} : ["currency","dota","json"];
            var imported=layouts.Load();
            Assert(imported.Settings.Modules.SequenceEqual(expected),edited?"legacy edits plus active modern tabs":"active layout wins");
            layouts.Save(imported);
            using var side=JsonDocument.Parse(File.ReadAllText(layouts.Side));
            var fields=side.RootElement.GetProperty("fields");
            Assert(!fields.TryGetProperty("layouts",out _) && !fields.TryGetProperty("layout_id",out _),"retire layouts");
            var restored=new Storage(layouts.Folder).Load();
            var prefs=restored.Settings;
            Assert(prefs.Modules.SequenceEqual(expected) && prefs.Theme=="navy" && prefs.ClipConsent == true &&
                prefs.ClipBackground && prefs.ClipPaused && prefs.CityPromptSeen && prefs.TimerSeconds==987 &&
                restored.Notes=="fixture","preserve migrated settings");
        }
        var s = new Storage(root);
        Assert(s.FirstRun,"first run");
        const string old = """{"settings":{"modules":["tasks","notes"],"city":"Тест"},"notes":"original"}""";
        File.WriteAllText(s.StatePath,old);
        var p = s.Load();
        p.Settings.CityPromptSeen = true;
        var copy = p.Settings.Copy();
        copy.Modules[0] = "dota";
        Assert(p.Settings.Modules.SequenceEqual(["notes","tasks"]),"copy and fixed order");
        s.Save(p);
        Assert(File.ReadAllText(Directory.GetFiles(root,"profile.before-v2.*").Single())==old,"snapshot");
        Assert(!File.ReadAllText(s.StatePath).Contains("city_prompt_seen"),"old projection");
        var first = File.ReadAllText(s.Side);
        s.Save(s.Load());
        Assert(File.ReadAllText(s.Side)==first && !File.Exists(s.Journal),"idempotent");
        File.WriteAllText(s.StatePath,old.Replace("original","edit").Replace("tasks","timer"));
        Reject(()=>s.Save(p));
        p = s.Load();
        Assert(p.Settings.CityPromptSeen && p.Notes=="edit" && p.Settings.Modules.SequenceEqual(["notes","timer"]),"merge edits");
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
