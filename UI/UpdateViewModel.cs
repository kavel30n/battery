namespace SarjTray.UI;

/// <summary>Bildirim penceresindeki güncelleme kartı.</summary>
public sealed class UpdateViewModel
{
    public UpdateViewModel(string title, string status, string badge)
    {
        Title = title;
        StatusText = status;
        Badge = badge;
    }

    public string Title { get; }
    public string StatusText { get; }
    /// <summary>Sağdaki büyük yazı (ör. "v1.2.0").</summary>
    public string Badge { get; }
}
