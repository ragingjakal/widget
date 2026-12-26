using System.IO;
using System.Text.Json;
using System.Text;
using static DesktopWidget.WidgetUpdate;

namespace DesktopWidget;

internal static class UpdateChecks
{
    internal static void CheckUpdate(string temp,string dir)
    {
        void Reject(Action a)
        {
            try { a(); }
            catch(InvalidDataException) { Checks.Assert(true,"rejected"); return; }
            throw new Exception("Invalid update accepted");
        }
        var bytes=File.ReadAllBytes(Path.Combine(dir,"channel.json"));
        var r=Verify(bytes,Beta?"beta":"stable");
        Checks.Assert(!Available(r),"current version");
        Checks.Assert(Available(r with {Version="1.2.0-e.3",Channel="beta"}),"e2");
        Checks.Assert(Available(r with {Version="1.2.0",Channel="stable"}),"stable");
        Reject(()=>Verify(bytes,Beta?"stable":"beta"));
        Reject(()=>Verify(JsonSerializer.SerializeToUtf8Bytes(r with {Sha256=new string('0',64)}),r.Channel));
        var zip=Path.Combine(dir,r.FileName);
        var input=Path.Combine(temp,"in");
        Reject(()=>Extract(zip,input,r with {Sha256=new string('A',64)}));
        Extract(zip,input,r);
        var root=Path.Combine(temp,"install");
        Directory.CreateDirectory(Path.Combine(root,"licenses"));
        foreach(var n in Files) File.WriteAllText(Path.Combine(root,n),"old");
        Directory.CreateDirectory(Path.Combine(root,"Data","Midway"));
        var user=Path.Combine(root,"Data","Midway","meta.json");
        File.WriteAllText(user,"personal");
        var profile=Path.Combine(root,"Data","profile.json");
        File.WriteAllText(profile,"original");
        ReplaceFiles(root,Path.Combine(temp,"stage"),input);
        Checks.Assert(new FileInfo(Path.Combine(root,"DesktopWidget.exe")).Length>1000000,"installed");
        ReplaceFiles(root,Path.Combine(temp,"rollback"),Backup(root));
        Checks.Assert(Files.All(n=>File.ReadAllText(Path.Combine(root,n))=="old"),"rollback");
        File.Delete(Path.Combine(input,"START.txt"));
        try { ReplaceFiles(root,Path.Combine(temp,"broken"),input); throw new Exception("missing entry"); }
        catch(FileNotFoundException) {}
        Checks.Assert(Files.All(n=>File.ReadAllText(Path.Combine(root,n))=="old"),"automatic restore");
        Checks.Assert(File.ReadAllText(user)=="personal" && File.ReadAllText(profile)=="original","preservation");
    }
}
