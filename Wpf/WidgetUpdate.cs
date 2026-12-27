using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DesktopWidget;

internal static partial class WidgetUpdate
{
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

    // e2 channel.json can only advance to a newer legacy binary (including the bridge).
    internal static bool Available(Release r) => Parse(VersionText).Major < 2 &&
        Parse(r.Version).Channel == r.Channel && Parse(r.Version).CompareTo(Parse(VersionText)) > 0;

    internal static async Task<Verified> FetchCatalog(string generation, string channel, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var data = new MemoryStream();
        await Get(Route(generation,channel), "catalog-v1.json", data, CatalogLimit, token);
        return await Task.Run(() => VerifyModern(data.ToArray(), generation, channel), token);
    }

    internal static Verified CachedCatalog(string generation, string channel)
    {
        Route(generation, channel);
        var path = Path.Combine(StateDirectory, $"DesktopWidget-{generation}-{channel}.json");
        if (new FileInfo(path).Length > CatalogLimit) throw new InvalidDataException("Catalog too large");
        return VerifyModern(File.ReadAllBytes(path), generation, channel);
    }

    static async Task Get(string tag,string file,Stream target,int limit,CancellationToken cancel)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(limit==MaxZip?240:15));
        var token=timeout.Token;
        var url=new Uri($"{Releases}{tag}/{file}");
        for(int i=0;i<4;i++)
        {
            using var response=await Client.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,token);
            if((int)response.StatusCode is 301 or 302 or 307 or 308 && response.Headers.Location is {} redirect)
            {
                url=new Uri(url,redirect);
                if(url.Scheme!="https" || !url.IsDefaultPort || url.UserInfo.Length!=0 || url.Host is not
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
    static Entry SelectPackage(byte[] bytes,string channel,string version)
    {
        var catalog=VerifyModern(bytes,"wpf",channel);
        return catalog.Choices.SingleOrDefault(x=>x.Item.Kind=="modern" &&
            x.Item.Version==version && CanInstall(version))?.Item
            ?? throw new InvalidDataException("Пакет недоступен для этой версии");
    }

    internal static async Task Stage(Choice choice,CancellationToken token)
    {
        if(Files.Any(file=>!File.Exists(Path.Combine(Root,file))))
            throw new InvalidDataException("Нужен полный комплект Widget. Установка не начата.");
        var item=await Task.Run(()=>SelectPackage(choice.Source.Bytes,choice.Channel,choice.Item.Version),token);
        var dir=Directory.CreateDirectory(Path.Combine(Root,".widget-stage-"+Guid.NewGuid().ToString("N"))).FullName;
        string zip=Path.Combine(dir,"package.zip");
        try
        {
            using(var output=File.Create(zip))
                await Get(Route("wpf",choice.Channel),PackageName("wpf",item.Version),output,MaxZip,token);
            await Task.Run(()=>{
                CheckHash(zip,item.Sha256);
                File.WriteAllBytes(Path.Combine(dir,"catalog-v1.json"),choice.Source.Bytes);
                File.WriteAllText(Path.Combine(dir,"target.txt"),item.Version);
                if (IsRollback(item.Version))
                    AtomicWrite(Path.Combine(dir,"rollback.bin"),Protect(new Approval(item.Version,item.Sha256),dir));
                File.Copy(Environment.ProcessPath!,Path.Combine(dir,"DesktopWidget.exe"));
            },token);
            token.ThrowIfCancellationRequested();
            using var child=StartWidget(dir,Environment.GetCommandLineArgs().Contains("--portable"),choice.Channel,"--apply");
        }
        catch
        {
            File.Delete(zip);
            throw;
        }
    }

    static Process StartWidget(string directory,bool portable,params string[] args)
    {
        var start=new ProcessStartInfo(Path.Combine(directory,"DesktopWidget.exe")){UseShellExecute=false,WorkingDirectory=directory};
        foreach(var arg in args) start.ArgumentList.Add(arg);
        if(portable) start.ArgumentList.Add("--portable");
        return Process.Start(start)??throw new IOException("Не удалось запустить виджет");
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
    static void WaitForExit(string exe)
    {
        for(int i=0;;i++)
        {
            try
            {
                using var exclusive=File.Open(exe,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
                return;
            }
            catch(IOException) when(i<150) { Thread.Sleep(200); }
        }
    }

    static bool LaunchChecked(string parent,bool portable,string folder)
    {
        string id=Guid.NewGuid().ToString("N");
        using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\DesktopWidget.Ready."+id);
        AtomicWrite(Path.Combine(folder,"launch.bin"),Protect(new Candidate(0,DateTime.UtcNow.Ticks),folder));
        using var app=StartWidget(parent,portable,"--update-ready",id);
        try
        {
            AtomicWrite(Path.Combine(folder,"candidate.bin"),Protect(new Candidate(app.Id,app.StartTime.ToUniversalTime().Ticks),folder));
        }
        catch
        {
            if (!app.HasExited) { app.Kill(); app.WaitForExit(); }
            throw;
        }
        for(int i=0;i<300 && !app.HasExited;i++)
            if(ready.WaitOne(150)) return !app.WaitForExit(1200);
        if(!app.HasExited) { app.Kill(); app.WaitForExit(); }
        return false;
    }

    internal static bool Helper(string[] args)
    {
        if(args.Length<2 || args[1]!="--apply" || args[0] is not ("stable" or "beta") ||
            !Regex.IsMatch(Path.GetFileName(Root),@"\A\.widget-stage-[a-f0-9]{32}\z")) return false;
        string parent=Directory.GetParent(Root)!.FullName;
        string exe=Path.Combine(parent,"DesktopWidget.exe");
        string? snapshot=null;
        bool portable=args.Contains("--portable");
        using var gate=new Mutex(false,@"Local\DesktopWidget.Update."+Convert.ToHexString(
            SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(parent.ToUpperInvariant()))));
        try { if(!gate.WaitOne(0)) return true; } catch(AbandonedMutexException) { }
        try
        {
            CheckHash(exe,Hash(Environment.ProcessPath!));
            WaitForExit(exe);
            string manifest=Path.Combine(Root,"catalog-v1.json");
            if(new FileInfo(manifest).Length>CatalogLimit) throw new InvalidDataException("Catalog too large");
            var bytes=File.ReadAllBytes(manifest);
            string target=Path.Combine(Root,"target.txt");
            if(File.Exists(target) && new FileInfo(target).Length>128)
                throw new InvalidDataException("Invalid target");
            var version=File.Exists(target) ? File.ReadAllText(target) :
                VerifyModern(bytes,"wpf",args[0]).Latest(VersionText)?.Item.Version ?? "";
            var item=SelectPackage(bytes,args[0],version);
            string input=Path.Combine(Root,"new");
            Extract(Path.Combine(Root,"package.zip"),input,new Release(args[0],item.Version,item.Sha256,""));
            CheckHash(exe,Hash(Environment.ProcessPath!));
            if (IsRollback(version))
            {
                // Older clients must accept the same hero IDs and bundled validation rules.
                foreach(string name in new[]{"catalog.json","dota-meta.schema.json"})
                {
                    var current=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(parent,name)));
                    var candidate=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(input,name)));
                    if(!JsonElement.DeepEquals(current,candidate)) throw new InvalidDataException("Incompatible Dota schema");
                }
                var approval=Unprotect<Approval>(File.ReadAllBytes(Path.Combine(Root,"rollback.bin")),Root);
                if (approval!=new Approval(version,item.Sha256)) throw new InvalidDataException("Rollback approval mismatch");
            }
            snapshot=SaveSnapshot(parent,portable);
            using var watchdog=StartWidget(Path.Combine(snapshot,"app"),portable,"--recover-profile",parent);
            ReplaceFiles(parent,Root,input);

            if (IsRollback(version))
            {
                var store=new Storage(ProfilePath(parent,portable));
                var modules=store.Load().Settings.Modules;
                Storage.Atomic(Path.Combine(store.Folder,"modules-170.json"),JsonSerializer.SerializeToUtf8Bytes(
                    modules));
                Storage.Atomic(Path.Combine(store.Folder,"channel.txt"),System.Text.Encoding.UTF8.GetBytes(args[0]));
            }
            if(!LaunchChecked(parent,portable,snapshot)) throw new IOException("Не подтверждён запуск новой версии");
            FinishSnapshot(parent,portable);
            try { File.Delete(Path.Combine(parent,".widget-update-failed")); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        }
        catch(Exception ex)
        {
            try
            {
                try { AtomicWrite(Path.Combine(parent,".widget-update-failed"),System.Text.Encoding.UTF8.GetBytes(ex.Message)); }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
                if(snapshot!=null) RestoreSnapshot(parent,portable,snapshot);
                CheckHash(exe,Hash(Environment.ProcessPath!));
                using var restored=StartWidget(parent,portable,"--update-ready",Guid.NewGuid().ToString("N"));
            }
            catch(Exception failure)
            {
                MessageBox.Show(ex.Message+"\n"+failure.Message,"Desktop Widget • восстановление");
            }
        }
        finally
        {
            gate.ReleaseMutex();
            try
            {
                File.Delete(Path.Combine(Root,"package.zip"));
                foreach(var file in Files)
                {
                    File.Delete(Path.Combine(Root,"older",file));
                    File.Delete(Path.Combine(Root,"new",file));
                }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        }
        return true;
    }
}
