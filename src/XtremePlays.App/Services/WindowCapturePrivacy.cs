using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace XtremePlays.App.Services;

/// <summary>Hide a window from screen recording / screen share via
/// SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE). The window stays
/// fully visible and clickable on the real display; capture APIs
/// (OBS window/display capture, Teams/Zoom/Discord share, Game Bar)
/// see through it. Requires Windows 10 version 2004 (build 19041)+;
/// on older builds, or capture methods that bypass the compositor,
/// the window may still be visible — the Settings copy says so.</summary>
public static class WindowCapturePrivacy
{
    private const uint WdaNone = 0x00000000;
    private const uint WdaExcludeFromCapture = 0x00000011;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    /// <summary>True when this Windows build supports
    /// WDA_EXCLUDEFROMCAPTURE (Windows 10 2004 / build 19041+).</summary>
    public static bool IsSupported =>
        Environment.OSVersion.Version is { Major: >= 10 } v &&
        (v.Major > 10 || v.Build >= 19041);

    /// <summary>Apply (or clear) capture exclusion. The window must have
    /// a handle — call after Show() / on SourceInitialized. Returns
    /// false when unsupported or the call failed, so the caller can
    /// tell the user honestly instead of claiming it is hidden.</summary>
    public static bool Apply(Window window, bool hideFromCapture)
    {
        if (hideFromCapture && !IsSupported) return false;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return false;
        try
        {
            return SetWindowDisplayAffinity(handle,
                hideFromCapture ? WdaExcludeFromCapture : WdaNone);
        }
        catch (Exception ex)
        {
            CrashLog.Write("WindowCapturePrivacy", ex);
            return false;
        }
    }
}
