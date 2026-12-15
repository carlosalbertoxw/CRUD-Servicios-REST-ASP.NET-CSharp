using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace NotesApi.Web;

/// <summary>
/// Fuera de Development solo se atiende por HTTPS (TLS terminado en el reverse
/// proxy; el esquema real llega por X-Forwarded-Proto). Una petición HTTP se
/// redirige con 308 al mismo recurso en HTTPS, pero solo hacia un host de
/// Security:AllowedHosts: el Host lo envía el cliente y construir el Location
/// con él sin validarlo permitiría un open redirect. Con otro host responde 400.
/// Los health checks quedan exentos: el orquestador los sondea por HTTP y
/// apuntando a la IP del contenedor.
/// </summary>
public sealed class HttpsEnforcementMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IReadOnlyList<string> _allowedHosts;

    public HttpsEnforcementMiddleware(RequestDelegate next, IReadOnlyList<string> allowedHosts)
    {
        _next = next;
        _allowedHosts = allowedHosts;
    }

    public async Task InvokeAsync(HttpContext context, IProblemDetailsService problemDetails)
    {
        var request = context.Request;
        if (request.IsHttps || request.Path.StartsWithSegments("/health"))
        {
            await _next(context);
            return;
        }

        // Se usa el valor de la configuración, no el que envió el cliente.
        var host = _allowedHosts.FirstOrDefault(
            allowed => string.Equals(allowed, request.Host.Host, StringComparison.OrdinalIgnoreCase));
        if (host is null)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await problemDetails.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = context,
                ProblemDetails = new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Host no permitido.",
                    Detail = "Usa HTTPS con un host válido.",
                },
            });
            return;
        }

        context.Response.StatusCode = StatusCodes.Status308PermanentRedirect;
        context.Response.Headers.Location = UriHelper.BuildAbsolute(
            "https", new HostString(host), request.PathBase, request.Path, request.QueryString);
    }

    /// <summary>Lee Security:AllowedHosts (hosts separados por comas).</summary>
    public static IReadOnlyList<string> ParseAllowedHosts(string? value) =>
        (value ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}
