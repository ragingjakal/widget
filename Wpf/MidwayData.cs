using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Windows.Media.Imaging;

namespace DesktopWidget;

internal sealed class MidwayData
{
    internal record Entry(string Alias,string Asset,string Role="",string Hint="");
    internal record Pick(string Type,string Name,string Note="",string Png="");
    internal record Presets(int SchemaVersion,Dictionary<string,List<Pick>> Heroes);
    internal record Guide(string Patch,string Date,string Title,string[] Items,string[] Relics,
        string[] Souvenirs,string[] Augments,string Cogs,string Early,string Hard,string Uncertainty,
        string[] Sources,string Victory,string Report,string Id,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] Guide[]? Alternatives=null)
    {
        public IEnumerable<Guide> Variants() => (Alternatives ?? []).Prepend(this);
        public List<Pick> Picks() => Items.Select(s=>new Pick("items",s))
            .Concat(Relics.Select(s=>new Pick("relics",s)))
            .Concat(Souvenirs.Select(s=>new Pick("souvenirs",s)))
            .Concat(Augments.Select(s=>new Pick("augments",s))).ToList();
    }
    internal record Meta(int SchemaVersion,Dictionary<string,Guide> Heroes);
    internal static readonly string[] Types=["items","relics","souvenirs","augments"];
    const int MetaLimit=256*1024, PresetLimit=4*1024*1024;
    internal static string Bundled(string file)=>Path.Combine(AppContext.BaseDirectory,file);
    internal readonly string Folder;
    internal string Active=>Path.Combine(Folder,"meta.json");
    internal string Personal=>Path.Combine(Folder,"presets.json");
    internal readonly Dictionary<string,Dictionary<string,Entry>> Catalog;
    internal Meta Current {get; private set;}
    internal Presets Mine {get; private set;}=new(1,new());
    string metaWarning="",presetWarning="";
    internal string Warning=>metaWarning+presetWarning;
    readonly JsonElement schema;
    static readonly JsonSerializerOptions Options=new(){
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,WriteIndented=true,
        Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,RespectRequiredConstructorParameters=true,MaxDepth=12
    };
    public MidwayData(string folder)
    {
        Folder=Path.Combine(folder,"Midway");
        schema=Read(Bundled("dota-meta.schema.json"),MetaLimit);
        Catalog=Read(Bundled("catalog.json"),MetaLimit).Deserialize<Dictionary<string,Dictionary<string,Entry>>>(Options)!;
        foreach(var type in Types.Append("heroes"))
            if (!Catalog.TryGetValue(type,out var entries) || entries==null ||
                entries.Any(e=>e.Value?.Alias==null || e.Value.Asset==null || e.Value.Role==null ||
                    !Regex.IsMatch(e.Value.Asset,@"\A[a-z0-9_]{0,64}\z")))
                throw new InvalidDataException("catalog.json • "+type);
        Current=ReadMeta(Bundled("dota-meta.json"));
        if (!Catalog["heroes"].Keys.ToHashSet().SetEquals(Current.Heroes.Keys))
            throw new InvalidDataException("Неполный комплект героев в dota-meta.json");
        if(File.Exists(Active))
            try { Current=Complete(ReadMeta(Active)); }
            catch(Exception e) { metaWarning="Мета из комплекта. "+e.Message; }
        if(File.Exists(Personal))
            try { Mine=ReadPresets(Personal); }
            catch(Exception e) { presetWarning=" Личные сборки повреждены. Импортируйте копию. "+e.Message; PersonalBroken=true; }
    }
    internal bool PersonalBroken {get;private set;}
    static JsonElement Read(string path,int limit)
    {
        using var file=File.OpenRead(path);
        if(file.Length>limit) throw new InvalidDataException($"Файл больше {limit/1024} КиБ");
        var data=new byte[(int)file.Length];
        file.ReadExactly(data);
        return Parse(data);
    }

    static JsonElement Parse(ReadOnlySpan<byte> data)
    {
        if(data.StartsWith(Encoding.UTF8.Preamble)) data=data[3..];
        try { return JsonSerializer.Deserialize<JsonElement>(data,Options); }
        catch(JsonException e){ throw new InvalidDataException($"Ошибка JSON, строка {e.LineNumber+1}, позиция {e.BytePositionInLine+1}. "+e.Message); }
    }

    // Only the keywords used by the bundled schema. Imported documents cannot supply a schema.
    static void Check(JsonElement value,JsonElement spec,string path)
    {
        void Require(bool ok,string reason)
        {
            if(!ok) throw new InvalidDataException(path+" • "+reason);
        }
        if(spec.TryGetProperty("const",out var constant)) Require(JsonElement.DeepEquals(value,constant),"ожидалось "+constant.GetRawText());
        if(spec.TryGetProperty("enum",out var allowed))
            Require(allowed.EnumerateArray().Any(a=>JsonElement.DeepEquals(a,value)),"неизвестный ID "+value.ToString()[..Math.Min(90,value.ToString().Length)]);
        if(!spec.TryGetProperty("type",out var type)) return;
        int Limit(string key,int fallback)=>spec.TryGetProperty(key,out var n)?n.GetInt32():fallback;
        switch(type.GetString())
        {
            case "integer":
                Require(value.TryGetInt32(out _),"ожидается целое число"); break;
            case "string":
                Require(value.ValueKind==JsonValueKind.String,"ожидается строка");
                string s=value.GetString()!;
                int count=s.EnumerateRunes().Count();
                Require(count>=Limit("minLength",0) && count<=Limit("maxLength",int.MaxValue),"проверьте длину строки");
                if(spec.TryGetProperty("format",out _))
                    Require(DateOnly.TryParseExact(s,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _),"нужна дата ГГГГ-ММ-ДД");
                if(spec.TryGetProperty("pattern",out var pattern))
                    Require(Regex.IsMatch(s,pattern.GetString()!.Replace("$",@"\z"),RegexOptions.NonBacktracking),path.EndsWith(".id")?"неверный ID варианта":"нужен адрес HTTPS");
                break;
            case "array":
                Require(value.ValueKind==JsonValueKind.Array,"нужен список");
                Require(value.GetArrayLength()>=Limit("minItems",0) && value.GetArrayLength()<=Limit("maxItems",int.MaxValue),"неверное число элементов");
                var seen=new HashSet<string>();
                int i=0;
                foreach(var item in value.EnumerateArray())
                {
                    Check(item,spec.GetProperty("items"),$"{path}[{i++}]");
                    if(item.ValueKind==JsonValueKind.String) Require(seen.Add(item.GetString()!),"повтор элемента");
                }
                break;
            case "object":
                Require(value.ValueKind==JsonValueKind.Object,"ожидается объект");
                if(spec.TryGetProperty("required",out var fields))
                    foreach(var field in fields.EnumerateArray())
                        Require(value.TryGetProperty(field.GetString()!,out _),"пропущено поле "+field);
                var names=new HashSet<string>();
                foreach(var p in value.EnumerateObject())
                {
                    Require(names.Add(p.Name),"повтор ключа");
                    if(spec.TryGetProperty("propertyNames",out var keys))
                        Check(JsonSerializer.SerializeToElement(p.Name),keys,path);
                    if(!spec.TryGetProperty("properties",out var props)||!props.TryGetProperty(p.Name,out var child))
                        child=spec.GetProperty("additionalProperties");
                    Require(child.ValueKind!=JsonValueKind.False,"лишнее поле "+p.Name);
                    Check(p.Value,child,path+"."+p.Name);
                }
                Require(names.Count>=Limit("minProperties",0)&&names.Count<=Limit("maxProperties",31),"неверное число записей");
                // Only a primary guide migrated from v1 can have no item data.
                if(spec.TryGetProperty("allOf",out _) && value.GetProperty("id").GetString()!="legacy")
                    Require(value.GetProperty("items").GetArrayLength()>0,"пустой список предметов");
                if(spec.TryGetProperty("if",out _))
                    Require((value.GetProperty("victory").GetString()=="")==(value.GetProperty("report").GetString()==""),
                        "победу и ссылку на отчёт заполняйте вместе");
                break;
            default: throw new InvalidDataException("Неизвестный тип схемы");
        }
    }

    internal Meta ReadMeta(string path) => ValidateMeta(Read(path,MetaLimit));

    internal Meta ReadPastedMeta(string text)
    {
        if(Encoding.UTF8.GetByteCount(text)>MetaLimit)
            throw new InvalidDataException($"JSON больше {MetaLimit/1024} КиБ");
        return ValidateMeta(Parse(Encoding.UTF8.GetBytes(text)));
    }

    Meta ValidateMeta(JsonElement root)
    {
        if(root.ValueKind==JsonValueKind.Object && root.TryGetProperty("schemaVersion",out var version)
            && version.ValueKind==JsonValueKind.Number && version.TryGetInt32(out int v) && v==1)
        {
            // Migrate in memory. Keep the original file until a confirmed update.
            var legacy=System.Text.Json.Nodes.JsonNode.Parse(root.GetRawText())!.AsObject();
            if(legacy["heroes"] is not System.Text.Json.Nodes.JsonObject heroes)
                throw new InvalidDataException("Нет списка героев");
            foreach(var (_,value) in heroes)
            {
                if(value is not System.Text.Json.Nodes.JsonObject guide || guide.ContainsKey("id") || guide.ContainsKey("alternatives"))
                    throw new InvalidDataException("Неверная запись v1");
                guide.Add("id","legacy");
            }
            legacy["schemaVersion"]=2;
            root=JsonSerializer.SerializeToElement(legacy,Options);
        }
        Check(root,schema,"meta");
        var result=root.Deserialize<Meta>(Options)!;
        foreach(var (hero,primary) in result.Heroes)
        {
            var ids=new HashSet<string>();
            foreach(var guide in primary.Variants())
            {
                if(!ids.Add(guide.Id)) throw new InvalidDataException(hero+" • повтор ID варианта");
                if(!Catalog["heroes"].ContainsKey(hero)||guide.Picks().Any(p=>!Catalog[p.Type].ContainsKey(p.Name)))
                    throw new InvalidDataException("Нет ID в catalog.json • "+hero);
            }
        }
        return result;
    }
    Meta Complete(Meta m)
    {
        if(!m.Heroes.Keys.ToHashSet().SetEquals(Catalog["heroes"].Keys)) throw new InvalidDataException("Неполная резервная копия");
        return m;
    }
    internal Presets ReadPresets(string path)
    {
        var p=Read(path,PresetLimit).Deserialize<Presets>(Options);
        if(p?.SchemaVersion!=1 || p.Heroes==null || p.Heroes.Count>31) throw new InvalidDataException("Нужен файл личных сборок версии 1");
        foreach(var (hero,list) in p.Heroes)
        {
            if(!Catalog["heroes"].ContainsKey(hero)||list==null||list.Count is 0 or >48)
                throw new InvalidDataException("Неизвестный герой или неверное число позиций • "+hero);
            foreach(var pick in list)
            {
                if(pick==null||!Types.Contains(pick.Type)||string.IsNullOrWhiteSpace(pick.Name)||pick.Name.Length>96||
                   pick.Note==null||pick.Note.Length>360||pick.Png==null||pick.Png.Length>175000)
                    throw new InvalidDataException("Проверьте тип, название, заметку и изображение • "+hero);
                if(pick.Png!="") Decode(Convert.FromBase64String(pick.Png));
            }
        }
        return p;
    }
    internal static BitmapSource Decode(byte[] data)
    {
        if(data.Length>131072 || data.Length<24 || !data.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))
            throw new InvalidDataException("Нужен PNG до 128 КиБ");
        for(int i=16;i<=20;i+=4)
            if(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(i,4)) is 0 or >512)
                throw new InvalidDataException("Максимум 512 × 512");
        using var stream=new MemoryStream(data);
        var frame=new PngBitmapDecoder(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad).Frames[0];
        frame.Freeze();
        return frame;
    }
    static void Write<T>(string path,T value,Func<string,T> validate,bool replace=true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(value,Options));
            validate(temp);
            File.Move(temp,path,replace);
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }
    internal void Update(Meta patch)
    {
        var next=new Meta(2,new(Current.Heroes));
        foreach(var pair in patch.Heroes) next.Heroes[pair.Key]=pair.Value;
        Complete(next);
        string temp=Active+"."+Guid.NewGuid().ToString("N")+".tmp";
        string backup=Active+".bak";
        bool createdBackup=false;
        try
        {
            Write(temp,next,ReadMeta);
            if(File.Exists(Active))
            {
                string preserved=metaWarning=="" ? backup : Active+"."+Guid.NewGuid().ToString("N")+".broken";
                File.Replace(temp,Active,preserved);
            }
            else
            {
                if(!File.Exists(backup))
                {
                    Write(backup,Current,ReadMeta,replace:false);
                    createdBackup=true;
                }
                File.Move(temp,Active);
            }
        }
        catch
        {
            if(createdBackup) File.Delete(backup);
            throw;
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
        Current=next;
        metaWarning="";
    }
    internal void SaveMine(Presets next,bool recovery=false)
    {
        if(PersonalBroken && !recovery) throw new InvalidDataException("Сначала импортируйте исправленный файл личных сборок.");
        if(PersonalBroken) File.Copy(Personal,Personal+"."+Guid.NewGuid().ToString("N")+".broken");
        else if(File.Exists(Personal)) Write(Personal+".bak",Mine,ReadPresets);
        Write(Personal,next,ReadPresets);
        Mine=next;
        PersonalBroken=false;
        presetWarning="";
    }
    internal void Export(string path,bool meta)
    {
        if(File.Exists(path)) throw new IOException("Выберите новое имя файла.");
        if(meta) Write(path,Current,ReadMeta,false);
        else Write(path,Mine,ReadPresets,false);
    }
    internal static string Prompt()
    {
        var doc=File.ReadAllText(Bundled("DOTA_META_PROMPT.md")).Replace("\r\n","\n");
        var block=new string((char)96,3);
        return doc.Split(block+"text\n")[1].Split("\n"+block)[0];
    }
}
