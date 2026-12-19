using System.Text.Json;
using System.Text.Json.Serialization;

namespace Phew.Core.Services;

/// <summary>
/// Immutable snapshot of the currently selected active family member context for calendar views.
/// </summary>
public sealed record ActiveFamilyMemberState(int? ActiveFamilyMemberId)
{
    public static ActiveFamilyMemberState None { get; } = new((int?)null);

    public bool HasActiveMember => ActiveFamilyMemberId.HasValue;
}

/// <summary>
/// Scoped, non-global viewing context representing the currently selected family member
/// in calendar-related functionality.
/// </summary>
/// <remarks>
/// SECURITY LIMITATION: The selected family member is a viewing and filtering context ONLY.
/// It is NOT an authenticated user identity and MUST NOT be treated as a security boundary.
/// When no active family member is selected (<see cref="ActiveFamilyMemberId"/> is null),
/// calendar functionality operates in the default household view.
/// </remarks>
public sealed class ActiveFamilyMemberContext
{
    public const string StorageKey = "phew.calendar.activeFamilyMember.v1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed class StoredContextPayload
    {
        public int Version { get; set; } = 1;
        public int? ActiveFamilyMemberId { get; set; }
    }

    private int? _activeFamilyMemberId;

    public int? ActiveFamilyMemberId => _activeFamilyMemberId;

    public bool HasActiveMember => _activeFamilyMemberId.HasValue;

    public ActiveFamilyMemberState CurrentState => new(_activeFamilyMemberId);

    public event Action<int?>? OnChanged;

    public void SetActiveMember(int? familyMemberId)
    {
        var normalized = familyMemberId is > 0 ? familyMemberId : null;
        if (_activeFamilyMemberId == normalized)
            return;

        _activeFamilyMemberId = normalized;
        OnChanged?.Invoke(_activeFamilyMemberId);
    }

    public void Clear() => SetActiveMember(null);

    /// <summary>
    /// Reconciles the current selection against the latest active family member IDs.
    /// Clears the selection to null if the previously selected member is no longer active or was deleted.
    /// </summary>
    public bool Reconcile(IReadOnlyCollection<int> activeMemberIds)
    {
        ArgumentNullException.ThrowIfNull(activeMemberIds);

        if (!_activeFamilyMemberId.HasValue)
            return false;

        if (!activeMemberIds.Contains(_activeFamilyMemberId.Value))
        {
            SetActiveMember(null);
            return true;
        }

        return false;
    }

    public static string SerializePreference(int? activeFamilyMemberId)
    {
        var payload = new StoredContextPayload
        {
            Version = 1,
            ActiveFamilyMemberId = activeFamilyMemberId is > 0 ? activeFamilyMemberId : null
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static int? ParsePreference(string? json, IReadOnlyCollection<int> activeMemberIds)
    {
        ArgumentNullException.ThrowIfNull(activeMemberIds);

        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            var payload = JsonSerializer.Deserialize<StoredContextPayload>(json, JsonOptions);
            if (payload == null || payload.Version != 1 || payload.ActiveFamilyMemberId is not > 0)
                return null;

            return activeMemberIds.Contains(payload.ActiveFamilyMemberId.Value)
                ? payload.ActiveFamilyMemberId.Value
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
