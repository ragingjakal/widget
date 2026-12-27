using System.IO;
using System.Text.Json;
using System.Text;
using static DesktopWidget.WidgetUpdate;

namespace DesktopWidget;

internal static class UpdateChecks
{
    internal static void CheckHorrorUpdate(string temp,string dir)
    {
        var bytes=File.ReadAllBytes(Path.Combine(dir,"catalog-v1.json"));
        var verified=VerifyModern(bytes,"wpf","beta");
        var choice=verified.Latest("1.6.2-beta.1")!;
        Checks.Assert(choice.Item.Version=="1.6.6-beta.6","signed beta upgrade selected");
        var release=new Release(choice.Channel,choice.Item.Version,choice.Item.Sha256,"");
        var input=Path.Combine(temp,"in");
        Extract(Path.Combine(dir,release.FileName),input,release);
        var root=Path.Combine(temp,"install");
        Directory.CreateDirectory(Path.Combine(root,"licenses"));
        foreach(var name in Files) File.WriteAllText(Path.Combine(root,name),"old");
        var profile=Path.Combine(root,"Data","profile.json");
        Directory.CreateDirectory(Path.GetDirectoryName(profile)!);
        File.WriteAllText(profile,"original");
        ReplaceFiles(root,Path.Combine(temp,"stage"),input);
        Checks.Assert(File.ReadAllText(profile)=="original" &&
            new FileInfo(Path.Combine(root,"DesktopWidget.exe")).Length>1000000,"signed archive installs and preserves profile");
    }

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
