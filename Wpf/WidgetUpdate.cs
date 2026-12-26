using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DesktopWidget;

internal static class WidgetUpdate
{
    internal static readonly string VersionText=Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
    internal static bool Beta=>VersionText.Contains("-e.");
    internal static string Label=>VersionText.Replace(".0-e.",".e");
    internal record Release(string Channel,string Version,string Sha256,string Signature)
    {
        public string FileName=>"DesktopWidget-"+Version.Replace(".0-e.",".e")+"-win-x64.zip";
    }
    const int MaxZip=160*1024*1024;
    internal static readonly string Root=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    static readonly HttpClient Client=new(new HttpClientHandler {AllowAutoRedirect=false,UseCookies=false})
        { Timeout=TimeSpan.FromMinutes(4) };
    internal static readonly string[] Files=["catalog.json","dota-meta.json","dota-meta.schema.json",
        "dota-meta.example.json","DOTA_META_PROMPT.md","CHANGES.txt","START.txt",
        "licenses/Inter-OFL.txt","licenses/dotnet.txt","licenses/windowsdesktop.txt",
        "licenses/third-party-notices.txt","DesktopWidget.exe"];
    internal static string Backup(string root)=>Path.Combine(root,".widget-previous");
    internal static bool CanRollback=>File.Exists(Path.Combine(Backup(Root),"hashes.json"));

    static (Version core,int exp) Parse(string v)
    {
        if(!Regex.IsMatch(v,@"\A\d{1,5}\.\d{1,5}\.(?:\d{1,5}|0-e\.[1-9]\d{0,4})\z"))
            throw new InvalidDataException("Неверная версия");
        var parts=v.Split("-e.");
        return (new Version(parts[0]),parts.Length==1?int.MaxValue:int.Parse(parts[1]));
    }
    internal static bool Available(Release r)
    {
        var next=Parse(r.Version);
        var now=Parse(VersionText);
        return next.core>now.core || (next.core==now.core && (Beta!=(r.Channel=="beta") || next.exp>now.exp));
    }

