using Phew.Core.Interfaces;
using Phew.Core.Models;

namespace Phew.Infrastructure.Services;

/// <summary>
/// Central registry resolving <see cref="IExternalCalendarProvider"/> implementations by <see cref="CalendarSourceProvider"/>.
/// </summary>
public sealed class ExternalCalendarProviderRegistry : IExternalCalendarProviderRegistry
{
    private readonly Dictionary<CalendarSourceProvider, IExternalCalendarProvider> _providers;

    public ExternalCalendarProviderRegistry(IEnumerable<IExternalCalendarProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);

        _providers = new Dictionary<CalendarSourceProvider, IExternalCalendarProvider>();
        foreach (var provider in providers)
        {
            if (!_providers.TryAdd(provider.Provider, provider))
            {
                throw new InvalidOperationException($"Flera leverantörer registrerades för {provider.Provider}.");
            }
        }
    }

    public IReadOnlyCollection<CalendarSourceProvider> RegisteredProviders => _providers.Keys;

    public bool TryGetProvider(CalendarSourceProvider provider, out IExternalCalendarProvider? instance) =>
        _providers.TryGetValue(provider, out instance);

    public IExternalCalendarProvider GetRequiredProvider(CalendarSourceProvider provider)
    {
        if (_providers.TryGetValue(provider, out var instance))
        {
            return instance;
        }

        throw new NotSupportedException($"Kalenderleverantören {provider} är inte registrerad eller stöds inte.");
    }
}
