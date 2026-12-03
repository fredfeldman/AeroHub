namespace AeroHub.Api.Security;

/// <summary>
/// AeroHub is a local operator console. Browsers will happily send requests to
/// localhost from any website, so state-changing requests and the SignalR hub only
/// accept browser origins that are themselves served from the local machine.
/// Requests without an Origin header (curl, the .http file, tests) are not browser
/// cross-site requests and are allowed.
/// </summary>
public static class LocalOriginPolicy
{
    private static readonly HashSet<string> SafeMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        HttpMethods.Get,
        HttpMethods.Head,
        HttpMethods.Options,
    };

    public static bool IsAllowedOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)
            || !Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.AbsolutePath != "/")
        {
            return false;
        }

        return uri.IsLoopback && (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
            || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Returns true when the request must be rejected: it targets the hub or uses a
    /// state-changing method, and comes from a browser page on a non-local origin.
    /// </summary>
    public static bool ShouldReject(HttpRequest request)
    {
        var isHub = request.Path.StartsWithSegments("/hubs");

        if (!isHub && SafeMethods.Contains(request.Method))
        {
            return false;
        }

        if (request.Headers.TryGetValue("Origin", out var origin))
        {
            return !IsAllowedOrigin(origin.ToString());
        }

        // No Origin header: browsers still mark cross-site navigations/subresources.
        return request.Headers.TryGetValue("Sec-Fetch-Site", out var fetchSite)
            && string.Equals(fetchSite.ToString(), "cross-site", StringComparison.OrdinalIgnoreCase);
    }

    public static IApplicationBuilder UseLocalOriginPolicy(this IApplicationBuilder app)
    {
        return app.Use(async (context, next) =>
        {
            if (ShouldReject(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsync("Cross-origin request rejected.");
                return;
            }

            await next(context);
        });
    }
}
