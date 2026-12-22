using System.Diagnostics;

namespace Checkme.API;

/// <summary>
/// One structured log entry per request (category <c>Checkme.API.Requests</c>): method, route template,
/// status code, elapsed milliseconds and trace id. It deliberately leaves out everything that could carry list
/// contents or grant access to a list or store: the raw path (their IDs act as access keys), the query string, headers
/// and bodies. Requests that match no endpoint are logged with the route <c>-</c>.
/// </summary>
public static partial class RequestLogging
{
    public const string Category = "Checkme.API.Requests";

    /// <summary>Add first, so the entry carries the status code that error handling finally wrote.</summary>
    public static IApplicationBuilder UseCheckmeRequestLogging(this IApplicationBuilder app)
    {
        var logger = app.ApplicationServices.GetRequiredService<ILoggerFactory>().CreateLogger(Category);
        return app.Use(async (context, next) =>
        {
            var started = Stopwatch.GetTimestamp();
            var failed = false;
            try
            {
                await next(context);
            }
            catch
            {
                failed = true;
                throw;
            }
            finally
            {
                var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "-";
                var status = failed && !context.Response.HasStarted
                    ? StatusCodes.Status500InternalServerError
                    : context.Response.StatusCode;
                var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                LogRequest(logger, context.Request.Method, route, status, Math.Round(elapsed, 1), context.TraceIdentifier);
            }
        });
    }

    [LoggerMessage(EventId = 1, EventName = "Request", Level = LogLevel.Information,
        Message = "{Method} {Route} -> {StatusCode} in {ElapsedMs} ms (trace {TraceId})")]
    private static partial void LogRequest(
        ILogger logger, string method, string route, int statusCode, double elapsedMs, string traceId);
}
