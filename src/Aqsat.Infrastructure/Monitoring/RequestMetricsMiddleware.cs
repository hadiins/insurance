using System.Diagnostics;
using Microsoft.AspNetCore.Http;

namespace Aqsat.Infrastructure.Monitoring;

/// <summary>
/// Times every request and feeds the RequestMetricsAggregator — the APM panel's raw data. Runs
/// before the exception handler's terminal short-circuit is even possible... it wraps everything
/// after it, so a 500 from the GlobalExceptionHandler still lands here with its status code. Static
/// files and /health are included deliberately (transparent beats flattering).
/// </summary>
public sealed class RequestMetricsMiddleware(
    RequestDelegate next, RequestMetricsAggregator aggregator, TimeProvider timeProvider)
{
    public async Task InvokeAsync(HttpContext context)
    {
        // SignalR hub connections (and any WebSocket upgrade) are long-lived by design — a single
        // open socket can stay connected for hours. Timing the whole connection and feeding it into
        // the per-minute latency histogram inflates P95/P99 to the top bucket (5000 ms) and trips
        // the "تأخیر پاسخ بالا" alert even though no request is actually slow. The short HTTP
        // negotiate calls are still recorded (they are real, fast requests); only the long-lived
        // connection itself is skipped. See EndpointStats rows for /hubs/* for the smoking gun.
        var path = context.Request.Path.Value ?? string.Empty;
        var isLongLivedConnection =
            context.WebSockets.IsWebSocketRequest ||
            (path.StartsWith("/hubs/", StringComparison.OrdinalIgnoreCase) &&
             !path.Contains("/negotiate", StringComparison.OrdinalIgnoreCase));

        if (isLongLivedConnection)
        {
            await next(context);
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            await next(context);
        }
        finally
        {
            stopwatch.Stop();
            aggregator.Record(
                timeProvider.GetUtcNow(),
                RouteTemplate(context),
                context.Response.StatusCode,
                stopwatch.Elapsed.TotalMilliseconds);
        }
    }

    /// <summary>The route TEMPLATE, not the concrete URL — "/api/policies/{id}" for every policy, so
    /// per-endpoint cardinality stays at the number of routes no matter the traffic.</summary>
    private static string? RouteTemplate(HttpContext context)
    {
        var endpoint = context.GetEndpoint() as Microsoft.AspNetCore.Routing.RouteEndpoint;
        var pattern = endpoint?.RoutePattern.RawText;
        return string.IsNullOrEmpty(pattern) ? "(unmatched)" : pattern;
    }
}
