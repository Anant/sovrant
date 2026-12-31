namespace Sovrant.Web.Services;

/// <summary>While connected to a server: a page that can't get its data says so, instead of coming up empty.</summary>
internal static class ServerUnreachable
{
    private const string Page = """
        <!DOCTYPE html>
        <html lang="en">
        <head><meta charset="utf-8" /><title>Can't reach the server</title><link rel="stylesheet" href="/css/sovrant.css" /></head>
        <body>
        <div style="max-width: 520px; margin: 18vh auto; padding: 0 24px; text-align: center">
            <h1>Can't reach the server</h1>
            <p style="margin: 12px 0 24px; line-height: 1.5">Sovrant is connected to a server that isn't answering. Check your network, or ask whoever runs the server, then try again.</p>
            <a class="btn btn-primary" style="text-decoration: none" href="">Try again</a>
        </div>
        </body>
        </html>
        """;

    internal static async Task HandleAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        try
        {
            await next(context).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is null && !context.Response.HasStarted)
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ServerUnreachable))
                .LogWarning(ex, "The server did not answer");
            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(Page, context.RequestAborted).ConfigureAwait(false);
        }
    }
}
