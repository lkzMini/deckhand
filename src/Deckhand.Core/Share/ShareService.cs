namespace Deckhand.Core.Share;

/// <summary>Hands content from the phone to the Windows desktop. Tests use a fake.</summary>
public interface IShareRuntime
{
    void OpenInBrowser(Uri link);

    void SetClipboardText(string text);
}

/// <summary>Sanitized failure that is safe to return to an API client.</summary>
public sealed class ShareException(string errorCode, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string ErrorCode { get; } = errorCode;
}

/// <summary>Opens http(s) links and copies text. Everything else is refused.</summary>
public sealed class ShareService(IShareRuntime runtime)
{
    public const int MaxLinkLength = 2048;

    /// <summary>Keeps the request inside the API body limit even with multi-byte characters.</summary>
    public const int MaxTextLength = 4000;

    private readonly IShareRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));

    public void OpenLink(string? link)
    {
        var uri = ParseLink(link)
            ?? throw new ShareException("invalid_link", "Only complete http and https links can be opened.");
        Run(() => _runtime.OpenInBrowser(uri));
    }

    public void CopyText(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxTextLength || text.Contains('\0'))
        {
            throw new ShareException("invalid_text", $"Text must have 1 to {MaxTextLength} characters.");
        }

        Run(() => _runtime.SetClipboardText(text));
    }

    /// <summary>
    /// Returns null unless the link is an absolute http(s) URL with a host. Links with credentials are
    /// refused because they are mostly used to disguise the real host.
    /// </summary>
    internal static Uri? ParseLink(string? link)
    {
        var trimmed = link?.Trim();
        if (string.IsNullOrEmpty(trimmed)
            || trimmed.Length > MaxLinkLength
            || trimmed.Any(character => char.IsControl(character) || char.IsWhiteSpace(character))
            || !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host)
            || uri.UserInfo.Length > 0)
        {
            return null;
        }

        return uri;
    }

    private static void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            throw new ShareException("share_failed", "Windows could not complete the action.", ex);
        }
    }
}
