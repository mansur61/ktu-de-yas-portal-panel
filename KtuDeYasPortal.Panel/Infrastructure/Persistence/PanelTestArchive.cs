using System.IO.Compression;
using System.Text.Json;

namespace KtuDeYasPortal.Panel.Infrastructure.Persistence;

public record PanelCheck(string Id, string Title, string Status, string Detail);
public record PanelRun(Guid Id, string Version, DateTimeOffset Utc, string Actor, PanelCheck[] Checks);

public sealed class PanelTestArchive(string directory)
{
    public PanelRun[] History() => !Directory.Exists(directory) ? [] :
        Directory.EnumerateFiles(directory,"*.json")
            .Select(f => JsonSerializer.Deserialize<PanelRun>(File.ReadAllText(f)) ?? throw new InvalidDataException())
            .OrderByDescending(r=>r.Utc).ToArray();

    public void Save(PanelRun run)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory,run.Id.ToString("N"));
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(run));
        File.Move(path+".tmp",path+".json");
    }

    public void ExportZip(Stream output, string version, IReadOnlyList<PanelRun> runs)
    {
        if (runs.Count == 0 || runs.Any(run => run.Version != version))
            throw new ArgumentException("Aynı sürümden en az bir test seçin.");
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var run in runs)
        {
            var folder = $"{run.Utc.UtcDateTime:yyyyMMdd-HHmmss}Z-{run.Id:N}/";
            var archived = Attached(run.Id);
            var pdf = archived ? File.ReadAllBytes(PathFor(run.Id)) : PanelPdf.Create(run);
            using (var file = zip.CreateEntry(folder + "rapor.pdf").Open())
                file.Write(pdf);
            using (var file = zip.CreateEntry(folder + "sonuclar.json").Open())
                JsonSerializer.Serialize(file, new { run.Id, run.Version, run.Utc, run.Actor, run.Checks, archived });
            if (run.Checks.Length <= 1) continue;
            foreach (var check in run.Checks)
            {
                using var file = zip.CreateEntry(folder + check.Id + ".pdf").Open();
                file.Write(PanelPdf.Create(run with { Checks = [check] }));
            }
        }
    }

    private string PathFor(Guid id) => Path.Combine(directory,id.ToString("N")+".pdf");
    public bool Attached(Guid id) => File.Exists(PathFor(id));
    public void Attach(PanelRun run, byte[] bytes, string actor)
    {
        if (!bytes.AsSpan().SequenceEqual(PanelPdf.Create(run)))
            throw new InvalidDataException("Dosya bu testin PDF raporuyla eşleşmiyor.");
        var path = PathFor(run.Id);
        var temp = path+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllBytes(temp,bytes);
        try
        {
            File.Move(temp,path);
            File.WriteAllText(path+".meta",JsonSerializer.Serialize(new { actor, utc=DateTimeOffset.UtcNow }));
        }
        finally { File.Delete(temp); }
    }
}
