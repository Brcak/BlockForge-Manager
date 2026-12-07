using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
namespace BlockForge;
public sealed record AppUpdate(Version Version,string Exe,string Hash);
public static class Updates
{
    public static Version Current=>typeof(Updates).Assembly.GetName().Version??new(0,1,0);
    static readonly HttpClient Http=new(){Timeout=TimeSpan.FromMinutes(5)};
    static Updates(){Http.DefaultRequestHeaders.UserAgent.ParseAdd("BlockForge-Manager/0.1");}
    public static async Task<AppUpdate?> Check()
    {
        using var response=await Http.GetAsync("https://api.github.com/repos/Brcak/BlockForge-Manager/releases/latest");
        if(response.StatusCode==System.Net.HttpStatusCode.NotFound)return null;
        response.EnsureSuccessStatusCode();
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root=doc.RootElement;
        if(!Version.TryParse(root.GetProperty("tag_name").GetString()?.TrimStart('v'),out var version)||version<=new Version(Current.Major,Current.Minor,Current.Build))return null;
        var assets=root.GetProperty("assets").EnumerateArray().ToArray();
        string Asset(string name)=>assets.FirstOrDefault(x=>x.GetProperty("name").GetString()==name) is var a&&a.ValueKind!=JsonValueKind.Undefined?a.GetProperty("browser_download_url").GetString()!:throw new IOException("Release is missing "+name);
        return new(version,Asset("BlockForge.exe"),Asset("BlockForge.exe.sha256"));
    }
    static string Exe()
    {
        if(!OperatingSystem.IsWindows())throw new IOException("Self-update is currently Windows-only.");
        var exe=Environment.ProcessPath??throw new IOException("Cannot find executable.");
        if(!Path.GetFileName(exe).Equals("BlockForge.exe",StringComparison.OrdinalIgnoreCase)||File.Exists(Path.Combine(Path.GetDirectoryName(exe)!,"BlockForge.dll")))throw new IOException("Use the published single-file Windows build to update.");
        return exe;
    }
    public static async Task Apply(AppUpdate update)
    {
        var exe=Exe();var dir=Path.Combine(Core.Data,"updates",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        var stage=Path.Combine(dir,"BlockForge.exe");
        try{
            var hash=(await Http.GetStringAsync(update.Hash)).Trim().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)[0];
            using(var input=await Http.GetStreamAsync(update.Exe))using(var output=File.Create(stage))await input.CopyToAsync(output);
            using(var input=File.OpenRead(stage))if(!Convert.ToHexString(SHA256.HashData(input)).Equals(hash,StringComparison.OrdinalIgnoreCase))throw new IOException("Release checksum mismatch.");
            Start(exe,stage,false);
        }catch{Directory.Delete(dir,true);throw;}
    }
    public static void Rollback()
    {
        var exe=Exe();if(!File.Exists(exe+".previous"))throw new IOException("No previous application executable retained.");
        Start(exe,exe,true);
    }
    static void Start(string exe,string stage,bool rollback)
    {
        Directory.CreateDirectory(Path.Combine(Core.Data,"updates"));
        var script=Path.Combine(Core.Data,"updates","apply-"+Guid.NewGuid().ToString("N")+".ps1");
        File.WriteAllText(script,"""
param([int]$AppPid,[string]$Target,[string]$Stage,[string]$Mode)
$ErrorActionPreference='Stop'
$backup=$Target+'.previous'
$temp=$Target+'.swap'
$log=Join-Path $PSScriptRoot 'update.log'
try {
  Wait-Process -Id $AppPid -Timeout 45 -ErrorAction SilentlyContinue
  if (Get-Process -Id $AppPid -ErrorAction SilentlyContinue) { throw 'Application is still running' }
  if (Test-Path -LiteralPath $temp) { throw 'Previous interrupted update needs recovery' }
  if ($Mode -eq 'rollback') { $source=$backup } else { $source=$Stage }
  if (!(Test-Path -LiteralPath $source)) { throw 'Update source missing' }
  Copy-Item -LiteralPath $source -Destination $temp
  $old=$Target+'.recover'
  if (Test-Path -LiteralPath $old) { throw 'Previous interrupted update needs recovery' }
  Move-Item -LiteralPath $Target -Destination $old
  try {
    Move-Item -LiteralPath $temp -Destination $Target
    $p=Start-Process -FilePath $Target -ArgumentList '--skip-update-check' -PassThru
    if ($p.WaitForExit(3500)) { throw 'Updated application exited during startup' }
    Move-Item -LiteralPath $old -Destination $backup -Force
  } catch {
    if ($p -and !$p.HasExited) { Stop-Process -Id $p.Id -Force }
    if (Test-Path -LiteralPath $Target) { Remove-Item -LiteralPath $Target -Force }
    Move-Item -LiteralPath $old -Destination $Target
    Start-Process -FilePath $Target -ArgumentList '--skip-update-check'
    throw
  }
  'Update completed' | Out-File -FilePath $log
} catch {
  $_ | Out-File -FilePath $log
  if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
  throw
}
""");
        var psi=new ProcessStartInfo("powershell.exe"){UseShellExecute=false,CreateNoWindow=true};
        foreach(var arg in new[]{"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",script,"-AppPid",Environment.ProcessId.ToString(),"-Target",exe,"-Stage",stage,"-Mode",rollback?"rollback":"update"})psi.ArgumentList.Add(arg);
        _ = Process.Start(psi)??throw new IOException("Could not start updater.");
        Environment.Exit(0);
    }
}
