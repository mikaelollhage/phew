namespace Phew.Client.Services;

public enum AppNotificationType
{
    Success,
    Warning,
    Error,
    Info
}

public sealed class AppNotificationService
{
    public string? Title { get; private set; }
    public string? Message { get; private set; }
    public AppNotificationType Type { get; private set; } = AppNotificationType.Info;

    public bool HasNotification => !string.IsNullOrWhiteSpace(Title) || !string.IsNullOrWhiteSpace(Message);
    public bool IsSuccess => Type == AppNotificationType.Success;
    public bool IsWarning => Type == AppNotificationType.Warning;
    public bool IsError => Type == AppNotificationType.Error;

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
}