    internal static Release Verify(byte[] manifest,string channel)
    {
        var r=JsonSerializer.Deserialize<Release>(manifest,new JsonSerializerOptions{AllowDuplicateProperties=false})
            ??throw new InvalidDataException("Пустой манифест");
        Parse(r.Version);
        if(channel is not ("stable" or "beta") || r.Channel!=channel ||
            r.Version.Contains("-e.")!=(channel=="beta") || !Regex.IsMatch(r.Sha256,@"\A[A-F0-9]{64}\z"))
            throw new InvalidDataException("Неверный канал или хеш");
        using var rsa=RSA.Create();
        using var key=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("publisher.pem")!);
        rsa.ImportFromPem(key.ReadToEnd());
        var message=Encoding.UTF8.GetBytes($"DesktopWidget|win-x64|{channel}|{r.Version}|{r.Sha256}");
        if(!rsa.VerifyData(message,Convert.FromBase64String(r.Signature),HashAlgorithmName.SHA256,RSASignaturePadding.Pss))
            throw new InvalidDataException("Подпись издателя не подтверждена");
        return r;
    }
    static async Task Get(string channel,string file,Stream target,int limit,CancellationToken cancel)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(limit==MaxZip?240:15));
        var token=timeout.Token;
        var url=new Uri($"https://github.com/ragingjakal/widget/releases/download/widget-{channel}/{file}");
        for(int i=0;i<4;i++)
        {
            using var response=await Client.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,token);
            if((int)response.StatusCode is 301 or 302 or 307 or 308 && response.Headers.Location is {} redirect)
            {
                url=new Uri(url,redirect);
                if(url.Scheme!="https" || !url.IsDefaultPort || url.Host is not
                    ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new InvalidDataException("Неизвестный адрес загрузки");
                continue;
            }
            if(response.StatusCode==System.Net.HttpStatusCode.NotFound) throw new IOException("Канал пока не опубликован (404)");
            response.EnsureSuccessStatusCode();
            using var source=await response.Content.ReadAsStreamAsync(token);
            byte[] buffer=new byte[65536];
            int read;
            while((read=await source.ReadAsync(buffer,token))>0)
            {
                if((limit-=read)<0) throw new InvalidDataException("Слишком большой файл");
                await target.WriteAsync(buffer.AsMemory(0,read),token);
            }
            return;
        }
        throw new IOException("Слишком много перенаправлений");
    }
    internal static async Task<Release> Check(string channel,CancellationToken token)
    {
        using var data=new MemoryStream();
        await Get(channel,"channel.json",data,8192,token);
        return Verify(data.ToArray(),channel);
    }
    internal static async Task Stage(Release? release,CancellationToken token)
    {
        var dir=Directory.CreateDirectory(Path.Combine(Root,".widget-stage-"+Guid.NewGuid().ToString("N"))).FullName;
        if(release!=null)
        {
            string zip=Path.Combine(dir,"package.zip");
            using(var output=File.Create(zip)) await Get(release.Channel,release.FileName,output,MaxZip,token);
            await Task.Run(()=>CheckHash(zip,release.Sha256),token);
            File.WriteAllBytes(Path.Combine(dir,"channel.json"),JsonSerializer.SerializeToUtf8Bytes(release));
        }
        else ValidateBackup(Backup(Root));
        token.ThrowIfCancellationRequested();
        string helper=Path.Combine(dir,"DesktopWidget.exe");
        File.Copy(Environment.ProcessPath!,helper);
        var start=new ProcessStartInfo(helper){UseShellExecute=false};
        start.ArgumentList.Add(release?.Channel??"rollback");
        start.ArgumentList.Add("--apply");
        if(Environment.GetCommandLineArgs().Contains("--portable")) start.ArgumentList.Add("--portable");
        if(Process.Start(start)==null) throw new IOException("Не удалось запустить обновление");
    }
    static string Hash(string path)
    {
        using var f=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f));
    }
    static void CheckHash(string path,string expected)
    {
        if(Hash(path)!=expected) throw new InvalidDataException("Контрольная сумма не совпадает");
    }
    static void ValidateBackup(string dir)
    {
        var hashes=JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(Path.Combine(dir,"hashes.json")))!;
        for(int i=0;i<Files.Length;i++) CheckHash(Path.Combine(dir,Files[i]),hashes[i]);
    }
    internal static void Extract(string zip,string dir,Release release)
    {
        using var input=File.OpenRead(zip);
        if(Convert.ToHexString(SHA256.HashData(input))!=release.Sha256)
            throw new InvalidDataException("Контрольная сумма не совпадает");
        input.Position=0;
        using var archive=new ZipArchive(input,ZipArchiveMode.Read);
        if(archive.Entries.Count!=Files.Length || archive.Entries.Sum(e=>e.Length)>400L*1024*1024)
            throw new InvalidDataException("Неверный состав ZIP");
        Directory.CreateDirectory(Path.Combine(dir,"licenses"));
        foreach(string name in Files)
        {
            var entry=archive.GetEntry(name)??throw new InvalidDataException("Нет "+name);
            entry.ExtractToFile(Path.Combine(dir,name));
        }
        if(FileVersionInfo.GetVersionInfo(Path.Combine(dir,"DesktopWidget.exe")).ProductVersion?.Split('+')[0]!=release.Version)
            throw new InvalidDataException("Версия EXE не совпадает с манифестом");
    }
    internal static void ReplaceFiles(string root,string stage,string input)
    {
        string saved=Path.Combine(stage,"saved");
        Directory.CreateDirectory(Path.Combine(saved,"licenses"));
        foreach(string name in Files) File.Copy(Path.Combine(root,name),Path.Combine(saved,name));
        File.WriteAllBytes(Path.Combine(saved,"hashes.json"),JsonSerializer.SerializeToUtf8Bytes(
            Files.Select(n=>Hash(Path.Combine(saved,n))).ToArray()));
        ValidateBackup(saved);
        string previous=Backup(root);
        int applied=0;
        try
        {
            foreach(string name in Files)
            {
                string dest=Path.Combine(root,name);
                string temp=Path.Combine(stage,"replace.tmp");
                File.Copy(Path.Combine(input,name),temp);
                File.Move(temp,dest,true);
                applied++;
            }
            if(Directory.Exists(previous)) Directory.Move(previous,Path.Combine(stage,"older"));
            Directory.Move(saved,previous);
        }
        catch
        {
            foreach(string name in Files.Take(applied)) File.Copy(Path.Combine(saved,name),Path.Combine(root,name),true);
            throw;
        }
    }
    internal static bool Helper(string[] args)
    {
        if(args.Length<2 || args[1]!="--apply" || args[0] is not ("stable" or "beta" or "rollback") ||
            !Regex.IsMatch(Path.GetFileName(Root),@"^\.widget-stage-[a-f0-9]{32}$")) return false;
        string parent=Directory.GetParent(Root)!.FullName;
        string exe=Path.Combine(parent,"DesktopWidget.exe");
        try
        {
            CheckHash(exe,Hash(Environment.ProcessPath!));
            for(int i=0;;i++)
            {
                try
                {
                    using var exclusive=File.Open(exe,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
                    break;
                }
                catch(IOException) when(i<150) { Thread.Sleep(200); }
            }
            string input=Backup(parent);
            if(args[0]=="rollback") ValidateBackup(input);
            else
            {
                var release=Verify(File.ReadAllBytes(Path.Combine(Root,"channel.json")),args[0]);
                if(!Available(release)) throw new InvalidDataException("Версия устарела");
                input=Path.Combine(Root,"new");
                Extract(Path.Combine(Root,"package.zip"),input,release);
            }
            ReplaceFiles(parent,Root,input);
        }
        catch(Exception e)
        {
            MessageBox.Show(e.Message,"Desktop Widget • обновление не выполнено");
            return true;
        }
        Process.Start(new ProcessStartInfo(exe,args.Contains("--portable")?"--portable":""){WorkingDirectory=parent,UseShellExecute=false});
        try
        {
            File.Delete(Path.Combine(Root,"package.zip"));
            foreach(var file in Files)
            {
                File.Delete(Path.Combine(Root,"older",file));
                File.Delete(Path.Combine(Root,"new",file));
            }
        }
        catch(IOException) { /* Staging leftovers are never loaded on startup. */ }
        return true;
    }
}
