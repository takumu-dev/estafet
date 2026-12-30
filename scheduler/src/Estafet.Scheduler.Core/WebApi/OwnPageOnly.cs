using Microsoft.AspNetCore.Http;

namespace Estafet.Scheduler.WebApi;

/// <summary>Protects the API from other web sites that are open in the same browser. The API can change a
/// run, and it has no users, because only this computer can reach it.</summary>
internal static class OwnPageOnly
{
    /// <summary>Refuses each request of a page that does not come from this server. A browser always sends
    /// the address of the page with a request that can change something.</summary>
    /// <param name="app">The web server, after the check of the host name.</param>
    public static IApplicationBuilder UseOwnPageOnly(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            HttpRequest request = context.Request;
            // No other page can show this one in a frame, and take the clicks of a person.
            context.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            string origin = request.Headers.Origin.ToString();
            if (origin.Length > 0 && origin != $"{request.Scheme}://{request.Host}")
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsync("The request comes from a different web site.");
                return;
            }

            await next(context);
        });
}
