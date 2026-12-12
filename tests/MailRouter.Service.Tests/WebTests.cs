using System.Net;
using MailRouter.Core.Model;
using MailRouter.Service.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MailRouter.Service.Tests;

/// <summary>Startet den Dienst im Testhost (ohne Abholung, mit eigener SQLite-Datei).</summary>
public sealed class WebFactory : WebApplicationFactory<Program>
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"mailrouter-test-{Guid.NewGuid():N}.db");

    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), $"mailrouter-test-{Guid.NewGuid():N}");

    public string Environment { get; init; } = "Production";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environment);
        builder.UseSetting("MailRouter:WorkerEnabled", "false");
        builder.UseSetting("Urls", "http://127.0.0.1:0");
        builder.UseSetting("DataDirectory", _dataDirectory);
        builder.UseSetting("ConnectionStrings:MailRouter", $"Data Source={_dbPath};Pooling=false");
        builder.UseSetting("Web:DevUser:Name", "DEV\\test");
        builder.UseSetting("Web:DevUser:Groups:0", "DOMAENE\\MailRouter-Admins");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        File.Delete(_dbPath);
        if (Directory.Exists(_dataDirectory))
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
    }
}

public sealed class WebTests
{
    [Fact]
    public async Task WithoutWindowsLogin_RequestIsChallenged()
    {
        // Negotiate braucht Kestrel, der Testserver im Arbeitsspeicher reicht dafür nicht.
        await using var factory = new WebFactory();
        factory.UseKestrel(0);
        factory.StartServer();
        var address = factory.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses.First();
        using var client = new HttpClient { BaseAddress = new Uri(address.Replace("[::]", "localhost", StringComparison.Ordinal).Replace("0.0.0.0", "localhost", StringComparison.Ordinal)) };

        using var response = await client.GetAsync(new Uri("/", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("Negotiate", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/protokoll")]
    [InlineData("/aenderungen")]
    [InlineData("/admin")]
    [InlineData("/postfaecher/1")]
    [InlineData("/postfaecher/1/regeln/neu")]
    [InlineData("/admin/postfaecher/neu")]
    public async Task Pages_RenderForAdmin(string path)
    {
        await using var factory = new WebFactory { Environment = "Development" };
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);
        var html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("MailRouter", html, StringComparison.Ordinal);
        Assert.Contains("blazor.web.js", html, StringComparison.Ordinal);
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public void DataDirectorySettings_ReplaceProgramFolderSettings_ButNotEnvironment()
    {
        var root = Directory.CreateTempSubdirectory("mailrouter-root-").FullName;
        var data = Directory.CreateTempSubdirectory("mailrouter-data-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "appsettings.json"), """{ "A": "programm", "NurProgramm": "x", "C": "programm" }""");
            var configuration = new ConfigurationManager();
            configuration.SetBasePath(root);
            configuration.AddJsonFile("appsettings.json");
            configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["C"] = "umgebung" });

            Assert.False(DataDirectorySettings.Use(configuration, data, root));
            File.WriteAllText(Path.Combine(data, "appsettings.json"), """{ "A": "daten", "C": "daten" }""");
            Assert.True(DataDirectorySettings.Use(configuration, data, root));

            Assert.Equal("daten", configuration["A"]);
            Assert.Null(configuration["NurProgramm"]);
            Assert.Equal("umgebung", configuration["C"]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(data, recursive: true);
        }
    }

    [Fact]
    public void Endpoints_RequireCertificate_UnlessHttpIsAllowed()
    {
        var empty = new ConfigurationBuilder().Build();
        var urls = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Urls"] = "http://localhost:5080" }).Build();

        var error = Assert.Throws<InvalidOperationException>(() => WebEndpoints.Decide(empty, new WebOptions()));
        Assert.Contains("Web:CertificateThumbprint", error.Message, StringComparison.Ordinal);
        Assert.Equal(EndpointMode.Http, WebEndpoints.Decide(empty, new WebOptions { AllowHttp = true }));
        Assert.Equal(EndpointMode.Https, WebEndpoints.Decide(empty, new WebOptions { CertificateThumbprint = "ab12", AllowHttp = true }));
        Assert.Equal(EndpointMode.Configured, WebEndpoints.Decide(urls, new WebOptions()));
        Assert.Equal("3A1F00BC", WebEndpoints.NormalizeThumbprint("\u200e3a 1f 00 bc"));
    }

    [Fact]
    public void RuleEditModel_BuildsRuleWithLetterMappings()
    {
        var model = new RuleEditModel { Name = " Anträge ", UsesAi = true, Prompt = "Anfangsbuchstabe?", AnswerType = AiAnswerType.Letter };
        model.Conditions.Add(new ConditionEdit { Field = ConditionField.Subject, Value = " Antrag " });
        model.Mappings.Add(new MappingEdit { MatchKind = AnswerMatchKind.LetterRange, Value = "A-C", Targets = "abc@example.org; zwei@example.org" });
        model.AddLetterMappings("sachbearbeiter-{buchstabe}@example.org");

        var rule = model.ToRule();

        Assert.Equal("Anträge", rule.Name);
        Assert.Equal("Antrag", rule.Conditions.Single().Value);
        Assert.Equal(["abc@example.org", "zwei@example.org"], rule.Mappings[0].Targets);
        Assert.Equal(27, rule.Mappings.Count);
        Assert.Equal("sachbearbeiter-k@example.org", rule.Mappings.Single(m => m.Value == "K").Targets.Single());
        Assert.Empty(rule.Targets);

        var back = RuleEditModel.From(rule);
        Assert.True(back.UsesAi);
        Assert.Equal(27, back.Mappings.Count);
    }

    [Fact]
    public void RuleEditModel_FixedTargets_IgnoreAiFields()
    {
        var model = new RuleEditModel { Name = "Rechnungen", Prompt = "egal", Targets = "a@example.org\nb@example.org" };

        var rule = model.ToRule();

        Assert.Null(rule.AiQuestion);
        Assert.Equal(["a@example.org", "b@example.org"], rule.Targets);
    }
}
