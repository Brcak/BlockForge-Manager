using System.Security.Cryptography;
using System.Text.Json;
using System.IO.Compression;
namespace BlockForge;

public sealed record FileChange(string Relative,string? ExpectedHash,string? Source);
public sealed record ChangeEntry(string Relative,string? Before,string? After,string Backup);
public sealed record ChangeBatch(string Id,string Created,string Label,ChangeEntry[] Entries)
{
    public override string ToString()=>Created+" | "+Label+" ("+Entries.Length+" files)";
}
public static class Transactions
{
    static StringComparer Comparer=>OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal;
    static string Root(Profile p)=>Path.Combine(Core.Data,"transactions",p.Id.ToString("N"));
    public static string? Hash(string path)
    {
        if(!File.Exists(path))return null;
        using var f=File.OpenRead(path);
        return Convert.ToHexString(SHA512.HashData(f)).ToLowerInvariant();
    }
    static void Copy(string source,string dest)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var temp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.Copy(source,temp);File.Move(temp,dest,true);}finally{File.Delete(temp);}
    }
    static void Set(string dest,string? source){if(source==null)File.Delete(dest);else Copy(source,dest);}
    public static ChangeBatch[] List(Profile p)
    {
        var root=Root(p);if(!Directory.Exists(root))return Array.Empty<ChangeBatch>();
        return Directory.EnumerateDirectories(root).Where(x=>File.Exists(Path.Combine(x,"committed")))
            .Select(x=>JsonSerializer.Deserialize<ChangeBatch>(File.ReadAllText(Path.Combine(x,"batch.json")))!)
            .OrderByDescending(x=>x.Created).ToArray();
    }
    public static void Apply(Profile p,string label,IReadOnlyList<FileChange> changes)
    {
        if(changes.Count==0)return;
        if(changes.Select(x=>Core.Safe(p.Root,x.Relative)).Distinct(Comparer).Count()!=changes.Count)throw new IOException("Duplicate target in transaction.");
        var id=Guid.NewGuid().ToString("N");var dir=Path.Combine(Root(p),id);
        Directory.CreateDirectory(dir);
        var entries=new List<ChangeEntry>();
        for(int i=0;i<changes.Count;i++){
            var c=changes[i];var path=Core.Safe(p.Root,c.Relative);
            var before=Hash(path);
            if(before!=c.ExpectedHash)throw new IOException("Content changed since scanning: "+c.Relative);
            var backup=i+".bin";
            if(before!=null)File.Copy(path,Path.Combine(dir,backup));
            entries.Add(new(c.Relative,before,c.Source==null?null:Hash(c.Source)??throw new IOException("Missing staged file"),backup));
        }
        var batch=new ChangeBatch(id,DateTime.UtcNow.ToString("O"),label,entries.ToArray());
        File.WriteAllText(Path.Combine(dir,"batch.json"),JsonSerializer.Serialize(batch));
        int done=0;
        try{
            for(int i=0;i<changes.Count;i++){
                var c=changes[i];var path=Core.Safe(p.Root,c.Relative);
                if(Hash(path)!=entries[i].Before)throw new IOException("Content changed during update.");
                Set(path,c.Source);done++;
                if(Hash(path)!=entries[i].After)throw new IOException("Written file hash mismatch.");
            }
            File.WriteAllText(Path.Combine(dir,"committed"),"ok");
        }catch{
            for(int i=done-1;i>=0;i--){
                var e=entries[i];Set(Core.Safe(p.Root,e.Relative),e.Before==null?null:Path.Combine(dir,e.Backup));
            }
            throw;
        }
    }
    public static void Rollback(Profile p,ChangeBatch batch)
    {
        if(!Guid.TryParseExact(batch.Id,"N",out _))throw new IOException("Invalid transaction ID.");
        var dir=Path.Combine(Root(p),batch.Id);
        var changes=batch.Entries.Select(e=>{
            var backup=Core.Safe(dir,e.Backup);
            if(e.Before!=null&&Hash(backup)!=e.Before)throw new IOException("Backup is damaged.");
            return new FileChange(e.Relative,e.After,e.Before==null?null:backup);
        }).ToArray();
        Apply(p,"Rollback "+batch.Label,changes);
    }
    public static void Test(Profile p,string source)
    {
        var old=Path.Combine("mods","old.jar");var next=Path.Combine("mods","new.jar");
        Apply(p,"install test",new[]{new FileChange(old,null,source)});
        Apply(p,"update test",new[]{new FileChange(old,Hash(source),null),new FileChange(next,null,source)});
        var b=List(p).First();Rollback(p,b);
        if(!File.Exists(Core.Safe(p.Root,old))||File.Exists(Core.Safe(p.Root,next)))throw new Exception("Batch rollback failed.");
        try{Apply(p,"collision",new[]{new FileChange(old,null,source)});throw new Exception("Collision was not rejected.");}catch(IOException){}
    }
}
