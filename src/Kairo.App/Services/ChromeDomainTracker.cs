using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace Kairo.App.Services;

/// <summary>
/// Reads the active Google Chrome tab's general domain (e.g. "youtube.com") using
/// Windows UI Automation — NO browser extension required, NO full URLs ever stored.
/// Caches per (hwnd, windowTitle) for near-zero CPU overhead.
/// </summary>
internal sealed class ChromeDomainTracker
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    private IntPtr _lastHwnd;
    private string _lastTitle = string.Empty;
    private string? _lastDomain;
    private DateTimeOffset _lastQueryUtc = DateTimeOffset.MinValue;

    public string? GetActiveDomain()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return null;

        string title = ReadWindowTitle(hwnd);
        var now = DateTimeOffset.UtcNow;

        // Reuse cached domain when window & title haven't changed within the last 4 seconds.
        if (hwnd == _lastHwnd &&
            string.Equals(title, _lastTitle, StringComparison.Ordinal) &&
            (now - _lastQueryUtc).TotalSeconds < 4 &&
            !string.IsNullOrEmpty(_lastDomain))
        {
            return _lastDomain;
        }

        _lastHwnd = hwnd;
        _lastTitle = title;
        _lastQueryUtc = now;

        string? rawAddress = TryReadAddressBarText(hwnd);
        string? domain = ExtractGeneralDomain(rawAddress);

        if (string.IsNullOrEmpty(domain))
            domain = InferDomainFromTitle(title);

        _lastDomain = domain;
        return domain;
    }

    private static string? TryReadAddressBarText(IntPtr hwnd)
    {
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            if (root is null) return null;

            var condition = new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new PropertyCondition(AutomationElement.NameProperty, "Address and search bar"));

            var edit = root.FindFirst(TreeScope.Descendants, condition);
            if (edit is null)
            {
                // Fallback: look for any Edit with ValuePattern inside the toolbar region.
                edit = root.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
            }

            if (edit is not null && edit.TryGetCurrentPattern(ValuePattern.Pattern, out object patternObj))
            {
                var vp = (ValuePattern)patternObj;
                return vp.Current.Value;
            }
        }
        catch
        {
            // UI Automation can throw if the window closes mid-query.
        }
        return null;
    }

    /// <summary>
    /// Converts any URL/address string into ONLY its clean general domain (e.g. "youtube.com").
    /// Full paths, query strings, and fragments are immediately discarded.
    /// </summary>
    public static string? ExtractGeneralDomain(string? rawAddress)
    {
        if (string.IsNullOrWhiteSpace(rawAddress))
            return null;

        string text = rawAddress.Trim();

        // Ignore internal Chrome pages / blank tabs / search queries without a domain.
        if (text.StartsWith("chrome://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("edge://", StringComparison.OrdinalIgnoreCase))
            return null;

        if (!text.Contains("://", StringComparison.Ordinal))
            text = "https://" + text;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
            return null;

        string host = uri.Host.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(host) || !host.Contains('.', StringComparison.Ordinal))
            return null;

        if (host.StartsWith("www.", StringComparison.Ordinal))
            host = host[4..];
        else if (host.StartsWith("m.", StringComparison.Ordinal))
            host = host[2..];

        return host;
    }

    private static string? InferDomainFromTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        string lower = title.ToLowerInvariant();

        if (lower.Contains(" - youtube")) return "youtube.com";
        if (lower.Contains(" - github") || lower.StartsWith("github")) return "github.com";
        if (lower.Contains(" - stack overflow")) return "stackoverflow.com";
        if (lower.Contains(" - reddit")) return "reddit.com";
        if (lower.Contains(" / x")) return "x.com";
        if (lower.Contains(" - google")) return "google.com";
        return null;
    }

    private static string ReadWindowTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(512);
        int len = GetWindowText(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : string.Empty;
    }
}
