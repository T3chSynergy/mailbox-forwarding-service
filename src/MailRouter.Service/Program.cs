using MailRouter.Core.Ai;
using MailRouter.Core.Routing;
using MailRouter.Infrastructure.Ai;
using MailRouter.Infrastructure.Application;
using MailRouter.Infrastructure.Configuration;
using MailRouter.Infrastructure.Mail;
using MailRouter.Infrastructure.Persistence;
using MailRouter.Infrastructure.Processing;
using MailRouter.Service;
using MailRouter.Service.Components;
using MailRouter.Service.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

// Hilfsbefehl: Zugangsdaten für appsettings.json verschlüsseln (DPAPI, nur auf dem Zielserver gültig).
//   MailRouter.Service.exe protect "geheimes Passwort"
if (args.Length == 2 && args[0] == "protect")
{
    Console.WriteLine(SecretProtectors.Create(machineScope: true).Protect(args[1]));
    return;
}

var builder = WebApplication.CreateBuilder(args);

// Datenordner (Datenbank, Schlüssel, Konfiguration des Servers), getrennt vom Programmordner.
var dataDirectory = DataPaths.ResolveDataDirectory(
    builder.Configuration[DataPaths.ConfigurationKey], builder.Environment.ContentRootPath, builder.Environment.IsDevelopment());
Directory.CreateDirectory(dataDirectory);
DataDirectorySettings.Use(builder.Configuration, dataDirectory, builder.Environment.ContentRootPath);

builder.Services.AddWindowsService(o => o.ServiceName = "MailRouter");
if (OperatingSystem.IsWindows())
{
    WindowsLogging.UseEventLogSource(builder.Services, "MailRouter");
}

var options = builder.Configuration.GetSection(MailRouterOptions.SectionName).Get<MailRouterOptions>() ?? new MailRouterOptions();
builder.Services.Configure<MailRouterOptions>(builder.Configuration.GetSection(MailRouterOptions.SectionName));
builder.Services.Configure<WebOptions>(builder.Configuration.GetSection(WebOptions.SectionName));

builder.Services.AddSingleton(SecretProtectors.Create(machineScope: true));
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddDbContextFactory<MailRouterDbContext>(db =>
    db.UseSqlite(DataPaths.ResolveConnectionString(builder.Configuration.GetConnectionString("MailRouter"), dataDirectory)));

// Verarbeitung
builder.Services.AddSingleton(sp => options.Ai.ToOptions(sp.GetRequiredService<ISecretProtector>()));
builder.Services.AddHttpClient<IAiAnswerProvider, OpenAiCompatibleAnswerProvider>(c => c.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(options.Ai.CreateHttpHandler);
builder.Services.AddTransient<RoutingEngine>();
builder.Services.AddSingleton(options.Smtp);
builder.Services.AddSingleton<IMailRedirector, SmtpRedirector>();
builder.Services.AddSingleton<IMailSourceFactory, ImapMailSourceFactory>();
builder.Services.AddTransient<MailboxProcessor>();
builder.Services.AddTransient<RetentionCleaner>();
builder.Services.AddTransient<MailboxStore>();
if (options.WorkerEnabled)
{
    builder.Services.AddHostedService<PollingWorker>();
}

// Weboberfläche
var webOptions = builder.Configuration.GetSection(WebOptions.SectionName).Get<WebOptions>() ?? new WebOptions();
WebEndpoints.Configure(builder, webOptions);
builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);
_ = builder.Environment.IsDevelopment() && webOptions.DevUser is not null
    ? builder.Services.AddAuthentication(DevAuthenticationHandler.SchemeName)
        .AddScheme<AuthenticationSchemeOptions, DevAuthenticationHandler>(DevAuthenticationHandler.SchemeName, null)
    : builder.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate();
builder.Services.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy);

// Schlüssel für Sitzungs- und Formularschutz im Datenordner, damit sie Neustarts überstehen.
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("MailRouter")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDirectory, "keys")));
if (OperatingSystem.IsWindows())
{
    dataProtection.ProtectKeysWithDpapi(protectToLocalMachine: true);
}

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddTransient<AccessService>();
builder.Services.AddTransient<MailboxService>();
builder.Services.AddTransient<AdminService>();
builder.Services.AddTransient<ConnectionTestService>();
builder.Services.AddScoped<CurrentUser>();

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<MailRouterDbContext>>();
    await using (var db = await dbFactory.CreateDbContextAsync())
    {
        await db.Database.MigrateAsync();
    }

    await scope.ServiceProvider.GetRequiredService<MailboxStore>().ImportFromConfigurationAsync(options, CancellationToken.None);
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/fehler", createScopeForErrors: true);
    app.UseHsts();
}

// Schutz gegen Einbetten in fremde Seiten (Clickjacking) und MIME-Sniffing. Die Kopfzeile
// „Content-Security-Policy: frame-ancestors“ setzt Blazor selbst (siehe MapRazorComponents unten).
app.Use((context, next) =>
{
    var headers = context.Response.Headers;
    headers.XFrameOptions = "DENY";
    headers.XContentTypeOptions = "nosniff";
    return next(context);
});

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode(o => o.ContentSecurityFrameAncestorsPolicy = "'none'");

await app.RunAsync();

/// <summary>Einstiegspunkt; öffentlich für die Tests der Weboberfläche.</summary>
public partial class Program;
