using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;

namespace XtremePlays.Setup;

/// <summary>Driver + legacy migration operations. 3.0 fix: the VB-CABLE
/// installer now has a hard timeout instead of hanging setup forever.</summary>
internal static class InstallerOperations
{
    private const string ProductName = "X-TREME PLAY'S";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\XtremePlays";
    private const string DriverServiceRegistryPath = @"SYSTEM\CurrentControlSet\Services\VBAudioVACMME";
    private const string VbAudioThumbprint = "A77952D93229D0EC36E2543081EEA7D125732B9C";
    private static readonly TimeSpan DriverTimeout = TimeSpan.FromMinutes(5);

    public static bool RequiresElevation(bool installDriver) =>
        (installDriver && !IsDriverServicePresent()) || IsLegacyMachineInstallPresent();

    public static bool IsDriverServicePresent()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(DriverServiceRegistryPath, writable: false);
            return key is not null;
        }
        catch { return false; }
    }

    /// <summary>Returns null on success/already-present, else a user message.</summary>
    public static string? InstallDriverIfNeeded()
    {
        if (IsDriverServicePresent()) return null;
        var tempRoot = Path.Combine(Path.GetTempPath(), $"XtremePlays-VBCABLE-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            var archivePath = Path.Combine(tempRoot, "VBCABLE_Driver_Pack45.zip");
            using (var resource = GetResource("VBCABLE_Driver_Pack45.zip"))
            using (var output = File.Create(archivePath))
                resource.CopyTo(output);
            var packageDir = Path.Combine(tempRoot, "package");
            ZipFile.ExtractToDirectory(archivePath, packageDir);
            var setupPath = Path.Combine(packageDir, "VBCABLE_Setup_x64.exe");
            if (!File.Exists(setupPath))
                throw new FileNotFoundException("The bundled 64-bit VB-CABLE installer was not found.", setupPath);
            VerifyDriverSignature(setupPath);

            using var driverSetup = Process.Start(new ProcessStartInfo(setupPath)
            {
                WorkingDirectory = packageDir,
                UseShellExecute = true
            }) ?? throw new InvalidOperationException("Could not launch the included VB-CABLE setup.");
            if (!driverSetup.WaitForExit((int)DriverTimeout.TotalMilliseconds))
            {
                try { driverSetup.Kill(entireProcessTree: true); } catch { }
                return "VB-CABLE setup did not finish within 5 minutes and was stopped. " +
                       "The app is installed; run Full Setup again to retry the driver.";
            }
            if (IsDriverServicePresent()) return null;
            return driverSetup.ExitCode != 0
                ? $"VB-CABLE setup returned code {driverSetup.ExitCode}."
                : "Windows has not registered the VB-CABLE driver yet. It may need a restart.";
        }
        finally { TryDeleteDirectory(tempRoot); }
    }

    public static void RemoveLegacyMachineInstall()
    {
        var installDirectory = LegacyInstallDirectory();
        if (Process.GetProcessesByName("XtremePlays").Length > 0)
            throw new InvalidOperationException(
                "Close X-TREME PLAY'S before migrating the old installation, then retry setup.");
        if (Directory.Exists(installDirectory))
            Directory.Delete(installDirectory, recursive: true);
        TryDeleteDirectory(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), ProductName));
        TryDeleteFile(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            $"{ProductName}.lnk"));
        using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        key.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
    }

    public static bool IsLegacyMachineInstallPresent()
    {
        if (Directory.Exists(LegacyInstallDirectory())) return true;
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var entry = key.OpenSubKey(UninstallKey, writable: false);
            return entry is not null;
        }
        catch { return false; }
    }

    public static string ReadDriverNotice()
    {
        try
        {
            using var resource = GetResource("VB-CABLE-NOTICE.txt");
            using var reader = new StreamReader(resource);
            var text = reader.ReadToEnd().Trim();
            return text.Length > 400 ? text[..400] + "…" : text;
        }
        catch { return string.Empty; }
    }

    private static string LegacyInstallDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), ProductName);

    private static void VerifyDriverSignature(string setupPath)
    {
        if (!AuthenticodeTrust.VerifyFile(setupPath))
            throw new InvalidOperationException(
                "Windows could not verify the VB-Audio signature. The driver installer was not launched.");
#pragma warning disable SYSLIB0057
        using var certificate = X509Certificate.CreateFromSignedFile(setupPath);
#pragma warning restore SYSLIB0057
        if (!certificate.GetCertHashString().Equals(VbAudioThumbprint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "The included VB-CABLE installer was signed by an unexpected certificate. It was not launched.");
    }

    internal static Stream GetResource(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
        ?? throw new InvalidOperationException($"Setup is missing an embedded resource: {name}.");

    internal static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }

    internal static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
