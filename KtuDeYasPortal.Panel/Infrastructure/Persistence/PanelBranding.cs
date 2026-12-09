using DeYas.Contracts;

namespace KtuDeYasPortal.Panel.Infrastructure.Persistence;

public sealed record MenuHeadings(string? MenuTitle = null, string? MenuSubtitle = null,
    bool UsePanelHeadings = false, string? PanelTitle = null, string? PanelSubtitle = null,
    string? LoginHeading = null, string? LoginDescription = null, string? LoginLabel = null, string? LoginImageUrl = null)
{
    public string InstitutionalTitle => MenuTitle ?? "DE-YAS";
    public string InstitutionalSubtitle => MenuSubtitle ?? "Deprem Yapı Denetleme";
}

public sealed class PanelBranding(PanelApiClients clients)
{
    public MenuHeadings Current { get; private set; } = new();
    public string LogoUrl { get; private set; } = "/institutional-logo";
    public event Action? Changed;

    public async Task LoadAsync()
    {
        var before = Current;
        var headings = await clients.CreateClient("timeseries-api")
            .GetFromJsonAsync<MenuHeadings>("api/image-assets/branding");
        if (headings is not null && ReferenceEquals(before, Current)) Apply(headings);
    }

    public void Apply(MenuHeadings headings)
    {
        Current = headings with
        {
            MenuTitle = InstitutionText.Display(headings.MenuTitle),
            MenuSubtitle = InstitutionText.Display(headings.MenuSubtitle),
            PanelTitle = InstitutionText.Display(headings.PanelTitle),
            PanelSubtitle = InstitutionText.Display(headings.PanelSubtitle),
            LoginHeading = InstitutionText.Display(headings.LoginHeading),
            LoginDescription = InstitutionText.Display(headings.LoginDescription),
            LoginLabel = InstitutionText.Display(headings.LoginLabel)
        };
        Changed?.Invoke();
    }

    public void RefreshLogo()
    {
        LogoUrl = $"/institutional-logo?v={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        Changed?.Invoke();
    }
}
