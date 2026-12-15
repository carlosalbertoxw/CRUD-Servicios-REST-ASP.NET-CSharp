using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NotesApi.Web;

namespace NotesApi.UnitTests;

public class HttpsEnforcementMiddlewareTests
{
    private static readonly IReadOnlyList<string> _allowedHosts = ["api.example.com"];

    private static async Task<(HttpContext Context, bool NextCalled)> InvokeAsync(
        string scheme, string host, string path, string query = "")
    {
        var services = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Scheme = scheme;
        context.Request.Host = new HostString(host);
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(query);
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        var middleware = new HttpsEnforcementMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, _allowedHosts);

        await middleware.InvokeAsync(context, services.GetRequiredService<IProblemDetailsService>());
        return (context, nextCalled);
    }

    [Fact]
    public async Task Http_ConHostPermitido_RedirigeConPermanentRedirectConservandoRutaYQuery()
    {
        var (context, nextCalled) = await InvokeAsync("http", "api.example.com", "/api/notes", "?pageSize=5");

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status308PermanentRedirect, context.Response.StatusCode);
        Assert.Equal("https://api.example.com/api/notes?pageSize=5", context.Response.Headers.Location);
    }

    [Fact]
    public async Task Http_ElHostDeLaRedireccionSaleDeLaConfiguracion()
    {
        var (context, _) = await InvokeAsync("http", "API.EXAMPLE.COM", "/api/notes");

        Assert.Equal("https://api.example.com/api/notes", context.Response.Headers.Location);
    }

    [Fact]
    public async Task Http_ConHostFueraDeLaLista_Devuelve400SinRedirigir()
    {
        var (context, nextCalled) = await InvokeAsync("http", "evil.example", "/api/notes");

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        Assert.False(context.Response.Headers.ContainsKey("Location"));
        Assert.StartsWith("application/problem+json", context.Response.ContentType);
    }

    [Fact]
    public async Task Http_SinHostsConfigurados_Devuelve400()
    {
        var services = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("api.example.com");
        context.Request.Path = "/api/notes";
        var middleware = new HttpsEnforcementMiddleware(_ => Task.CompletedTask,
            HttpsEnforcementMiddleware.ParseAllowedHosts(null));

        await middleware.InvokeAsync(context, services.GetRequiredService<IProblemDetailsService>());

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task HealthChecks_PorHttp_NoSeRedirigen(string path)
    {
        var (context, nextCalled) = await InvokeAsync("http", "10.0.0.5", path);

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task Https_ContinuaSinRedirigir()
    {
        var (_, nextCalled) = await InvokeAsync("https", "api.example.com", "/api/notes");

        Assert.True(nextCalled);
    }

    [Fact]
    public void ParseAllowedHosts_SeparaPorComasYDescartaVacios()
    {
        Assert.Equal(["a.example.com", "b.example.com"],
            HttpsEnforcementMiddleware.ParseAllowedHosts(" a.example.com, ,b.example.com "));
    }
}
