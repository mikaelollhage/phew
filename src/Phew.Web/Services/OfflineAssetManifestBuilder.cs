using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Phew.Web.Services;

public sealed record OfflineAssetEntry(string Url, string Hash);

public sealed record OfflineAssetManifest(
    string Version,
    IReadOnlyList<OfflineAssetEntry> Assets,
    string JavaScriptContent);

/// <summary>
/// Derives the Service Worker precache asset manifest (<c>/service-worker-assets.js</c>)
/// directly from ASP.NET Core's published <c>Phew.Web.staticwebassets.endpoints.json</c>
/// metadata so that all Blazor WebAssembly runtime files and third-party Razor Class Library
/// JavaScript isolation modules (e.g. Fluent UI <c>_content/**/*.razor.js</c>) and scoped CSS
/// bundles are precached automatically without maintaining a manual file list.
/// </summary>
public static class OfflineAssetManifestBuilder
{
    private static readonly HashSet<string> AllowedContentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".js", ".mjs", ".css", ".svg", ".png", ".webp", ".woff", ".woff2", ".json"
    };

    private static readonly HashSet<string> AllowedFrameworkExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".js", ".mjs", ".wasm", ".dat", ".json"
    };

    private static readonly HashSet<string> ExcludedFrameworkRoutes = new(StringComparer.OrdinalIgnoreCase)
    {
        "_framework/blazor.server.js",
        "_framework/blazor.web.js"
    };

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public static OfflineAssetManifest Build(string? endpointsManifestPath, string? webRootPath)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(endpointsManifestPath) && File.Exists(endpointsManifestPath))
        {
            using var stream = File.OpenRead(endpointsManifestPath);
            using var doc = JsonDocument.Parse(stream);
            CollectFromEndpointsDocument(doc.RootElement, entries);
        }

        // Supplement from physical wwwroot/_content, wwwroot/_framework, and static illustrations if endpoints manifest
        // was unavailable or omitted physical files (e.g. non-published dev runs).
        if (!string.IsNullOrWhiteSpace(webRootPath) && Directory.Exists(webRootPath))
        {
            CollectMissingFromDisk(webRootPath, "_content", entries);
            CollectMissingFromDisk(webRootPath, "_framework", entries);
            CollectMissingFromDisk(webRootPath, "images/illustrations", entries);
        }

        var sortedAssets = entries
            .OrderBy(kvp => kvp.Key, StringComparer.Ordinal)
            .Select(kvp => new OfflineAssetEntry(kvp.Key, kvp.Value))
            .ToList();

        var version = ComputeManifestVersion(sortedAssets);
        var jsContent = RenderJavaScript(version, sortedAssets);

        return new OfflineAssetManifest(version, sortedAssets, jsContent);
    }

    public static OfflineAssetManifest BuildFromEndpointsJson(string endpointsJson)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(endpointsJson);
        CollectFromEndpointsDocument(doc.RootElement, entries);

        var sortedAssets = entries
            .OrderBy(kvp => kvp.Key, StringComparer.Ordinal)
            .Select(kvp => new OfflineAssetEntry(kvp.Key, kvp.Value))
            .ToList();

        var version = ComputeManifestVersion(sortedAssets);
        var jsContent = RenderJavaScript(version, sortedAssets);

        return new OfflineAssetManifest(version, sortedAssets, jsContent);
    }

    private static void CollectFromEndpointsDocument(JsonElement root, Dictionary<string, string> entries)
    {
        if (!root.TryGetProperty("Endpoints", out var endpoints) || endpoints.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        // Group candidate base (uncompressed, no-selector) endpoints by AssetFile so we pick
        // each physical asset once using its canonical route (Route == AssetFile when available,
        // otherwise the non-fingerprinted route).
        var candidatesByAsset = new Dictionary<string, List<(string Route, string Integrity, bool HasFingerprint)>>(StringComparer.Ordinal);

        foreach (var endpoint in endpoints.EnumerateArray())
        {
            if (endpoint.TryGetProperty("Selectors", out var selectors) &&
                selectors.ValueKind == JsonValueKind.Array &&
                selectors.GetArrayLength() > 0)
            {
                continue;
            }

            var route = endpoint.TryGetProperty("Route", out var routeEl) ? routeEl.GetString() : null;
            var assetFile = endpoint.TryGetProperty("AssetFile", out var assetEl) ? assetEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(route) || string.IsNullOrWhiteSpace(assetFile))
            {
                continue;
            }

            route = route.TrimStart('/').Replace('\\', '/');
            assetFile = assetFile.TrimStart('/').Replace('\\', '/');

            if (IsCompressedArchive(route) || IsCompressedArchive(assetFile))
            {
                continue;
            }

            if (!ShouldIncludeRoute(route) && !ShouldIncludeRoute(assetFile))
            {
                continue;
            }

            var integrity = string.Empty;
            var hasFingerprint = false;
            if (endpoint.TryGetProperty("EndpointProperties", out var props) && props.ValueKind == JsonValueKind.Array)
            {
                foreach (var prop in props.EnumerateArray())
                {
                    var name = prop.TryGetProperty("Name", out var nameEl) ? nameEl.GetString() : null;
                    var value = prop.TryGetProperty("Value", out var valEl) ? valEl.GetString() : null;
                    if (string.Equals(name, "integrity", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(value))
                    {
                        integrity = value;
                    }
                    else if (string.Equals(name, "fingerprint", StringComparison.OrdinalIgnoreCase))
                    {
                        hasFingerprint = true;
                    }
                }
            }

            if (!candidatesByAsset.TryGetValue(assetFile, out var list))
            {
                list = [];
                candidatesByAsset[assetFile] = list;
            }

            list.Add((route, integrity, hasFingerprint));
        }

        foreach (var (assetFile, candidates) in candidatesByAsset)
        {
            // Prefer exact Route == AssetFile (matches physical published filename:
            // non-fingerprinted for Fluent UI *.razor.js, fingerprinted for *.bundle.scp.css & _framework/*.wasm).
            // Fall back to a non-fingerprinted route, then the first eligible route.
            var chosen = candidates.FirstOrDefault(c => string.Equals(c.Route, assetFile, StringComparison.Ordinal) && ShouldIncludeRoute(c.Route));
            if (string.IsNullOrEmpty(chosen.Route))
            {
                chosen = candidates.FirstOrDefault(c => !c.HasFingerprint && ShouldIncludeRoute(c.Route));
            }
            if (string.IsNullOrEmpty(chosen.Route))
            {
                chosen = candidates.FirstOrDefault(c => ShouldIncludeRoute(c.Route));
            }

            if (!string.IsNullOrEmpty(chosen.Route))
            {
                entries[chosen.Route] = chosen.Integrity;
            }
        }
    }

    private static void CollectMissingFromDisk(string webRootPath, string subFolder, Dictionary<string, string> entries)
    {
        var dirPath = Path.Combine(webRootPath, subFolder);
        if (!Directory.Exists(dirPath))
        {
            return;
        }

        foreach (var filePath in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(webRootPath, filePath).Replace('\\', '/');
            if (IsCompressedArchive(rel) || !ShouldIncludeRoute(rel) || entries.ContainsKey(rel))
            {
                continue;
            }

            var hash = "sha256-" + Convert.ToBase64String(SHA256.HashData(File.ReadAllBytes(filePath)));
            entries[rel] = hash;
        }
    }

    public static bool ShouldIncludeRoute(string route)
    {
        if (string.IsNullOrWhiteSpace(route))
        {
            return false;
        }

        var normalized = route.TrimStart('/').Replace('\\', '/');
        if (IsCompressedArchive(normalized))
        {
            return false;
        }

        if (string.Equals(normalized, "Phew.Web.modules.json", StringComparison.Ordinal))
        {
            return true;
        }

        var ext = Path.GetExtension(normalized);
        if (string.IsNullOrEmpty(ext))
        {
            return false;
        }

        if (normalized.StartsWith("_content/", StringComparison.Ordinal))
        {
            return AllowedContentExtensions.Contains(ext);
        }

        if (normalized.StartsWith("_framework/", StringComparison.Ordinal))
        {
            if (ExcludedFrameworkRoutes.Contains(normalized))
            {
                return false;
            }

            return AllowedFrameworkExtensions.Contains(ext);
        }

        if (normalized.StartsWith("images/illustrations/", StringComparison.Ordinal))
        {
            return string.Equals(ext, ".svg", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool IsCompressedArchive(string path) =>
        path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".br", StringComparison.OrdinalIgnoreCase);

    private static string ComputeManifestVersion(IReadOnlyList<OfflineAssetEntry> assets)
    {
        var sb = new StringBuilder();
        foreach (var asset in assets)
        {
            sb.Append(asset.Url).Append('=').Append(asset.Hash).Append('\n');
        }

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(digest)[..16].ToLowerInvariant();
    }

    private static string RenderJavaScript(string version, IReadOnlyList<OfflineAssetEntry> assets)
    {
        var payload = new
        {
            version,
            assets
        };
        var json = JsonSerializer.Serialize(payload, SerializerOptions);
        return $"self.assetsManifest = {json};\n";
    }
}
