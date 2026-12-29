using System.Text.Json;

namespace KtuDeYasPortal.Panel.Infrastructure.Persistence;

public sealed record SecurityReview(Guid Id, DateTimeOffset Utc, string Version, string Category,
    string Result, string Evidence, string Actor);

public sealed class SecurityReviewStore(string directory)
{
    public PanelTestArchive Tests { get; } = new(Path.Combine(directory, "checks"));
    public string[] Versions() => Directory.Exists(directory)
        ? Directory.EnumerateFiles(directory, "*.json").Select(f => JsonSerializer.Deserialize<SecurityReview>(File.ReadAllText(f))!.Version).Distinct().ToArray()
        : [];
    private readonly object gate = new();
    public static readonly string[] Results = ["Kritik", "Yüksek", "Orta", "Düşük", "Başarılı", "Tekrar test başarılı"];
    public static bool Blocking(string? result) => result is "Kritik" or "Yüksek";
    public SecurityReview[] Read(string version)
    {
        lock (gate)
        {
            if (!Directory.Exists(directory)) return [];
            return Directory.EnumerateFiles(directory, "*.json")
                .Select(f => JsonSerializer.Deserialize<SecurityReview>(File.ReadAllText(f)) ?? throw new InvalidDataException())
                .Where(r => r.Version == version).OrderByDescending(r => r.Utc).ToArray();
        }
    }
    public void Append(string version,string category,string result,string evidence,string actor,Guid? expected)
    {
        if (version.Length is < 1 or > 1024 || string.IsNullOrWhiteSpace(version) ||
            !Enumerable.Range(1,10).Any(i => category == $"A{i:00}") || !Results.Contains(result) ||
            evidence.Trim().Length is < 5 or > 1000 || string.IsNullOrWhiteSpace(actor))
            throw new ArgumentException("Sürüm, sonuç ve test kanıtını doldurun.");
        lock (gate)
        {
            var prior = Read(version).FirstOrDefault(r => r.Category == category);
            if (prior?.Id != expected) throw new InvalidOperationException("Kayıt değişti. Listeyi yenileyin.");
            if (prior?.Result is "Kritik" or "Yüksek" or "Orta" or "Düşük")
            {
                if (result == "Başarılı" || (Blocking(prior.Result) && result is "Orta" or "Düşük"))
                    throw new InvalidOperationException("Açık bulgular için düzeltme ve tekrar test kanıtı gerekiyor.");
            }
            else if (result == "Tekrar test başarılı") throw new InvalidOperationException("Açık bulgu yok.");
            var row = new SecurityReview(Guid.NewGuid(),DateTimeOffset.UtcNow,version,category,result,evidence.Trim(),actor);
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory,row.Id.ToString("N"));
            File.WriteAllText(path+".tmp",JsonSerializer.Serialize(row));
            File.Move(path+".tmp",path+".json");
        }
    }
}
