using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DesktopWidget;

internal sealed partial class Storage
{
    // Only fields understood by the shipped e2 go into profile.json. New settings
    // are kept separately, so e2 can save edits without discarding them.
    static readonly HashSet<string> LegacyKeys = new((
        "clip_paused task_tools hide_clips snow alarm_enabled alarm_volume probe_gateway modules currencies " +
        "metrics_shown lang theme topmost view_shortcut city lat lon timer_seconds width height x y").Split(' '));
    static readonly string[] LegacyTabs = ["currency","crypto","weather","notes","tasks","system",
        "timer","network","reminders","clipboard","dota"];
    const int Limit = 32 * 1024 * 1024;
    internal string Side => Path.Combine(Folder,"profile.v2.json");
    internal string Journal => Path.Combine(Folder,"profile.pending");
    string? loaded, loadedSide;
    internal bool FirstRun => !File.Exists(StatePath) && !File.Exists(Side) && !File.Exists(Journal);
    internal Action? AfterLegacyWrite { get; set; }
    sealed record Extra(int Schema, JsonObject Fields, string[] Modules, string Theme);
    sealed record Transaction(string Previous, string PreviousSide, byte[] Legacy, byte[] Next, string Digest);
    static string Hash(byte[]? bytes) => bytes == null ? "-" : Convert.ToHexString(SHA256.HashData(bytes));
    static byte[]? Read(string path, int max = Limit)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > max) throw new InvalidDataException("Profile exceeds the size limit.");
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
    }

    internal static void Atomic(string path, byte[] data, bool backup = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                stream.Write(data);
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(tmp,path,backup ? path+".bak" : null);
            else File.Move(tmp,path);
        }
        finally { File.Delete(tmp); }
    }

    static string[] LegacyOrder(string[] modules)
    {
        var ids = modules.Intersect(LegacyTabs).ToArray();
        return ids.Length == 0 ? ["notes"] : ids;
    }
    static string LegacyTheme(string theme) => theme is "light" or "navy" or "glass" or "amoled" ? theme : "dark";
    static Profile Decode(byte[] legacy, byte[]? extra)
    {
        var p = JsonSerializer.Deserialize<Profile>(legacy, Options) ?? throw new InvalidDataException();
        if (p.Settings?.Modules == null || p.Notes == null || p.Tasks == null || p.Reminders == null ||
            p.Tasks.Any(t=>t?.Text == null) || p.Reminders.Any(r=>r?.Text == null))
            throw new InvalidDataException("Invalid profile.");
        if (extra != null)
        {
            var ext = JsonSerializer.Deserialize<Extra>(extra,Options);
            if (ext is not {Schema:2, Fields:not null, Modules:not null, Theme:not null} ||
                ext.Fields.Any(f=>LegacyKeys.Contains(f.Key)) || ext.Modules.Any(string.IsNullOrEmpty))
                throw new InvalidDataException("Invalid or incompatible profile.v2.json.");
            // The former module picker stored its active selection separately.
            // Read only that selection. Never carry names, ordering or inactive layouts forward.
            var selected=ext.Modules;
            if(ext.Fields["layouts"] is JsonArray layouts)
            {
                string id=ext.Fields["layout_id"]?.GetValue<string>() ?? "default";
                var active=layouts.OfType<JsonObject>().FirstOrDefault(x=>x["id"]?.GetValue<string>()==id);
                if(active?["visible"] is JsonArray visible &&
                    visible.Deserialize<string[]>(Options) is {Length:>0} saved && saved.Intersect(Preferences.Tabs).Any())
                    selected=saved;
            }
            var obj = JsonSerializer.SerializeToNode(p.Settings,Options)!.AsObject();
            foreach (var field in ext.Fields)
                if(field.Key is not ("layouts" or "layout_id")) obj[field.Key] = field.Value?.DeepClone();
            p.Settings = obj.Deserialize<Preferences>(Options)!;
            // e2 writes only its own tabs. Retain any later edits to that projection.
            p.Settings.Modules=p.Settings.Modules.SequenceEqual(LegacyOrder(ext.Modules))
                ? selected
                : p.Settings.Modules.Intersect(LegacyTabs).Union(selected.Except(LegacyTabs)).ToArray();
            if (p.Settings.Theme == LegacyTheme(ext.Theme)) p.Settings.Theme = ext.Theme;
        }
        p.Settings.Normalize();
        return p;
    }

    FileStream Lock()
    {
        Directory.CreateDirectory(Folder);
        return new FileStream(Path.Combine(Folder,"profile.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }

    public Profile Load()
    {
        using var guard = Lock();
        loaded = loadedSide = null;
        if (Read(Journal,Limit*3) is byte[] pending)
        {
            var tx = JsonSerializer.Deserialize<Transaction>(pending,Options) ?? throw new InvalidDataException();
            if (tx.Legacy == null || tx.Next == null || tx.Legacy.Length>Limit || tx.Next.Length>Limit ||
                tx.Digest != Hash(tx.Legacy)+Hash(tx.Next)) throw new InvalidDataException("Invalid profile transaction.");
            Decode(tx.Legacy, tx.Next);
            Apply(tx);
        }
        var old = Read(StatePath);
        var side = Read(Side);
        if (old == null && side != null) throw new InvalidDataException("Missing profile.json.");
        var result = old == null ? new Profile() : Decode(old,side);
        if (old == null) result.Settings.Normalize();
        loaded = Hash(old);
        loadedSide = Hash(side);
        var savedModules=Path.Combine(Folder,"modules-170.json");
        if (Read(savedModules,4096) is {} saved)
        {
            var tabs=JsonSerializer.Deserialize<string[]>(saved) ?? [];
            var extra=tabs.Intersect(new[]{"paint","fortnite"}).ToArray();
            if(tabs.Length>0 && extra.Length==tabs.Length && result.Settings.Modules.SequenceEqual(new[]{"currency"}))
                result.Settings.Modules=extra;
            else result.Settings.Modules=result.Settings.Modules.Union(extra).ToArray();
            result.Settings.Normalize();
        }
        return result;
    }

    void Apply(Transaction tx)
    {
        var current = Hash(Read(StatePath));
        var side = Hash(Read(Side));
        if ((current != tx.Previous && current != Hash(tx.Legacy)) ||
            (side != tx.PreviousSide && side != Hash(tx.Next)))
            throw new IOException("Profile changed during recovery. Both versions have been retained.");
        if (current != Hash(tx.Legacy)) Atomic(StatePath, tx.Legacy, true);
        AfterLegacyWrite?.Invoke();
        if (side != Hash(tx.Next)) Atomic(Side, tx.Next,true);
        File.Delete(Journal);
        loaded = Hash(tx.Legacy);
        loadedSide = Hash(tx.Next);
    }

    public void Save(Profile data)
    {
        using var guard = Lock();
        var old = Read(StatePath);
        var side = Read(Side);
        if (File.Exists(Journal) || (loaded ?? "-") != Hash(old) || (loadedSide ?? "-") != Hash(side))
            throw new IOException("Profile changed on disk. Reopen to avoid losing edits.");
        var tree = JsonSerializer.SerializeToNode(data,Options)!.AsObject();
        var settings = tree["settings"]!.AsObject();
        var fields = new JsonObject();
        foreach (var key in settings.Select(f=>f.Key).Except(LegacyKeys).ToArray())
        {
            settings.Remove(key,out var value);
            fields[key] = value;
        }
        settings["modules"] = JsonSerializer.SerializeToNode(LegacyOrder(data.Settings.Modules));
        settings["theme"] = LegacyTheme(data.Settings.Theme);
        var legacy = JsonSerializer.SerializeToUtf8Bytes(tree,Options);
        var next = JsonSerializer.SerializeToUtf8Bytes(new Extra(2,fields,data.Settings.Modules,data.Settings.Theme),Options);
        if (legacy.Length>Limit || next.Length>Limit) throw new IOException("Profile exceeds the size limit.");
        if (loaded == Hash(legacy) && loadedSide == Hash(next))
        {
            File.Delete(Path.Combine(Folder,"modules-170.json"));
            return;
        }
        Decode(legacy,next);
        if (old != null && side == null)
        {
            var snapshot = Path.Combine(Folder,"profile.before-v2."+Hash(old)+".json");
            if (!File.Exists(snapshot)) Atomic(snapshot,old);
            if (Hash(Read(snapshot)) != Hash(old)) throw new IOException("Invalid migration snapshot.");
        }
        var tx = new Transaction(Hash(old),Hash(side),legacy,next,Hash(legacy)+Hash(next));
        Atomic(Journal,JsonSerializer.SerializeToUtf8Bytes(tx,Options));
        Apply(tx);
        File.Delete(Path.Combine(Folder,"modules-170.json"));
    }
}
