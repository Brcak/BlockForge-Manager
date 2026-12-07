using System.Net.Http.Json;
using System.Text.Json;
using System.IO.Compression;
namespace BlockForge;

public sealed record Dependency(string? ProjectId,string? VersionId,string Kind);
public sealed record CatalogVersion(string Project,string Id,string Title,string Date,string Filename,string Url,string Hash,Dependency[] Dependencies);
public sealed record InstalledVersion(Content File,string Hash,CatalogVersion? Version);
public sealed record PlannedChange(string Category,CatalogVersion Version,InstalledVersion? Previous)
{
    public override string ToString()=>(Previous==null?"Install ":"Update ")+Version.Title+(Previous==null?"":" ← "+Previous.File.Name);
}
public sealed record UpdatePlan(PlannedChange[] Changes,string[] Notices);
public static class ContentPlanner
{
    static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromMinutes(2)};
    const string Api="https://api.modrinth.com/v2/";
    static ContentPlanner(){Http.DefaultRequestHeaders.UserAgent.ParseAdd("Brcak-BlockForge/0.2.0 (https://github.com/Brcak/BlockForge-Manager)");}
    static string? Str(JsonElement e,string key)=>e.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    static CatalogVersion Parse(JsonElement v,string category,string? match=null)
    {
        var fs=v.GetProperty("files").EnumerateArray().Where(f=>Core.Allowed(category,Str(f,"filename")??"")).ToArray();
        var f=match==null?fs.FirstOrDefault(x=>x.GetProperty("primary").GetBoolean()):fs.FirstOrDefault(x=>Str(x.GetProperty("hashes"),"sha512")==match);
        if(f.ValueKind==JsonValueKind.Undefined&&match==null&&fs.Length==1)f=fs[0];
        if(f.ValueKind==JsonValueKind.Undefined)throw new IOException("No unambiguous compatible file.");
        return new(Str(v,"project_id")!,Str(v,"id")!,Str(v,"name")!,Str(v,"date_published")!,Str(f,"filename")!,Str(f,"url")!,Str(f.GetProperty("hashes"),"sha512")!,v.GetProperty("dependencies").EnumerateArray().Select(d=>new Dependency(Str(d,"project_id"),Str(d,"version_id"),Str(d,"dependency_type")??"")).ToArray());
    }
    static string[] Categories(Profile p)=>Core.Categories(p).Where(x=>x is "mods" or "plugins" or "resourcepacks" or "shaderpacks").ToArray();
    static string[] Loaders(Profile p,string c)=>c is "mods" or "plugins"?new[]{p.Loader}:Array.Empty<string>();
    static bool Compatible(JsonElement v,Profile p,string c)=>v.GetProperty("game_versions").EnumerateArray().Any(x=>x.GetString()==p.Version)&&(Loaders(p,c).Length==0||v.GetProperty("loaders").EnumerateArray().Any(x=>x.GetString()==p.Loader));
    static async Task<JsonElement> Get(string url)
    {
        using var d=JsonDocument.Parse(await Http.GetStringAsync(Api+url));return d.RootElement.Clone();
    }
    static async Task<CatalogVersion> Latest(Profile p,string c,string project,string? exact=null)
    {
        if(exact!=null){
            var v=await Get("version/"+Uri.EscapeDataString(exact));
            if(!Compatible(v,p,c)||(project!=""&&Str(v,"project_id")!=project))throw new IOException("Required version is incompatible with this profile.");
            return Parse(v,c);
        }
        var q="project/"+Uri.EscapeDataString(project)+"/version?game_versions="+Uri.EscapeDataString(JsonSerializer.Serialize(new[]{p.Version}));
        if(Loaders(p,c).Length>0)q+="&loaders="+Uri.EscapeDataString(JsonSerializer.Serialize(Loaders(p,c)));
        var versions=await Get(q);
        foreach(var v in versions.EnumerateArray().Where(v=>Str(v,"version_type")=="release"&&Compatible(v,p,c)).OrderByDescending(v=>Str(v,"date_published"),StringComparer.Ordinal)){
            try{return Parse(v,c);}catch(IOException){}
        }
        throw new IOException("No compatible stable version for "+project);
    }
    static async Task<InstalledVersion[]> Scan(Profile p,string category)
    {
        var files=Core.List(p,category).Select(c=>new InstalledVersion(c,Transactions.Hash(Core.Safe(p.Root,Path.GetRelativePath(p.Root,c.Path)))!,null)).ToArray();
        var result=new List<InstalledVersion>();
        foreach(var chunk in files.Chunk(50)){
            using var response=await Http.PostAsJsonAsync(Api+"version_files",new{algorithm="sha512",hashes=chunk.Select(x=>x.Hash).Distinct().ToArray()});
            response.EnsureSuccessStatusCode();using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            foreach(var f in chunk){
                CatalogVersion? v=null;
                if(doc.RootElement.TryGetProperty(f.Hash,out var value))try{v=Parse(value,category,f.Hash);}catch(IOException){}
                result.Add(f with{Version=v});
            }
        }
        return result.ToArray();
    }
    public static async Task<UpdatePlan> Plan(Profile p,string? installCategory=null,string? project=null)
    {
        if(p.Edition!="Java")throw new IOException("Online content planning currently supports Java.");
        var scans=new Dictionary<string,InstalledVersion[]>();var notices=new List<string>();
        foreach(var c in Categories(p))scans[c]=await Scan(p,c);
        var all=scans.SelectMany(x=>x.Value).ToArray();
        var known=all.Where(x=>x.Version!=null).GroupBy(x=>x.Version!.Project).ToDictionary(g=>g.Key,g=>g.ToArray());
        var selected=new Dictionary<string,PlannedChange>();var visiting=new HashSet<string>();
        async Task Add(string c,CatalogVersion v,bool explicitRequest)
        {
            if(selected.TryGetValue(v.Project,out var other)){
                if(other.Version.Id!=v.Id)throw new IOException("Conflicting required versions for "+v.Title);
                return;
            }
            if(!visiting.Add(v.Project))throw new IOException("Circular required dependencies for "+v.Title);
            try{
                var existing=known.GetValueOrDefault(v.Project)??Array.Empty<InstalledVersion>();
                if(existing.Length>1)throw new IOException("Duplicate installed project: "+v.Title);
                var prev=existing.SingleOrDefault();
                if(prev!=null&&!scans[c].Contains(prev))throw new IOException("Dependency is installed in a different category: "+v.Title);
                if(prev!=null&&!prev.File.Enabled)throw new IOException("Enable required content first: "+prev.File.Name);
                if(prev!=null&&prev.Version!.Id==v.Id&&!explicitRequest)return;
                foreach(var dep in v.Dependencies.Where(d=>d.Kind=="incompatible")){
                    if(dep.ProjectId==null&&dep.VersionId==null)throw new IOException("Unresolved incompatible dependency for "+v.Title);
                    if(all.Any(x=>x.File.Enabled&&x.Version!=null&&((dep.VersionId!=null&&x.Version.Id==dep.VersionId)||(dep.VersionId==null&&x.Version.Project==dep.ProjectId)))||selected.Values.Any(x=>(dep.VersionId!=null&&x.Version.Id==dep.VersionId)||(dep.VersionId==null&&x.Version.Project==dep.ProjectId)))throw new IOException("Known incompatible dependency for "+v.Title);
                }
                foreach(var dep in v.Dependencies.Where(d=>d.Kind=="required")){
                    if(c!="mods"&&c!="plugins")throw new IOException("Review dependencies for non-mod content manually.");
                    if(dep.ProjectId==null&&dep.VersionId==null)throw new IOException("External required dependency for "+v.Title);
                    var match=dep.ProjectId!=null?known.GetValueOrDefault(dep.ProjectId):all.Where(x=>x.Version?.Id==dep.VersionId).ToArray();
                    if(match?.Length==1&&match[0].File.Enabled&&scans[c].Contains(match[0])&&(dep.VersionId==null||match[0].Version!.Id==dep.VersionId)){
                        if(selected.TryGetValue(match[0].Version!.Project,out var planned)&&dep.VersionId!=null&&planned.Version.Id!=dep.VersionId)throw new IOException("Conflicting pinned dependency.");
                        continue;
                    }
                    if(match?.Length>0)throw new IOException("Existing dependency needs manual review: "+v.Title);
                    await Add(c,await Latest(p,c,dep.ProjectId??"",dep.VersionId),false);
                }
                if(prev?.Version?.Id!=v.Id)selected.Add(v.Project,new(c,v,prev));
            }finally{visiting.Remove(v.Project);}
        }
        if(project!=null&&installCategory!=null)await Add(installCategory,await Latest(p,installCategory,project),true);
        else{
            foreach(var (c,items) in scans)foreach(var f in items){
                if(!f.File.Enabled)continue;
                if(f.Version==null){notices.Add("Unknown: "+f.File.Name);continue;}
                var before=selected.Keys.ToHashSet();
                try{
                    var latest=await Latest(p,c,f.Version.Project);
                    if(string.CompareOrdinal(latest.Date,f.Version.Date)>0)await Add(c,latest,false);
                }catch(IOException ex){foreach(var key in selected.Keys.Where(k=>!before.Contains(k)).ToArray())selected.Remove(key);notices.Add("Skipped "+f.File.Name+": "+ex.Message);}
            }
        }
        // Validate explicit pinned and incompatible edges against the final known graph.
        var final=known.Where(x=>x.Value.Length==1&&x.Value[0].File.Enabled).ToDictionary(x=>x.Key,x=>x.Value[0].Version!);
        foreach(var s in selected.Values)final[s.Version.Project]=s.Version;
        foreach(var v in final.Values)foreach(var dep in v.Dependencies){
            if(dep.Kind=="required"&&dep.VersionId!=null&&dep.ProjectId!=null&&final.TryGetValue(dep.ProjectId,out var other)&&other.Id!=dep.VersionId)throw new IOException("Plan conflicts with pinned dependency of "+v.Title);
            if(dep.Kind=="incompatible"&&final.Values.Any(x=>dep.VersionId!=null?x.Id==dep.VersionId:dep.ProjectId!=null&&x.Project==dep.ProjectId))throw new IOException("Known incompatibility in planned profile: "+v.Title);
        }
        return new(selected.Values.ToArray(),notices.ToArray());
    }
    public static async Task Apply(Profile p,UpdatePlan plan)
    {
        var stage=Path.Combine(Core.Data,"staging",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(stage);
        try{
            var changes=new List<FileChange>();
            foreach(var item in plan.Changes){
                var v=item.Version;var uri=new Uri(v.Url);
                if(uri.Scheme!="https"||uri.Host!="cdn.modrinth.com")throw new IOException("Unexpected download origin.");
                if(v.Filename!=Path.GetFileName(v.Filename)||!Core.Allowed(item.Category,v.Filename))throw new IOException("Invalid release filename.");
                var dest=Path.Combine(item.Category,v.Filename);var target=Core.Safe(p.Root,dest);
                if(File.Exists(target+".disabled"))throw new IOException("Disabled copy exists: "+v.Filename);
                var staged=Path.Combine(stage,Guid.NewGuid().ToString("N"));
                using(var input=await Http.GetStreamAsync(uri))using(var output=File.Create(staged))await input.CopyToAsync(output);
                if(Transactions.Hash(staged)!=v.Hash.ToLowerInvariant())throw new IOException("Release hash mismatch.");
                using(var zip=ZipFile.OpenRead(staged))if(zip.Entries.Count==0)throw new IOException("Empty content archive.");
                var previous=item.Previous;var old=previous==null?null:Path.GetRelativePath(p.Root,previous.File.Path);
                var same=string.Equals(old,dest,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);
                changes.Add(new(dest,same?previous!.Hash:null,staged));
                if(old!=null&&!same)changes.Add(new(old,previous!.Hash,null));
            }
            Transactions.Apply(p,"Modrinth content update",changes);
        }finally{Directory.Delete(stage,true);}
    }
}
