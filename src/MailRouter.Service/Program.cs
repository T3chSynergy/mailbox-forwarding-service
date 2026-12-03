using MailRouter.Core.Ai;
using MailRouter.Core.Routing;
using MailRouter.Infrastructure.Ai;
using MailRouter.Infrastructure.Configuration;
using MailRouter.Infrastructure.Mail;
using MailRouter.Infrastructure.Persistence;
using MailRouter.Infrastructure.Processing;
using MailRouter.Service;
using Microsoft.EntityFrameworkCore;

// Hilfsbefehl: Zugangsdaten für appsettings.json verschlüsseln (DPAPI, nur auf dem Zielserver gültig).
//   MailRouter.Service.exe protect "geheimes Passwort"
if (args.Length == 2 && args[0] == "protect")
{
    Console.WriteLine(SecretProtectors.Create(machineScope: true).Protect(args[1]));
    return;
}

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "MailRouter");
if (OperatingSystem.IsWindows())
{
    WindowsLogging.UseEventLogSource(builder.Services, "MailRouter");
}

var options = builder.Configuration.GetSection(MailRouterOptions.SectionName).Get<MailRouterOptions>() ?? new MailRouterOptions();
builder.Services.Configure<MailRouterOptions>(builder.Configuration.GetSection(MailRouterOptions.SectionName));

var secretProtector = SecretProtectors.Create(machineScope: true);
builder.Services.AddSingleton(secretProtector);
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddDbContextFactory<MailRouterDbContext>(db =>
    db.UseSqlite(builder.Configuration.GetConnectionString("MailRouter") ?? "Data Source=mailrouter.db"));

builder.Services.AddSingleton(options.Ai.ToOptions(secretProtector));
builder.Services.AddHttpClient<IAiAnswerProvider, OpenAiCompatibleAnswerProvider>(c => c.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddTransient<RoutingEngine>();

builder.Services.AddSingleton(options.Smtp);
builder.Services.AddSingleton<IMailRedirector, SmtpRedirector>();
builder.Services.AddSingleton<IMailSourceFactory, ImapMailSourceFactory>();
builder.Services.AddTransient<MailboxProcessor>();
builder.Services.AddTransient<RetentionCleaner>();

builder.Services.AddHostedService<PollingWorker>();

var host = builder.Build();

await using (var scope = host.Services.CreateAsyncScope())
{
    var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<MailRouterDbContext>>();
    await using var db = await dbFactory.CreateDbContextAsync();
    await db.Database.MigrateAsync();
}

await host.RunAsync();
