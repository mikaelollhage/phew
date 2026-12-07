using Microsoft.JSInterop;

namespace Phew.Client.Services;

/// <summary>
/// Shared ESM-safe helper for reading and writing Tier 2 snapshots in IndexedDB (phew_offline_v1)
/// via window.phewTier2Store. Handles cold-start races where the deferred ES module script has not
/// yet finished attaching window.phewTier2Store before Blazor WASM executes OnInitializedAsync.
/// </summary>
internal static class Tier2SnapshotHelper
{
    private const string ModulePath = "/js/offline/tier2-snapshot-store.js";

    public static async Task<T?> GetSnapshotAsync<T>(IJSRuntime? jsRuntime, string key)
    {
        if (jsRuntime == null || string.IsNullOrWhiteSpace(key))
        {
            return default;
        }

        try
        {
            return await jsRuntime.InvokeAsync<T?>("phewTier2Store.getSnapshot", key);
        }
        catch (JSException)
        {
            // Module script may still be loading on cold start; explicitly import and retry.
            try
            {
                await using var module = await jsRuntime.InvokeAsync<IJSObjectReference>("import", ModulePath);
                return await module.InvokeAsync<T?>("getTier2Snapshot", key);
            }
            catch
            {
                return default;
            }
        }
        catch
        {
            return default;
        }
    }

    public static async Task SaveSnapshotAsync<T>(IJSRuntime? jsRuntime, string key, T data, bool throwOnError = false)
    {
        if (jsRuntime == null || string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        try
        {
            if (throwOnError)
            {
                await jsRuntime.InvokeVoidAsync("phewTier2Store.saveSnapshot", key, data, true);
            }
            else
            {
                await jsRuntime.InvokeVoidAsync("phewTier2Store.saveSnapshot", key, data);
            }
        }
        catch (JSException ex)
        {
            if (throwOnError && !ex.Message.Contains("Could not find", StringComparison.OrdinalIgnoreCase))
            {
                throw;
            }

            try
            {
                await using var module = await jsRuntime.InvokeAsync<IJSObjectReference>("import", ModulePath);
                if (throwOnError)
                {
                    await module.InvokeVoidAsync("saveTier2Snapshot", key, data, true);
                }
                else
                {
                    await module.InvokeVoidAsync("saveTier2Snapshot", key, data);
                }
            }
            catch
            {
                if (throwOnError)
                {
                    throw;
                }
            }
        }
        catch
        {
            if (throwOnError)
            {
                throw;
            }
        }
    }
}
