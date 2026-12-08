using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Phew.Web.Services;

namespace Phew.Tests.Integration;

[Collection("IntegrationTests")]
public class OfflineAssetsServiceWorkerTests : IDisposable
{
    private readonly string _tempDataPath;

    public OfflineAssetsServiceWorkerTests()
    {
        _tempDataPath = Path.Combine(Path.GetTempPath(), $"phew_sw_assets_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(_tempDataPath, "images", "recipes"));
    }

    [Fact]
    public void OfflineAssetManifestBuilder_ShouldIncludeFluentIsolationModulesAndFrameworkAssets_AndExcludeNonRuntimeFiles()
    {
        const string sampleEndpointsJson = """
            {
              "Version": 1,
              "ManifestType": "Publish",
              "Endpoints": [
                {
                  "Route": "_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js",
                  "AssetFile": "_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js",
                  "Selectors": [],
                  "ResponseHeaders": [],
                  "EndpointProperties": [
                    { "Name": "integrity", "Value": "sha256-labelV1" }
                  ]
                },
                {
                  "Route": "_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.abc123.razor.js",
                  "AssetFile": "_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js",
                  "Selectors": [],
                  "ResponseHeaders": [],
                  "EndpointProperties": [
                    { "Name": "fingerprint", "Value": "abc123" },
                    { "Name": "integrity", "Value": "sha256-labelV1" }
                  ]
                },
                {
                  "Route": "_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js",
                  "AssetFile": "_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js.br",
                  "Selectors": [
                    { "Name": "Content-Encoding", "Value": "br" }
                  ],
                  "ResponseHeaders": [],
                  "EndpointProperties": []
                },
                {
                  "Route": "_content/Microsoft.FluentUI.AspNetCore.Components/Microsoft.FluentUI.AspNetCore.Components.ewdlgswx1m.bundle.scp.css",
                  "AssetFile": "_content/Microsoft.FluentUI.AspNetCore.Components/Microsoft.FluentUI.AspNetCore.Components.ewdlgswx1m.bundle.scp.css",
                  "Selectors": [],
                  "ResponseHeaders": [],
                  "EndpointProperties": [
                    { "Name": "fingerprint", "Value": "ewdlgswx1m" },
                    { "Name": "integrity", "Value": "sha256-cssV1" }
                  ]
                },
                {
                  "Route": "_content/Microsoft.FluentUI.AspNetCore.Components/Microsoft.FluentUI.AspNetCore.Components.lib.module.js.map",
                  "AssetFile": "_content/Microsoft.FluentUI.AspNetCore.Components/Microsoft.FluentUI.AspNetCore.Components.lib.module.js.map",
                  "Selectors": [],
                  "ResponseHeaders": [],
                  "EndpointProperties": []
                },
                {
                  "Route": "_content/Microsoft.FluentUI.AspNetCore.Components/Microsoft.FluentUI.AspNetCore.Components.lib.module.js.LEGAL.txt",
                  "AssetFile": "_content/Microsoft.FluentUI.AspNetCore.Components/Microsoft.FluentUI.AspNetCore.Components.lib.module.js.LEGAL.txt",
                  "Selectors": [],
                  "ResponseHeaders": [],
                  "EndpointProperties": []
                },
                {
                  "Route": "_framework/Phew.Client.abc123.wasm",
                  "AssetFile": "_framework/Phew.Client.abc123.wasm",
                  "Selectors": [],
                  "ResponseHeaders": [],
                  "EndpointProperties": [
                    { "Name": "integrity", "Value": "sha256-wasmV1" }
                  ]
                },
                {
                  "Route": "_framework/blazor.server.js",
                  "AssetFile": "_framework/blazor.server.js",
                  "Selectors": [],
                  "ResponseHeaders": [],
                  "EndpointProperties": []
                },
                {
                  "Route": "_framework/blazor.web.js",
                  "AssetFile": "_framework/blazor.web.js",
                  "Selectors": [],
                  "ResponseHeaders": [],
                  "EndpointProperties": []
                },
                {
                  "Route": "Phew.Web.modules.json",
                  "AssetFile": "Phew.Web.modules.json",
                  "Selectors": [],
                  "ResponseHeaders": [],
                  "EndpointProperties": [
                    { "Name": "integrity", "Value": "sha256-modV1" }
                  ]
                }
              ]
            }
            """;

        var manifestV1 = OfflineAssetManifestBuilder.BuildFromEndpointsJson(sampleEndpointsJson);

        manifestV1.Version.Should().HaveLength(16);
        manifestV1.Assets.Select(a => a.Url).Should().BeEquivalentTo([
            "Phew.Web.modules.json",
            "_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js",
            "_content/Microsoft.FluentUI.AspNetCore.Components/Microsoft.FluentUI.AspNetCore.Components.ewdlgswx1m.bundle.scp.css",
            "_framework/Phew.Client.abc123.wasm"
        ]);
        manifestV1.Assets.Should().NotContain(a => a.Url.EndsWith(".map", StringComparison.OrdinalIgnoreCase));
        manifestV1.Assets.Should().NotContain(a => a.Url.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
        manifestV1.Assets.Should().NotContain(a => a.Url.EndsWith(".br", StringComparison.OrdinalIgnoreCase));
        manifestV1.Assets.Should().NotContain(a => a.Url.Contains("blazor.server.js", StringComparison.OrdinalIgnoreCase));
        manifestV1.Assets.Should().NotContain(a => a.Url.Contains("blazor.web.js", StringComparison.OrdinalIgnoreCase));

        // Upgrading a dependency asset hash must produce a different manifest version
        var upgradedJson = sampleEndpointsJson.Replace("sha256-labelV1", "sha256-labelV2", StringComparison.Ordinal);
        var manifestV2 = OfflineAssetManifestBuilder.BuildFromEndpointsJson(upgradedJson);
        manifestV2.Version.Should().NotBe(manifestV1.Version);
    }

    [Fact]
    public async Task ProductionEnvironment_ServiceWorkerAssetsManifest_ShouldIncludeAndResolveAllFluentIsolationModules()
    {
        var prodDataPath = Path.Combine(_tempDataPath, "prod_sw_manifest");
        var previousEnv = Environment.GetEnvironmentVariable("Storage__DataPath");
        Environment.SetEnvironmentVariable("Storage__DataPath", prodDataPath);

        try
        {
            await using var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment("Production");
                });

            using var client = factory.CreateClient();

            // 1. Verify /service-worker-assets.js is served with no-store cache headers and valid manifest JSON
            using var manifestResponse = await client.GetAsync("/service-worker-assets.js");
            manifestResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            manifestResponse.Content.Headers.ContentType?.MediaType.Should().Contain("javascript");
            manifestResponse.Headers.CacheControl?.NoCache.Should().BeTrue();
            manifestResponse.Headers.CacheControl?.NoStore.Should().BeTrue();

            var manifestJs = await manifestResponse.Content.ReadAsStringAsync();
            var match = Regex.Match(manifestJs, @"^self\.assetsManifest\s*=\s*(\{.*\});\s*$", RegexOptions.Singleline);
            match.Success.Should().BeTrue("service-worker-assets.js must assign self.assetsManifest = { ... };");

            using var doc = JsonDocument.Parse(match.Groups[1].Value);
            var root = doc.RootElement;
            root.GetProperty("version").GetString().Should().NotBeNullOrWhiteSpace();

            var assetUrls = root.GetProperty("assets")
                .EnumerateArray()
                .Select(a => a.GetProperty("url").GetString()!)
                .ToList();

            // 2. Verify all key Fluent UI JS isolation modules and static illustrations used by Phew.Client are present
            assetUrls.Should().Contain("images/illustrations/calm-day-light.svg");
            assetUrls.Should().Contain("images/illustrations/calm-day-dark.svg");
            assetUrls.Should().Contain("images/illustrations/shopping-empty.svg");
            assetUrls.Should().Contain("images/illustrations/shopping-completed.svg");
            assetUrls.Should().Contain("images/illustrations/recipe-empty.svg");
            assetUrls.Should().Contain("_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js");
            assetUrls.Should().Contain("_content/Microsoft.FluentUI.AspNetCore.Components/Components/TextField/FluentTextField.razor.js");
            assetUrls.Should().Contain("_content/Microsoft.FluentUI.AspNetCore.Components/Components/Search/FluentSearch.razor.js");
            assetUrls.Should().Contain("_content/Microsoft.FluentUI.AspNetCore.Components/Components/List/ListComponentBase.razor.js");
            assetUrls.Should().Contain("_content/Microsoft.FluentUI.AspNetCore.Components/Components/Divider/FluentDivider.razor.js");
            assetUrls.Should().Contain("_content/Microsoft.FluentUI.AspNetCore.Components/Components/DesignSystemProvider/FluentDesignTheme.razor.js");
            assetUrls.Should().Contain("_content/Microsoft.FluentUI.AspNetCore.Components/Components/Dialog/FluentDialogProvider.razor.js");
            assetUrls.Should().Contain("_content/Microsoft.FluentUI.AspNetCore.Components/Microsoft.FluentUI.AspNetCore.Components.lib.module.js");
            assetUrls.Should().Contain(u => u.StartsWith("_content/Microsoft.FluentUI.AspNetCore.Components/", StringComparison.Ordinal) &&
                                            u.EndsWith(".bundle.scp.css", StringComparison.Ordinal));

            // Source maps and legal text must be excluded to keep precaching lightweight
            assetUrls.Should().NotContain(u => u.EndsWith(".map", StringComparison.OrdinalIgnoreCase));
            assetUrls.Should().NotContain(u => u.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));

            // 3. Verify every manifest URL resolves with HTTP 200 and non-HTML content
            foreach (var relativeUrl in assetUrls)
            {
                using var resp = await client.GetAsync($"/{relativeUrl}");
                resp.StatusCode.Should().Be(HttpStatusCode.OK, $"manifest asset '/{relativeUrl}' must resolve");
                var bytes = await resp.Content.ReadAsByteArrayAsync();
                bytes.Length.Should().BeGreaterThan(0, $"manifest asset '/{relativeUrl}' must be non-empty");
                if (relativeUrl.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
                {
                    var text = System.Text.Encoding.UTF8.GetString(bytes);
                    text.Should().NotStartWith("<!DOCTYPE", $"JS asset '/{relativeUrl}' must not return HTML fallback");
                }
            }

            // 4. Verify Fluent UI versioned query-string URL resolves cleanly
            using var versionedLabelResp = await client.GetAsync(
                "/_content/Microsoft.FluentUI.AspNetCore.Components/Components/Label/FluentInputLabel.razor.js?v=4.13.2.25331");
            versionedLabelResp.StatusCode.Should().Be(HttpStatusCode.OK);
            versionedLabelResp.Content.Headers.ContentType?.MediaType.Should().Contain("javascript");
            var labelJs = await versionedLabelResp.Content.ReadAsStringAsync();
            labelJs.Should().NotStartWith("<!DOCTYPE");
            labelJs.Should().NotBeNullOrWhiteSpace();

            // 5. Verify /sw.js has resolved cache hash and imports /service-worker-assets.js
            using var swResp = await client.GetAsync("/sw.js");
            swResp.StatusCode.Should().Be(HttpStatusCode.OK);
            var swContent = await swResp.Content.ReadAsStringAsync();
            swContent.Should().NotContain("__OFFLINE_CACHE_HASH__");
            swContent.Should().Contain("importScripts('/service-worker-assets.js')");
            swContent.Should().Contain("ignoreSearch: true");
            swContent.Should().Contain("ignoreVary: true");
        }
        finally
        {
            Environment.SetEnvironmentVariable("Storage__DataPath", previousEnv);
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDataPath))
            {
                Directory.Delete(_tempDataPath, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup errors
        }
    }
}
