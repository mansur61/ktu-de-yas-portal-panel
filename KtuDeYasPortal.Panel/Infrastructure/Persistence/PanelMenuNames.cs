using DeYas.Contracts;
namespace KtuDeYasPortal.Panel.Infrastructure.Persistence;

public sealed class PanelMenuNames(PanelApiClients clients)
{
    private Dictionary<string,string> labels = new();
    public event Action? Changed;
    public string Caption(string key) => InstitutionText.Display(labels.GetValueOrDefault(key)) ?? PortalNavigation.Labels[key];

    public async Task LoadAsync()
    {
        using var client = clients.CreateClient("timeseries-api");
        labels = await client.GetFromJsonAsync<Dictionary<string,string>>("api/menu-captions") ?? new();
        Changed?.Invoke();
    }
}
