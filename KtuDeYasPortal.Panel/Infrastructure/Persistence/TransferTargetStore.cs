using System.Net;
using System.Text.Json;

namespace KtuDeYasPortal.Panel.Infrastructure.Persistence;

public sealed record TransferTarget(Guid Id, string Name, string Host, int Port, string Kind);

// A panel-only address book. Saving an address never contacts the target or changes live routing.
public sealed class TransferTargetStore(string directory)
{
    private readonly object gate = new();
    private string FileFor(Guid site) => Path.Combine(directory, $"{site:N}.json");

    public TransferTarget[] Read(Guid site)
    {
        lock (gate)
        {
            var path = FileFor(site);
            return File.Exists(path) ? JsonSerializer.Deserialize<TransferTarget[]>(File.ReadAllText(path))
                ?? throw new InvalidDataException() : [];
        }
    }

    public TransferTarget[] Update(Guid site, TransferTarget? previous, TransferTarget? next)
    {
        if (site == Guid.Empty || (previous == null && next == null)) throw new ArgumentException("Yapı ve hedef gerekli.");
        lock (gate)
        {
            var rows = Read(site).ToList();
            if (previous != null && !rows.Remove(previous))
                throw new ArgumentException("Hedef başka bir oturumda değişti. Listeyi tekrar açın.");
            if (next != null)
            {
                var host = next.Host.Trim().TrimEnd('.');
                if (IPAddress.TryParse(host, out var address)) host = address.ToString();
                else if (Uri.CheckHostName(host) != UriHostNameType.Dns || host.Length > 253)
                    throw new ArgumentException("IP adresi veya bilgisayar adı girin. Protokol ya da yol eklemeyin.");
                if (next.Kind is not ("Alternatif" or "Yedek") || next.Port is < 1 or > 65535)
                    throw new ArgumentException("Hedef türünü ve portu kontrol edin.");
                var name = next.Name.Trim();
                if (name.Length == 0) name = next.Kind;
                if (name.Length > 80 || name.Any(char.IsControl)) throw new ArgumentException("Ad en fazla 80 karakter olmalıdır.");
                if (rows.Any(r => r.Host.Equals(host, StringComparison.OrdinalIgnoreCase) && r.Port == next.Port))
                    throw new ArgumentException("Bu adres ve port zaten kayıtlı.");
                rows.Add(new(previous?.Id ?? Guid.NewGuid(), name, host, next.Port, next.Kind));
            }
            Directory.CreateDirectory(directory);
            var path = FileFor(site);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(rows));
            File.Move(path + ".tmp", path, true);
            return rows.ToArray();
        }
    }
}
