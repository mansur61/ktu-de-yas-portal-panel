using DeYas.DigitalTwin;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using DeYas.Realtime.DependencyInjection;
using KtuDeYasPortal.Panel.Application.Services;
using KtuDeYasPortal.Panel.Application.Settings;
using KtuDeYasPortal.Panel.Application.UseCases;
using KtuDeYasPortal.Panel.Components;
using KtuDeYasPortal.Panel.Domain.Interfaces;
using KtuDeYasPortal.Panel.Infrastructure.Hubs;
using KtuDeYasPortal.Panel.Infrastructure.Persistence;
using KtuDeYasPortal.Panel.Infrastructure.Realtime;

var builder = WebApplication.CreateBuilder(args);
if (builder.Environment.IsDevelopment() && builder.Configuration["Panel:TokenPath"] is { Length: > 0 } tokenPath && !Path.IsPathRooted(tokenPath))
    builder.Configuration["Panel:TokenPath"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), tokenPath);
builder.Services.AddScoped<DeYas.DigitalTwin.IDigitalTwinSource, PanelTwinSource>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<PanelApiClients>();
builder.Services.AddScoped<PanelBranding>();
builder.Services.AddScoped<PanelMenuNames>();
builder.Services.AddScoped<PanelAccess>();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthorization(options =>
{
    var adminPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireClaim("permission", "platform.admin").Build();
    options.DefaultPolicy=adminPolicy;
    options.FallbackPolicy=adminPolicy;
    options.AddPolicy("platform.admin", adminPolicy);
    options.AddPolicy("media.access", p => p.RequireAuthenticatedUser().RequireClaim("permission", "platform.admin"));
    options.AddPolicy("workspace.access", p => p.RequireAuthenticatedUser().RequireClaim("permission", "platform.admin"));
});
builder.Services.AddAuthentication("panel-installation")
    .AddScheme<AuthenticationSchemeOptions, PanelInstallationAuthentication>("panel-installation", _ => {});
builder.Services.AddSingleton<PanelChecks>();
builder.Services.AddSingleton<DockerVersions>();
builder.Services.AddSingleton(new SecurityReviewStore(Path.Combine(builder.Configuration["DataProtection:KeysPath"] ?? Path.Combine(builder.Environment.ContentRootPath, "data-protection-keys"), "security-reviews")));
builder.Services.AddSingleton(new TransferTargetStore(Path.Combine(builder.Configuration["DataProtection:KeysPath"] ?? Path.Combine(builder.Environment.ContentRootPath, "data-protection-keys"), "transfer-targets")));
builder.Services.AddHttpClient("docker-hub", c =>
{
    c.BaseAddress = new Uri("https://hub.docker.com/");
    c.Timeout = TimeSpan.FromSeconds(10);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("DEYAS-Panel-Deployment/1.0");
});
builder.Services.AddScoped<DockerHubDeploymentImageResolver>();
builder.Services.AddDataProtection().SetApplicationName("ktu-deyas-panel")
    .PersistKeysToFileSystem(new DirectoryInfo(builder.Configuration["DataProtection:KeysPath"] ?? Path.Combine(builder.Environment.ContentRootPath, "data-protection-keys")));

// ── Blazor Server ──────────────────────────────────────────────────────────────
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// ── Options ────────────────────────────────────────────────────────────────────
builder.Services.Configure<PanelOptions>(
    builder.Configuration.GetSection(PanelOptions.Section));
builder.Services.Configure<GrafanaOptions>(
    builder.Configuration.GetSection(GrafanaOptions.Section));

// ── HTTP Clients ───────────────────────────────────────────────────────────────
builder.Services.AddHttpClient("field-lifecycle");
builder.Services.AddTransient<CentralApiBearerHandler>();

builder.Services.AddHttpClient("model-content", c =>
    c.BaseAddress = new Uri(builder.Configuration["Services:TimeseriesApi"] ?? "http://localhost:5000"));

builder.Services.AddHttpClient("timeseries-api", c =>
{
    c.BaseAddress = new Uri(
        builder.Configuration["Services:TimeseriesApi"] ?? "http://localhost:5000");
    c.Timeout = TimeSpan.FromSeconds(30);
}).AddHttpMessageHandler<CentralApiBearerHandler>();

builder.Services.AddHttpClient("auth-api", c =>
{
    c.BaseAddress = new Uri(
        builder.Configuration["Services:AuthApi"] ?? "http://localhost:5100");
    c.Timeout = TimeSpan.FromSeconds(30);
}).AddHttpMessageHandler<CentralApiBearerHandler>();

builder.Services.AddHttpClient("edge-api", c =>
{
    c.BaseAddress = new Uri(
        builder.Configuration["Services:EdgeApi"] ?? "http://localhost:5080");
    c.Timeout = TimeSpan.FromSeconds(30);
}).AddHttpMessageHandler<CentralApiBearerHandler>();

