using System.IO;
using System.Text.Json;
using System.Text;
using static DesktopWidget.WidgetUpdate;

namespace DesktopWidget;

internal static class UpdateChecks
{
    internal static void VerifyRelease(string temp,string dir)
    {
        using var key=System.Security.Cryptography.RSA.Create();
        using var reader=new StreamReader(typeof(Checks).Assembly.GetManifestResourceStream("publisher.pem")!);
        key.ImportFromPem(reader.ReadToEnd());
        var bytes=File.ReadAllBytes(Path.Combine(dir,"catalog-v1.json"));
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var catalog=Validate(bytes,"wpf","beta",now,key);
        var latest=new Verified(catalog,bytes).Latest("1.6.6-beta.6")!;
        Checks.Assert(latest.Item.Version=="1.7.0-beta.1","signed upgrade");
        var bad=Read<Envelope>(bytes);
        var broken=Convert.FromBase64String(bad.Signature);
        broken[0]^=1;
        try
        {
            Validate(JsonSerializer.SerializeToUtf8Bytes(bad with {Signature=Convert.ToBase64String(broken)}),"wpf","beta",now,key);
            throw new Exception("Invalid signature accepted");
        }
        catch(InvalidDataException) { Checks.Assert(true,"bad signature refused"); }
        var release=new Release("beta",latest.Item.Version,latest.Item.Sha256,"");
        string input=Path.Combine(temp,"input");
        Extract(Path.Combine(dir,release.FileName),input,release);
        var root=Path.Combine(temp,"install");
        Directory.CreateDirectory(Path.Combine(root,"licenses"));
        foreach(var file in Files) File.WriteAllText(Path.Combine(root,file),"old");
        ReplaceFiles(root,Path.Combine(temp,"stage"),input);
        Checks.Assert(Files.All(f=>File.Exists(Path.Combine(root,f))),"installation");
        Checks.Assert(Files.All(f=>File.ReadAllText(Path.Combine(Backup(root),f))=="old"),"backup");
        Checks.Assert(ShopFeed.Score("Beggin'","beggin'")==0 && ShopFeed.Score("Beggin'","BEGGLN")<99 &&
            ShopFeed.Score("Космонавт","космонафт")<99 && ShopFeed.Score("Космонавт","abcd")==99,"shop search");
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
