using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace NotesApi.Tests;

/// <summary>
/// Comportamiento del pipeline que depende de la configuración: modo producción
/// (HTTPS, HSTS, cabeceras) y rate limiting. Cada prueba arranca su propia
/// instancia de la API sobre la BD compartida de <see cref="NotesApiFactory"/>.
/// </summary>
public class PipelineTests : IClassFixture<NotesApiFactory>
{
    private readonly NotesApiFactory _factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public PipelineTests(NotesApiFactory factory)
    {
        _factory = factory;
    }

    private WebApplicationFactory<Program> Production() => _factory.WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Production");
        builder.UseSetting("Security:AllowedHosts", "api.example.com");
    });

    private static HttpClient CreateClient(WebApplicationFactory<Program> factory, string baseAddress) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(baseAddress),
            AllowAutoRedirect = false,
        });

    [Fact]
    public async Task Produccion_HttpConHostPermitido_RedirigeAHttps()
    {
        await using var factory = Production();
        using var client = CreateClient(factory, "http://api.example.com");

        var response = await client.GetAsync("/api/notes?pageSize=5", Ct);

        Assert.Equal(HttpStatusCode.PermanentRedirect, response.StatusCode);
        Assert.Equal("https://api.example.com/api/notes?pageSize=5", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task Produccion_HttpConOtroHost_Devuelve400SinRedirigir()
    {
        await using var factory = Production();
        using var client = CreateClient(factory, "http://evil.example");

        var response = await client.GetAsync("/api/notes", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Produccion_HealthChecksPorHttp_NoSeRedirigen()
    {
        await using var factory = Production();
        using var client = CreateClient(factory, "http://10.0.0.5");

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready", Ct)).StatusCode);
    }

    [Fact]
    public async Task Produccion_PorHttps_AtiendeConHsts()
    {
        await using var factory = Production();
        using var client = CreateClient(factory, "https://api.example.com");
        client.DefaultRequestHeaders.Add("X-Api-Key", NotesApiFactory.ValidApiKey);

        var response = await client.GetAsync("/api/notes", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("max-age=31536000; includeSubDomains",
            response.Headers.GetValues("Strict-Transport-Security").Single());
    }

    [Fact]
    public async Task RateLimiting_AlSuperarElLimite_Devuelve429ConRetryAfter()
    {
        await using var factory = _factory.WithWebHostBuilder(builder =>
            builder.UseSetting("RateLimiting:PermitLimit", "2"));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", NotesApiFactory.ValidApiKey);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/notes", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/notes", Ct)).StatusCode);
        var limited = await client.GetAsync("/api/notes", Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        var retryAfter = int.Parse(limited.Headers.GetValues("Retry-After").Single(), CultureInfo.InvariantCulture);
        Assert.InRange(retryAfter, 1, 60);

        // Los health checks no consumen cuota: siguen respondiendo.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", Ct)).StatusCode);
    }
}
