using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using Microsoft.Win32;

namespace XtremePlays.Setup;

/// <summary>Full Setup: embedded Velopack installer + optional VB-CABLE
/// driver + WebView2 runtime check. Elevation only for driver/legacy
/// migration. 3.0 fix: driver-ready state is recomputed from the registry
/// after install (the old &= bug reported "not ready" after success).</summary>
public partial class MainWindow : Window
{
    private const string ProductName = "X-TREME PLAY'S";
    private const string WebViewRuntimeKey =
        @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
    private bool _finished;

    private string InstallDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XtremePlays");
    private string AppLauncherPath => Path.Combine(InstallDirectory, ProductName + ".exe");
    private string DesktopShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"{ProductName}.lnk");

    public MainWindow()
    {
        InitializeComponent();
        InstallPathText.Text = InstallDirectory;
        InstallVersionText.Text =
            $"Version {typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "3.0.3"} · x64";
        DriverNoticeText.Text = InstallerOperations.ReadDriverNotice();
        DriverStatusText.Text = InstallerOperations.IsDriverServicePresent()
            ? "VB-CABLE is already installed on this PC — it will be skipped."
            : "VB-CABLE is bundled in this setup. Windows will ask for permission once.";
        StatusText.Text = "Ready to install. No administrator permission is needed for the app itself.";
        UpdateInstallButtonState();
    }

    private void DonationNoticeAccepted_Click(object sender, RoutedEventArgs e) => UpdateInstallButtonState();
    private void InstallAudioDriverCheckBox_Click(object sender, RoutedEventArgs e) => UpdateInstallButtonState();
    private void UpdateInstallButtonState() =>
        InstallButton.IsEnabled = _finished ||
            DonationNoticeAccepted.IsChecked == true || InstallAudioDriverCheckBox.IsChecked != true;
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private async void InstallButton_Click(object sender, RoutedEventArgs e)
    {
        if (_finished)
        {
            try
            {
                if (File.Exists(AppLauncherPath))
                    Process.Start(new ProcessStartInfo(AppLauncherPath) { UseShellExecute = true });
            }
            catch { }
            Close();
            return;
        }
        InstallButton.IsEnabled = false;
        CloseButton.IsEnabled = false;
        InstallProgress.Visibility = Visibility.Visible;
        var driverRequested = InstallAudioDriverCheckBox.IsChecked == true;
        try
        {
            if (Process.GetProcessesByName("XtremePlays").Length > 0)
                throw new InvalidOperationException("Please close X-TREME PLAY'S and select Install again.");

            var installDriver = driverRequested && !InstallerOperations.IsDriverServicePresent();
            var legacyPresent = InstallerOperations.IsLegacyMachineInstallPresent();
            if (InstallerOperations.RequiresElevation(installDriver))
            {
                StatusText.Text = installDriver
                    ? "Windows will ask for permission to install VB-CABLE. You can decline and still install the app."
                    : "Windows will ask for permission to move the previous system-wide installation…";
                try
                {
                    var exitCode = await RunElevatedAsync(installDriver);
                    if (exitCode is not 0 and not 10)
                        throw new InvalidOperationException(
                            "Windows could not complete the driver installation or previous-version migration.");
                }
                catch (Win32Exception) when (installDriver && !legacyPresent)
                {
                    // Declining the optional driver must not block the app install.
                }
            }

            if (!IsWebViewRuntimeInstalled())
            {
                StatusText.Text = "Installing Microsoft's WebView2 Runtime. Internet is required for this step…";
                await Task.Run(InstallWebViewRuntime);
            }

            StatusText.Text = "Installing X-TREME PLAY'S…";
            await InstallApplicationFilesAsync();
            if (DesktopShortcutCheckBox.IsChecked != true)
                InstallerOperations.TryDeleteFile(DesktopShortcutPath);

            var driverReady = InstallerOperations.IsDriverServicePresent();
            StatusText.Text = driverReady
                ? "Setup complete. The app will check for updates automatically."
                : driverRequested
                    ? "App installed. VB-CABLE is not ready yet; restart Windows if requested, then run Full Setup again."
                    : "App installed. VB-CABLE was skipped; run Full Setup again if you want audio sharing.";
            _finished = true;
            InstallProgress.Visibility = Visibility.Collapsed;
            InstallButton.Content = "Finish & launch";
            InstallButton.IsEnabled = true;
            CloseButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            InstallProgress.Visibility = Visibility.Collapsed;
            StatusText.Text = ex.Message;
            InstallButton.Content = "Retry";
            InstallButton.IsEnabled = true;
            CloseButton.IsEnabled = true;
            // Error stays in the styled status line (no native dialog).
        }
    }

    private static async Task<int> RunElevatedAsync(bool installDriver)
    {
        var executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("Could not locate the setup program.");
        using var helper = Process.Start(new ProcessStartInfo(executable)
        {
            Arguments = installDriver
                ? "--elevated-install-components --install-driver"
                : "--elevated-install-components",
            UseShellExecute = true,
            Verb = "runas"
        }) ?? throw new InvalidOperationException("Could not request Windows administrator permission.");
        await Task.Run(() =>
        {
            if (!helper.WaitForExit((int)TimeSpan.FromMinutes(10).TotalMilliseconds))
            {
                try { helper.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException("The elevated setup step did not finish within 10 minutes.");
            }
        });
        return helper.ExitCode;
    }

    private async Task InstallApplicationFilesAsync()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"XtremePlays-Setup-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            var setupPath = Path.Combine(tempRoot, "XtremePlays-Setup.exe");
            using (var resource = InstallerOperations.GetResource("VelopackSetup.exe"))
            using (var output = File.Create(setupPath))
                await resource.CopyToAsync(output);
            using var appSetup = Process.Start(new ProcessStartInfo(setupPath)
            {
                Arguments = "--silent",
                UseShellExecute = true
            }) ?? throw new InvalidOperationException("Could not launch the app installer.");
            await Task.Run(() =>
            {
                if (!appSetup.WaitForExit((int)TimeSpan.FromMinutes(10).TotalMilliseconds))
                {
                    try { appSetup.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException("The app installer did not finish within 10 minutes.");
                }
            });
            if (appSetup.ExitCode != 0)
                throw new InvalidOperationException(
                    $"The app installer exited with code {appSetup.ExitCode}. Run setup again.");
            if (!File.Exists(AppLauncherPath))
                throw new InvalidOperationException(
                    $"The installer finished, but its launcher was not found at {AppLauncherPath}.");
        }
        finally { InstallerOperations.TryDeleteDirectory(tempRoot); }
    }

    private static bool IsWebViewRuntimeInstalled()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32)
            .OpenSubKey(WebViewRuntimeKey);
        using var user = Registry.CurrentUser.OpenSubKey(WebViewRuntimeKey);
        return HasVersion(machine) || HasVersion(user);
    }

    private static bool HasVersion(RegistryKey? key) =>
        Version.TryParse(key?.GetValue("pv") as string, out var version) &&
        version > new Version(0, 0, 0, 0);

    private static void InstallWebViewRuntime()
    {
        if (IsWebViewRuntimeInstalled()) return;
        const string url = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
        var tempRoot = Path.Combine(Path.GetTempPath(), $"XtremePlays-WebView2-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempRoot);
            var bootstrapper = Path.Combine(tempRoot, "MicrosoftEdgeWebview2Setup.exe");
            using (var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            using (var response = client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead)
                       .GetAwaiter().GetResult())
            {
                response.EnsureSuccessStatusCode();
                using var source = response.Content.ReadAsStream();
                using var output = File.Create(bootstrapper);
                source.CopyTo(output);
            }
            VerifyMicrosoftSignature(bootstrapper);
            using var runtime = Process.Start(new ProcessStartInfo(bootstrapper)
            {
                Arguments = "/silent /install",
                UseShellExecute = true,
                WorkingDirectory = tempRoot
            }) ?? throw new InvalidOperationException("Could not launch the WebView2 Runtime installer.");
            if (!runtime.WaitForExit((int)TimeSpan.FromMinutes(10).TotalMilliseconds))
            {
                try { runtime.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException("The WebView2 Runtime installer did not finish within 10 minutes.");
            }
        }
        finally { InstallerOperations.TryDeleteDirectory(tempRoot); }
    }

    private static void VerifyMicrosoftSignature(string path)
    {
        if (!AuthenticodeTrust.VerifyFile(path))
            throw new InvalidOperationException("Windows could not verify the WebView2 bootstrapper signature.");
#pragma warning disable SYSLIB0057
        using var certificate = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
        if (!certificate.Subject.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The WebView2 bootstrapper was not signed by Microsoft.");
    }
}
