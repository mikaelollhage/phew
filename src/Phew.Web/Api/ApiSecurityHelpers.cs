namespace Phew.Web.Api;

public static class ApiSecurityHelpers
{
    public static void SetNoStoreHeaders(HttpResponse response)
    {
        response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        response.Headers.Pragma = "no-cache";
        response.Headers.Expires = "0";
    }

    public static bool IsSameOriginOrNonBrowserRequest(HttpRequest request)
    {
        if (request.Headers.TryGetValue("Sec-Fetch-Site", out var secFetchSite))
        {
            var value = secFetchSite.ToString().Trim();
            if (string.Equals(value, "cross-site", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (request.Headers.TryGetValue("Origin", out var originValues))
        {
            var origin = originValues.ToString().Trim();
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri) ||
                (!string.Equals(originUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(originUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            if (!request.Host.HasValue)
            {
                return false;
            }

            if (!string.Equals(originUri.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (request.Host.Port.HasValue)
            {
                if (originUri.Port != request.Host.Port.Value)
                {
                    return false;
                }
            }
            else if (!originUri.IsDefaultPort)
            {
                return false;
            }
        }

        return true;
    }

    public static RouteHandlerBuilder RequireSameOrigin(this RouteHandlerBuilder builder)
    {
        return builder.AddEndpointFilter(async (context, next) =>
        {
            SetNoStoreHeaders(context.HttpContext.Response);
            if (!IsSameOriginOrNonBrowserRequest(context.HttpContext.Request))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            return await next(context);
        });
    }
}
