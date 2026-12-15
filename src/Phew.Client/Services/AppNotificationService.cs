namespace Phew.Client.Services;

public enum AppNotificationType
{
    Success,
    Warning,
    Error,
    Info
}

public sealed record TransientNotification(
    Guid Id,
    AppNotificationType Type,
    string? Title,
    string Message,
    IReadOnlyList<string> TargetPaths);

public sealed class AppNotificationService
{
    private readonly List<TransientNotification> _pendingTransients = new();

    public string? Title { get; private set; }
    public string? Message { get; private set; }
    public AppNotificationType Type { get; private set; } = AppNotificationType.Info;

    public bool HasNotification => !string.IsNullOrWhiteSpace(Title) || !string.IsNullOrWhiteSpace(Message);
    public bool IsSuccess => Type == AppNotificationType.Success;
    public bool IsWarning => Type == AppNotificationType.Warning;
    public bool IsError => Type == AppNotificationType.Error;
    public int PendingTransientCount => _pendingTransients.Count;

    public event Action? OnChange;

    public void ShowSuccess(string title, string message)
    {
        Title = title;
        Message = message;
        Type = AppNotificationType.Success;
        OnChange?.Invoke();
    }

    public void ShowWarning(string title, string message)
    {
        Title = title;
        Message = message;
        Type = AppNotificationType.Warning;
        OnChange?.Invoke();
    }

    public void ShowError(string title, string message)
    {
        Title = title;
        Message = message;
        Type = AppNotificationType.Error;
        OnChange?.Invoke();
    }

    public void Clear()
    {
        if (HasNotification)
        {
            Title = null;
            Message = null;
            OnChange?.Invoke();
        }
    }

    public Guid EnqueueTransient(
        AppNotificationType type,
        string message,
        string? title = null,
        params string[] targetPaths)
    {
        var normalizedTargets = targetPaths
            .Select(NormalizePath)
            .Where(p => !string.IsNullOrEmpty(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var entry = new TransientNotification(
            Guid.NewGuid(),
            type,
            title,
            message,
            normalizedTargets);

        _pendingTransients.Add(entry);
        return entry.Id;
    }

    public Guid EnqueueTransientSuccess(
        string message,
        string? title = null,
        params string[] targetPaths) =>
        EnqueueTransient(AppNotificationType.Success, message, title, targetPaths);

    public TransientNotification? TryConsumeTransient(string? currentUriOrPath)
    {
        if (_pendingTransients.Count == 0)
        {
            return null;
        }

        var normalizedCurrent = NormalizePath(currentUriOrPath);
        for (int i = 0; i < _pendingTransients.Count; i++)
        {
            var item = _pendingTransients[i];
            if (item.TargetPaths.Count == 0 ||
                item.TargetPaths.Any(target => string.Equals(target, normalizedCurrent, StringComparison.OrdinalIgnoreCase)))
            {
                _pendingTransients.RemoveAt(i);
                return item;
            }
        }

        return null;
    }

    private static string NormalizePath(string? uriOrPath)
    {
        if (string.IsNullOrWhiteSpace(uriOrPath))
        {
            return string.Empty;
        }

        var value = uriOrPath.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var absoluteUri))
        {
            value = absoluteUri.AbsolutePath;
        }
        else
        {
            var queryIndex = value.IndexOfAny(['?', '#']);
            if (queryIndex >= 0)
            {
                value = value[..queryIndex];
            }
        }

        var trimmed = value.Trim('/');
        return "/" + trimmed.ToLowerInvariant();
    }
}
