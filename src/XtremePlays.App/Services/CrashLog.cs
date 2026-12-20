using System.IO;

namespace XtremePlays.App.Services;

/// <summary>Crash log + step log. Step() records progress breadcrumbs so a
/// hang/crash report shows the last thing the app was doing.</summary>
public static class CrashLog
{
    private static readonly object Gate = new();

    public static void Step(string message) => Append(AppPaths.StepLogFile, message);

    public static void Write(string context, Exception exception) =>
        Append(AppPaths.CrashLogFile, $"[{context}] {exception}");

    private static void Append(string file, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.DataDirectory);
                File.AppendAllText(file, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
                // Keep logs bounded (~512 KB each): trim the oldest half.
                var info = new FileInfo(file);
                if (info.Exists && info.Length > 512 * 1024)
                {
                    var lines = File.ReadAllLines(file);
                    File.WriteAllLines(file, lines.Skip(lines.Length / 2));
                }
            }
        }
        catch { /* logging must never crash the app */ }
    }
}
