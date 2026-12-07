using System.Text.Json;
using System.Security.Cryptography;
using System.IO.Compression;

namespace BlockForge;
public sealed record Profile(Guid Id, string Name, string Root, string Version, string Loader, string Edition)
{
    public override string ToString() => $"{Name}  ·  {Version} / {Loader}";
}
public sealed record Content(string Name, string Path, bool Enabled)
{
    public override string ToString() => $"{(Enabled ? "Enabled" : "Disabled")}  |  {Name}";
}
public sealed record Snapshot(string Id, string RelativePath, bool Existed, string Created)
{
    public override string ToString() => $"{Created}  |  {RelativePath}";
}
public sealed class Settings
{
    public bool AutoCheck { get; set; } = true;
    public List<Profile> Profiles { get; set; } = new();
}
public static class Core
{
    public static string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlockForge");
    public static Settings Load()
    {
        var path = Path.Combine(Data, "settings.json");
        return File.Exists(path) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new() : new();
    }
    public static void Save(Settings s)
    {
        Directory.CreateDirectory(Data);
        var path = Path.Combine(Data, "settings.json");
        File.WriteAllText(path+".tmp", JsonSerializer.Serialize(s,new JsonSerializerOptions{WriteIndented=true}));
        File.Move(path+".tmp",path,true);
    }
    public static string[] Categories(Profile p) => p.Edition == "Bedrock"
        ? new[]{"resource_packs","behavior_packs","worlds"}
        : new[]{"mods","plugins","resourcepacks","shaderpacks","datapacks"};
    public static string Safe(string root,string relative)
    {
        if(Path.IsPathRooted(relative)) throw new IOException("Absolute path is not allowed.");
        var fullRoot=Path.GetFullPath(root);
        var full=Path.GetFullPath(Path.Combine(fullRoot,relative));
        var rel=Path.GetRelativePath(fullRoot,full);
        if(rel==".." || rel.StartsWith(".."+Path.DirectorySeparatorChar) || rel==".") throw new IOException("Path escapes profile.");
        // Refuse links/junctions in the root, its ancestors and every existing path segment.
        for(var cursor=full; cursor!=null; cursor=Path.GetDirectoryName(cursor))
            if((Directory.Exists(cursor)||File.Exists(cursor)) && (File.GetAttributes(cursor)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Symbolic links and junctions are not supported.");
        return full;
    }
    public static string Folder(Profile p,string category)
    {
        if(!Categories(p).Contains(category)) throw new IOException("Invalid content category.");
        if(category=="datapacks") throw new IOException("Select the world directory as a separate profile for data packs; direct installation is not implemented yet.");
        return Safe(p.Root,category);
    }
    public static IEnumerable<Content> List(Profile p,string category)
    {
        if(category=="datapacks") return Array.Empty<Content>();
        var dir=Folder(p,category);
        if(!Directory.Exists(dir)) return Array.Empty<Content>();
        return Directory.EnumerateFiles(dir).Where(x=>Allowed(category,x.EndsWith(".disabled")?x[..^9]:x))
            .OrderBy(x=>x).Select(x=>new Content(Path.GetFileName(x),x,!x.EndsWith(".disabled",StringComparison.Ordinal))).ToArray();
    }
    public static bool Allowed(string category,string name)
    {
        var ext=Path.GetExtension(name).ToLowerInvariant();
        return category switch {"mods" or "plugins"=>ext==".jar","resourcepacks" or "shaderpacks" or "datapacks"=>ext==".zip",_=>false};
    }
    static string History(Profile p) => Path.Combine(Data,"history",p.Id.ToString("N"));
    public static Snapshot Backup(Profile p,string path)
    {
        var relative=Path.GetRelativePath(p.Root,path);
        path=Safe(p.Root,relative);
        var id=Guid.NewGuid().ToString("N");
        var dir=Path.Combine(History(p),id);
        Directory.CreateDirectory(dir);
        var snapshot=new Snapshot(id,relative,File.Exists(path),DateTime.UtcNow.ToString("u"));
        if(snapshot.Existed) File.Copy(path,Path.Combine(dir,"previous.bin"));
        File.WriteAllText(Path.Combine(dir,"snapshot.json"),JsonSerializer.Serialize(snapshot));
        return snapshot;
    }
    public static IEnumerable<Snapshot> HistoryList(Profile p)
    {
        var dir=History(p);
        if(!Directory.Exists(dir)) return Array.Empty<Snapshot>();
        return Directory.EnumerateFiles(dir,"snapshot.json",SearchOption.AllDirectories)
            .Select(x=>JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(x))!)
            .OrderByDescending(x=>x.Created).ToArray();
    }
    public static void Restore(Profile p,Snapshot s)
    {
        if(!Guid.TryParseExact(s.Id,"N",out _)) throw new IOException("Invalid snapshot ID.");
        var path=Safe(p.Root,s.RelativePath);
        var previous=Path.Combine(History(p),s.Id,"previous.bin");
        if(s.Existed && !File.Exists(previous)) throw new IOException("Missing snapshot payload.");
        Backup(p,path);
        if(s.Existed) AtomicCopy(previous,path);
        else if(File.Exists(path)) File.Delete(path);
    }
    static void AtomicCopy(string source,string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var tmp=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.Copy(source,tmp); File.Move(tmp,destination,true); }
        finally { if(File.Exists(tmp))File.Delete(tmp); }
    }
    public static void Install(Profile p,string category,string source,string? name=null)
    {
        name ??= Path.GetFileName(source);
        if(name!=Path.GetFileName(name)||!Allowed(category,name))throw new IOException("Unsupported file type.");
        var dest=Safe(p.Root,Path.Combine(category,name));
        _=Folder(p,category);
        if(File.Exists(dest+".disabled"))throw new IOException("Enable or remove the disabled copy before installing.");
        // Inspect ZIP/JAR structure, but this is not a malware scanner.
        using(var zip=ZipFile.OpenRead(source)) if(zip.Entries.Count==0)throw new IOException("Empty archive.");
        Backup(p,dest); AtomicCopy(source,dest);
    }
    public static void Toggle(Profile p,Content c)
    {
        var path=Safe(p.Root,Path.GetRelativePath(p.Root,c.Path));
        var target=c.Enabled?path+".disabled":path[..^9];
        if(File.Exists(target))throw new IOException("A file with the target name already exists.");
        Backup(p,path); Backup(p,target); File.Move(path,target);
    }
    public static void Remove(Profile p,Content c)
    {
        var path=Safe(p.Root,Path.GetRelativePath(p.Root,c.Path));
        Backup(p,path); File.Delete(path);
    }
    public static IEnumerable<string> Detect()
    {
        var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var app=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[]{Path.Combine(app,".minecraft"),Path.Combine(home,".minecraft"),Path.Combine(home,"Library","Application Support","minecraft"),
            Path.Combine(local,"Packages","Microsoft.MinecraftUWP_8wekyb3d8bbwe","LocalState","games","com.mojang"),
            Path.Combine(app,"Minecraft Bedrock","Users","Shared","games","com.mojang")}
            .Where(Directory.Exists).Distinct().ToArray();
    }
}
internal static class CoreTests
{
    public static int Run()
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            Core.Data=Path.Combine(root,"state");
            var p=new Profile(Guid.NewGuid(),"test",Path.Combine(root,"game"),"1.21.1","fabric","Java");
            var source=Path.Combine(root,"test.jar");
            using(var z=ZipFile.Open(source,ZipArchiveMode.Create))z.CreateEntry("fabric.mod.json");
            Core.Install(p,"mods",source);
            var c=Core.List(p,"mods").Single();
            Core.Remove(p,c);
            Core.Restore(p,Core.HistoryList(p).First(x=>x.Existed));
            if(Core.List(p,"mods").Count()!=1)return 1;
            Core.Toggle(p,Core.List(p,"mods").Single());
            if(Core.List(p,"mods").Single().Enabled)return 2;
            try {Core.Safe(p.Root,"../escape");return 3;}catch(IOException){}
            Transactions.Test(p,source);
            Core.Save(new Settings{Profiles=new(){p}});
            return Core.Load().Profiles.Single()==p?0:4;
        } catch{return 5;}finally{Directory.Delete(root,true);}
    }
}
