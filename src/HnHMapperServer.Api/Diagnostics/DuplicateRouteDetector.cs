using Microsoft.AspNetCore.Routing.Patterns;

namespace HnHMapperServer.Api.Diagnostics;

/// <summary>
/// Finds routes registered more than once for the same HTTP method. ASP.NET Core does not reject them at start-up: it
/// answers every request to such a route with a 500 (AmbiguousMatchException), which is how
/// GET /api/tenants/{tenantId}/audit-logs stayed broken while being mapped in both AuditEndpoints and
/// TenantAdminEndpoints. Program.cs runs this once after mapping and logs each duplicate as an Error.
/// </summary>
internal static class DuplicateRouteDetector
{
    /// <summary>One duplicated (method, route) with the display names of every endpoint registered for it.</summary>
    internal sealed record DuplicateRoute(string Method, string Route, IReadOnlyList<string> Endpoints);

    internal static IReadOnlyList<DuplicateRoute> Find(IEnumerable<Endpoint> endpoints)
    {
        var byKey = new Dictionary<(string Method, string Shape, int Order), List<RouteEndpoint>>();
        foreach (var endpoint in endpoints.OfType<RouteEndpoint>())
        {
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
            var shape = Shape(endpoint.RoutePattern);
            // No method metadata = matches every method; it collides with all of them, which "*" stands for.
            foreach (var method in methods is { Count: > 0 } ? methods : ["*"])
            {
                var key = (method.ToUpperInvariant(), shape, endpoint.Order);
                if (!byKey.TryGetValue(key, out var list))
                {
                    byKey[key] = list = [];
                }
                list.Add(endpoint);
            }
        }

        return byKey
            .Where(kv => kv.Value.Count > 1)
            .Select(kv => new DuplicateRoute(
                kv.Key.Method,
                kv.Value[0].RoutePattern.RawText ?? kv.Key.Shape,
                kv.Value.Select(e => e.DisplayName ?? "(unnamed)").ToList()))
            .OrderBy(d => d.Route, StringComparer.Ordinal)
            .ThenBy(d => d.Method, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The route's matching shape: literals lower-cased (routing compares them case-insensitively), parameters reduced
    /// to their kind and constraints, so "/maps/{id}" and "/maps/{mapId}" are recognised as the same route.
    /// </summary>
    private static string Shape(RoutePattern pattern)
    {
        var segments = pattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
        {
            RoutePatternLiteralPart literal => literal.Content.ToLowerInvariant(),
            RoutePatternSeparatorPart separator => separator.Content,
            RoutePatternParameterPart parameter =>
                "{" + (parameter.IsCatchAll ? "*" : "") + (parameter.IsOptional ? "?" : "")
                + string.Join(":", parameter.ParameterPolicies.Select(p => p.Content)) + "}",
            _ => "?"
        })));
        return "/" + string.Join("/", segments);
    }
}