builder.Services.AddHttpClient("video-api", c =>
{
    c.BaseAddress = new Uri(
        builder.Configuration["Services:VideoApi"] ?? "http://localhost:5010");
    c.Timeout = TimeSpan.FromSeconds(30);
}).AddHttpMessageHandler<CentralApiBearerHandler>();

builder.Services.AddHttpClient("alert-config-api", c =>
{
    c.BaseAddress = new Uri(
        builder.Configuration["Services:AlertConfigApi"]
        ?? (builder.Environment.IsDevelopment()
            ? "http://localhost:5020"
            : "http://alert-config-service:5020"));
    c.Timeout = TimeSpan.FromSeconds(30);
}).AddHttpMessageHandler<CentralApiBearerHandler>();

// ── Panel's own SignalR hub (structure group management for Structures page) ──
builder.Services.AddSignalR(options =>
{
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
    options.KeepAliveInterval    = TimeSpan.FromSeconds(15);
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(30);
});

// ── Realtime: SensorData state (singleton, Blazor components read from this) ──
builder.Services.AddSingleton<SensorDataState>();
builder.Services.AddSingleton<AlertState>();
builder.Services.AddScoped<PanelAlertReader>();
builder.Services.AddHostedService<FieldAlertHistoryLoader>();

// ── Redis Pub/Sub subscriber — panel connects directly to Redis, no portal dep ─
//
//    Redis (timeseries.updated)
//      → PanelRealtimeForwarder.HandleAsync
//      → SensorDataState.Update
//      → Blazor components re-render
//
//    Redis:Enabled = false  →  subscriber is a no-op (useful for dev without Redis)
builder.Services.AddRedisRealtimeSubscriber<PanelRealtimeForwarder>(builder.Configuration);

// ── Repositories & Use Cases ───────────────────────────────────────────────────
builder.Services.AddScoped<IStructureRepository, StructureHttpRepository>();
builder.Services.AddScoped<IStructureSimulationClient, StructureSimulationHttpClient>();
builder.Services.AddScoped<IMediaSimulationClient, MediaSimulationHttpClient>();
builder.Services.AddScoped<IMediaArchiveClient, MediaArchiveHttpClient>();
builder.Services.AddScoped<ILiveCameraClient, LiveCameraHttpClient>();
builder.Services.AddScoped<ISensorRepository, SensorHttpRepository>();
builder.Services.AddScoped<ITimeseriesRepository, TimeseriesRepository>();
builder.Services.AddScoped<StructureUseCases>();
builder.Services.AddScoped<SensorDashboardUseCases>();
// ── Workspace — Docker API üzerinden Edge Service'e bağlanır ──────────────────
// IEdgeWorkspaceClient → edge-api (container lifecycle)
// IWorkspaceClient     → timeseries-api (workspace_data JSONB kayıt)
builder.Services.AddScoped<IEdgeWorkspaceClient, EdgeWorkspaceClient>();
builder.Services.AddScoped<IWorkspaceClient, WorkspaceHttpClient>();
builder.Services.AddScoped<WorkspaceUseCases>();
builder.Services.AddScoped<KtuDeYasPortal.Panel.Infrastructure.Persistence.AlertRuleHttpRepository>();

// ── App pipeline ───────────────────────────────────────────────────────────────
var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseAuthentication();
app.Use(async (ctx, next) =>
{
    if (HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Path == "/")
    {
        ctx.Response.Redirect("/structures");
        return;
    }
    await next();
});
app.UseAuthorization();
app.UseAntiforgery();
app.MapStaticAssets().AllowAnonymous();

app.MapHub<SensorHub>(SensorHub.HubPath);

app.MapGet("/media-preview/{fileName}", (string fileName, IConfiguration configuration) =>
{
    var safeName = Path.GetFileName(fileName);
    var tempRoot = configuration["MediaSimulation:UploadTempRoot"]
                ?? Path.Combine(Path.GetTempPath(), "ktu-de-yas-media");
    var path = Path.Combine(tempRoot, safeName);
    if (!System.IO.File.Exists(path)) return Results.NotFound();
    return Results.File(path, GetMediaPreviewContentType(path), fileDownloadName: safeName);
}).RequireAuthorization("platform.admin");

app.MapInstitutionalBackground();
app.MapPanelModelContent();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

static string GetMediaPreviewContentType(string path) =>
    Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png"            => "image/png",
        ".gif"            => "image/gif",
        ".webp"           => "image/webp",
        ".mp4"            => "video/mp4",
        ".webm"           => "video/webm",
        ".mov"            => "video/quicktime",
        _                 => "application/octet-stream"
    };
