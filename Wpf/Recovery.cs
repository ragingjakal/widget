using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DesktopWidget;

internal static partial class WidgetUpdate
{
    internal static bool IsRollback(string version) =>
        version is "1.6.2" or "1.6.2-beta.1" or "1.6.6-beta.6" &&
        Parse(version).CompareTo(Parse(VersionText))<0;
    internal static bool CanInstall(string version) => Upgrade(VersionText,version) || IsRollback(version);
    sealed record Candidate(int Pid,long Start);
    sealed record Approval(string Version,string Hash);
    sealed record Recovery(string Folder,Dictionary<string,string> Hashes);

    static string Instance(string root) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(root).ToUpperInvariant())));
    internal static string ProfilePath(string root,bool portable) => portable ? Path.Combine(root,"Data") :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DesktopWidget.Wpf.Next",Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar).ToUpperInvariant())))[..16]);
    static string Vault(string root,bool portable) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopWidget.Backups",Instance(root)[..24]+(portable?"-portable":"-local"));
    static string Marker(string root,bool portable) => Path.Combine(Vault(root,portable),"pending.bin");
    const string StartupKey=@"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    static string RescueName(string root,bool portable) => "DesktopWidgetRecovery"+Instance(root)[..16]+portable;
    static void FinishSnapshot(string root,bool portable)
    {
        File.Delete(Marker(root,portable));
        try
        {
            using var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(StartupKey,true);
            key?.DeleteValue(RescueName(root,portable),false);
        }
        catch (Exception) { } // stale rescue exits when it finds no journal
    }

    static IEnumerable<string> DataFiles(string folder)
    {
        if (!Directory.Exists(folder)) yield break;
        if ((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0 && Directory.ResolveLinkTarget(folder,false)!=null) throw new IOException("Linked profile folder");
        foreach (var item in Directory.EnumerateFileSystemEntries(folder))
        {
            var flags=File.GetAttributes(item);
            if ((flags&FileAttributes.ReparsePoint)!=0 && File.ResolveLinkTarget(item,false)!=null)
                throw new IOException("Linked profile entry");
            if ((flags&FileAttributes.Directory)!=0)
            {
                foreach (var path in DataFiles(item)) yield return path;
            }
            else if (Path.GetFileName(item)!="profile.lock") yield return item;
        }
    }

    static string SaveSnapshot(string root,bool portable)
    {
        var vault=Vault(root,portable);
        var marker=Marker(root,portable);
        if (File.Exists(marker)) throw new IOException("Pending recovery");
        string folder=Path.Combine(vault,Guid.NewGuid().ToString("N"));
        var profile=ProfilePath(root,portable);
        var storage=new Storage(profile);
        storage.Load(); // finish pending profile transactions and reject unknown schemas
        var hashes=new Dictionary<string,string>();
        void Copy(string source,string relative)
        {
            var path=Path.Combine(folder,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var input=File.OpenRead(source))
            using (var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(true);
            }
            hashes[relative]=Hash(source);
            CheckHash(path,hashes[relative]);
        }
        foreach (var name in Files) Copy(Path.Combine(root,name),Path.Combine("app",name));
        using (File.Open(Path.Combine(profile,"profile.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
            foreach (var file in DataFiles(profile)) Copy(file,Path.Combine("data",Path.GetRelativePath(profile,file)));
        var record=Protect(new Recovery(folder,hashes),vault);
        AtomicWrite(Path.Combine(folder,"manifest.bin"),record);
        var rescue=Path.Combine(folder,"app","DesktopWidget.exe");
        AtomicWrite(Path.Combine(folder,"origin.bin"),Protect(root,folder));
        string command=$"\"{rescue}\" --recover-profile --from-snapshot"+(portable?" --portable":"");
        if(command.Length>260) throw new IOException("Слишком длинный путь к резервной копии.");
        using var key=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(StartupKey);
        key.SetValue(RescueName(root,portable),command);
        key.Flush();
        AtomicWrite(marker,record);
        return folder;
    }

    static void RestoreSnapshot(string root,bool portable,string folder)
    {
        var record=Unprotect<Recovery>(File.ReadAllBytes(Marker(root,portable)),Vault(root,portable));
        if (record.Folder!=folder) throw new InvalidDataException("Recovery mismatch");
        foreach (var pair in record.Hashes) CheckHash(Path.Combine(folder,pair.Key),pair.Value);
        var candidate=Path.Combine(folder,"candidate.bin");
        if(File.Exists(candidate))
        {
            var launched=Unprotect<Candidate>(File.ReadAllBytes(candidate),folder);
            try
            {
                using var process=Process.GetProcessById(launched.Pid);
                if (process.StartTime.ToUniversalTime().Ticks==launched.Start &&
                    string.Equals(process.MainModule?.FileName,Path.Combine(root,"DesktopWidget.exe"),StringComparison.OrdinalIgnoreCase))
                {
                    process.Kill();
                    process.WaitForExit();
                }
            }
            catch(ArgumentException) { }
            catch(InvalidOperationException) { }
        }
        else if(File.Exists(Path.Combine(folder,"launch.bin")))
        {
            // The updater may have exited after CreateProcess but before recording its PID.
            var start=Unprotect<Candidate>(File.ReadAllBytes(Path.Combine(folder,"launch.bin")),folder);
            foreach(var process in Process.GetProcessesByName("DesktopWidget"))
            {
                using(process)
                try
                {
                    long ticks=process.StartTime.ToUniversalTime().Ticks;
                    if(ticks>=start.Start && ticks-start.Start<TimeSpan.TicksPerSecond*5 &&
                        string.Equals(process.MainModule?.FileName,Path.Combine(root,"DesktopWidget.exe"),StringComparison.OrdinalIgnoreCase))
                    {
                        process.Kill();
                        process.WaitForExit();
                    }
                }
                catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        WaitForExit(Path.Combine(root,"DesktopWidget.exe"));
        var data=ProfilePath(root,portable);
        using var guard=File.Open(Path.Combine(data,"profile.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        foreach (var file in DataFiles(data).ToArray())
        {
            var key=Path.Combine("data",Path.GetRelativePath(data,file));
            if (record.Hashes.ContainsKey(key)) continue;
            var extra=Path.Combine(folder,"changed",Guid.NewGuid().ToString("N"),key);
            Directory.CreateDirectory(Path.GetDirectoryName(extra)!);
            File.Copy(file,extra);
            File.Delete(file);
        }
        foreach (var (key,digest) in record.Hashes)
        {
            string target=Path.Combine(key.StartsWith("app\\",StringComparison.Ordinal) ? root : data,key[ (key.IndexOf('\\')+1).. ]);
            if (File.Exists(target) && Hash(target)==digest) continue;
            Storage.Atomic(target,File.ReadAllBytes(Path.Combine(folder,key)));
            CheckHash(target,digest);
        }
        FinishSnapshot(root,portable);
    }

    internal static bool Pending(string root,bool portable)
    {
        root=Path.TrimEndingDirectorySeparator(root);
        using var gate=new Mutex(false,@"Local\DesktopWidget.Update."+Instance(root));
        try { if(!gate.WaitOne(0)) return true; } catch(AbandonedMutexException) { }
        try
        {
            if (!File.Exists(Marker(root,portable))) return false;
            var record=Unprotect<Recovery>(File.ReadAllBytes(Marker(root,portable)),Vault(root,portable));
            string backup=Path.Combine(record.Folder,"app");
            CheckHash(Path.Combine(backup,"DesktopWidget.exe"),record.Hashes[Path.Combine("app","DesktopWidget.exe")]);
            using var rescue=StartWidget(backup,portable,"--recover-profile",root);
            return true;
        }
        finally { gate.ReleaseMutex(); }
    }

    internal static bool Recover(string[] args)
    {
        if (args.Length<2 || args[0]!="--recover-profile") return false;
        var backup=Directory.GetParent(Root)!.FullName;
        string root=args[1]=="--from-snapshot" ?
            Unprotect<string>(File.ReadAllBytes(Path.Combine(backup,"origin.bin")),backup) : Path.GetFullPath(args[1]);
        bool portable=args.Contains("--portable");
        using var gate=new Mutex(false,@"Local\DesktopWidget.Update."+Instance(root));
        try { if(!gate.WaitOne(TimeSpan.FromMinutes(6))) return true; } catch(AbandonedMutexException) { }
        try
        {
            if (!File.Exists(Marker(root,portable))) return true;
            var record=Unprotect<Recovery>(File.ReadAllBytes(Marker(root,portable)),Vault(root,portable));
            if (Path.Combine(record.Folder,"app")!=Root) return true;
            RestoreSnapshot(root,portable,record.Folder);
            using var app=StartWidget(root,portable,"--update-ready",Guid.NewGuid().ToString("N"));
        }
        catch(Exception ex) { MessageBox.Show(ex.Message,"Desktop Widget • Восстановление"); }
        finally { gate.ReleaseMutex(); }
        return true;
    }
}
