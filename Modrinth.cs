using System.Net.Http.Json;
using System.Text.Json;
using System.Security.Cryptography;
namespace BlockForge;
public sealed record Project(string Id,string Name,string Description){public override string ToString()=>Name+" — "+Description;}
public sealed record ReleaseFile(string Name,string Filename,string Url,string Sha512,int Required);
public static class Modrinth
{
    static readonly HttpClient Http=new(){Timeout=TimeSpan.FromSeconds(60)};
    static Modrinth(){Http.DefaultRequestHeaders.UserAgent.ParseAdd("Brcak-BlockForge/0.1.0 (https://github.com/Brcak/BlockForge-Manager)");}
    static string Type(string c)=>c switch{"mods"=>"mod","plugins"=>"plugin","resourcepacks"=>"resourcepack","shaderpacks"=>"shader",_=>throw new IOException("This category is not supported by Modrinth integration.")};
    static string? Loader(Profile p,string c)=>c is "mods" or "plugins"?p.Loader:null;
    static void Validate(Profile p,string c){if(p.Edition!="Java")throw new IOException("Modrinth integration is Java-only.");_=Type(c);}
    public static async Task<Project[]> Search(Profile p,string c,string query)
    {
        Validate(p,c);
        var facets=new List<string[]>{new[]{"project_type:"+Type(c)},new[]{"versions:"+p.Version}};
        if(Loader(p,c) is {} loader)facets.Add(new[]{"categories:"+loader});
        var url="https://api.modrinth.com/v2/search?limit=30&query="+Uri.EscapeDataString(query)+"&facets="+Uri.EscapeDataString(JsonSerializer.Serialize(facets));
        using var doc=JsonDocument.Parse(await Http.GetStringAsync(url));
        return doc.RootElement.GetProperty("hits").EnumerateArray().Select(x=>new Project(x.GetProperty("project_id").GetString()!,x.GetProperty("title").GetString()!,x.GetProperty("description").GetString()!)).ToArray();
    }
    public static async Task<ReleaseFile> Resolve(Profile p,string c,string id)
    {
        Validate(p,c);
        var url="https://api.modrinth.com/v2/project/"+Uri.EscapeDataString(id)+"/version?game_versions="+Uri.EscapeDataString(JsonSerializer.Serialize(new[]{p.Version}));
        if(Loader(p,c) is {} loader)url+="&loaders="+Uri.EscapeDataString(JsonSerializer.Serialize(new[]{loader}));
        using var doc=JsonDocument.Parse(await Http.GetStringAsync(url));
        var versions=doc.RootElement.EnumerateArray().Where(x=>x.GetProperty("version_type").GetString()=="release").OrderByDescending(x=>x.GetProperty("date_published").GetString()).ToArray();
        foreach(var v in versions){
            var fs=v.GetProperty("files").EnumerateArray().Where(f=>Core.Allowed(c,f.GetProperty("filename").GetString()!)).ToArray();
            if(fs.Length==0)continue;
            var f=fs.FirstOrDefault(x=>x.GetProperty("primary").GetBoolean());if(f.ValueKind==JsonValueKind.Undefined)f=fs[0];
            return new(v.GetProperty("name").GetString()!,f.GetProperty("filename").GetString()!,f.GetProperty("url").GetString()!,f.GetProperty("hashes").GetProperty("sha512").GetString()!,v.GetProperty("dependencies").EnumerateArray().Count(x=>x.GetProperty("dependency_type").GetString()=="required"));
        }
        throw new IOException("No compatible stable release found.");
    }
    public static async Task Install(Profile p,string c,ReleaseFile v)
    {
        var uri=new Uri(v.Url);if(uri.Scheme!="https"||uri.Host!="cdn.modrinth.com")throw new IOException("Unexpected download origin.");
        var temp=Path.GetTempFileName();
        try{
            using(var input=await Http.GetStreamAsync(uri))using(var output=File.Create(temp))await input.CopyToAsync(output);
            using(var input=File.OpenRead(temp))if(!Convert.ToHexString(SHA512.HashData(input)).Equals(v.Sha512,StringComparison.OrdinalIgnoreCase))throw new IOException("Download hash mismatch.");
            Core.Install(p,c,temp,v.Filename);
        }finally{File.Delete(temp);}
    }
}
