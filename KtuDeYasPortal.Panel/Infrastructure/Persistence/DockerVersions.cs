using System.Diagnostics;

namespace KtuDeYasPortal.Panel.Infrastructure.Persistence;

public sealed record DockerVersion(string Group, string Service, string Image)
{
    public string Key => $"{Group} / {Service} / {Image}";
}

public sealed class DockerVersions(IWebHostEnvironment host)
{
    public static DockerVersion[] ParseDocker(string output) => output.Split('\n')
        .Select(line=>line.TrimEnd('\r').Split('|'))
        .Where(p=>p.Length==5 && p[4]=="running" && p[2].Length>0 && p[3].Length>0)
        .Select(p=>new DockerVersion(p[0]==""?"Docker":"Docker · "+p[0],p[1]==""?p[2]:p[1],p[3]))
        .DistinctBy(x=>x.Key)
        .OrderBy(x=>x.Group).ThenBy(x=>x.Service).ToArray();

    public async Task<(DockerVersion[] Items, bool Live)> ListAsync()
    {
        // Do not mount a Docker socket in the panel. The local launcher already has Docker CLI.
        if(!host.IsDevelopment())return ([],false);
        using var process=new Process {StartInfo=new ProcessStartInfo("docker")
        {
            UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true,
            ArgumentList={"ps","--filter","status=running","--format","{{.Label \"com.docker.compose.project\"}}|{{.Label \"com.docker.compose.service\"}}|{{.Names}}|{{.Image}}|{{.State}}"}
        }};
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(4));
            process.Start();
            var output=process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors=process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            if(process.ExitCode==0)return (ParseDocker(await output),true);
        }
        catch(OperationCanceledException)
        {
            if(!process.HasExited) process.Kill();
        }
        catch(Exception e) when(e is System.ComponentModel.Win32Exception or IOException) { }
        return ([],false);
    }
}
