using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using XtremePlays.App.Models;
using XtremePlays.App.Services;

namespace XtremePlays.App.Views;

public partial class ShellWindow
{
    // Services whose WebView has been sent to a real page at least once.
    // First-open navigation must NOT depend on CoreWebView2.Source: a fresh
    // core reports "about:blank" (or ""), and the old code computed the
    // target FROM that value, so it navigated to about:blank itself (or,
    // for "", skipped navigation entirely) and no page ever loaded.
    private readonly HashSet<string> _navigatedServices = new();
    // In-flight initialisations, so a second click / address-bar Enter /
    // plugin call while EnsureCoreWebView2Async is still running awaits the
    // same view instead of creating an orphan second WebView2 in the host.
    private readonly Dictionary<string, Task<WebView2>> _webViewInitTasks = new();
    private Task<CoreWebView2Environment>? _browserEnvironmentTask;
    private readonly Dictionary<string, string> _lastNavigationTarget = new();
    private readonly HashSet<string> _navigationRetried = new();
    // True when the shared environment was created with
    // AreBrowserExtensionsEnabled, false when only the plain fallback
    // worked (extensions then CANNOT load — never let that stay silent),
    // null before the environment exists.
    private bool? _extensionsEnabledInEnvironment;
    // Serialises extension ensure-loads: several service WebViews can
    // initialise at once, but they all share ONE profile (same environment
    // + same user-data folder, no per-service ProfileName), so extensions
    // are added once to that profile and apply to every service view.
    private readonly SemaphoreSlim _extensionEnsureGate = new(1, 1);
    private readonly HashSet<string> _extensionFailureToasted = new();
    private bool _extensionFallbackToasted;
    // Set when an ensure pass left an installed extension unloaded; the
    // next EnsureWebViewAsync (service open, Plugins toggle/install via
    // BrowserProfileAsync) retries instead of waiting for a fresh WebView.
    private bool _extensionsNeedRetry;

    private WebView2? ActiveWebView() =>
        _webViews.TryGetValue(_activeServiceId, out var view) ? view : null;

    private static bool IsRealPage(string? source) =>
        !string.IsNullOrWhiteSpace(source) &&
        !source.Trim().StartsWith("about:", StringComparison.OrdinalIgnoreCase) &&
        (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
         source.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    // Keep-alive: opened service WebViews stay in BrowserHost for the
    // whole session. Inactive views are Hidden, never Collapsed and
    // never disposed — Collapsing an HwndHost destroys its HWND, and
    // recreating it on return makes Chromium reload the page (the
    // reported YouTube reload). Hidden keeps the HWND + page alive,
    // so returning is instant with no re-navigation. Inactive views
    // get Low memory target so many open services stay light; the
    // active view returns to Normal. Nothing is suspended, so music
    // keeps playing / sharing while another section is open.
    private void ApplyServiceKeepAlive()
    {
        foreach (var (id, view) in _webViews)
        {
            var active = id == _activeServiceId;
            view.Visibility = active && _currentPanel == "browser"
                ? Visibility.Visible : Visibility.Hidden;
            try
            {
                if (view.CoreWebView2 is { } core)
                    core.MemoryUsageTargetLevel = active
                        ? CoreWebView2MemoryUsageTargetLevel.Normal
                        : CoreWebView2MemoryUsageTargetLevel.Low;
            }
            catch { /* memory hint is best-effort, never break switching */ }
        }
    }

    private async Task OpenServiceAsync(string serviceId, string? url = null)
    {
        _activeServiceId = serviceId;
        ShowPanel("browser");
        BuildServiceTabs();
        var service = MusicServices.ById(serviceId);
        try
        {
            CrashLog.Step($"OpenService {serviceId} url={url ?? "(home/keep)"}");
            var webView = await EnsureWebViewAsync(serviceId);
            var core = webView.CoreWebView2
                ?? throw new InvalidOperationException("Browser core did not initialise.");
            // Make the active view visible (and laid out) BEFORE navigating,
            // so the HWND has a real size when the page starts painting.
            ApplyServiceKeepAlive();
            BrowserHost.UpdateLayout();

            // Keep-alive return: an already-opened service is shown
            // as-is — no reload, no home navigation. Only the very
            // first open (or an explicit URL) navigates.
            string? target = url;
            if (target is null && !_navigatedServices.Contains(serviceId))
                target = service.HomeUrl;
            if (target is not null)
                NavigateService(serviceId, core, target, url is null ? "first-open" : "explicit");

            var shown = target ?? core.Source;
            if (IsRealPage(shown))
            {
                AddressBox.Text = shown;
                _prefs.LastUrl = shown;
                QueueSave();
            }
            try { webView.Focus(); } catch { /* focus is best-effort */ }
            UpdateNowPlaying();
            // Sharing started before any browser existed (or the browser
            // process restarted): pick up browser capture now instead of
            // silently sharing voice/SFX only until a manual restart.
            CheckSharingBrowserProcess();
        }
        catch (Exception ex)
        {
            CrashLog.Write("OpenService", ex);
            ShowToast($"Could not open {service.Name}: {ex.Message}");
        }
    }

    private void NavigateService(string serviceId, CoreWebView2 core, string target, string reason)
    {
        CrashLog.Step($"Navigate {serviceId} ({reason}) -> {target}");
        _navigatedServices.Add(serviceId);
        _lastNavigationTarget[serviceId] = target;
        _navigationRetried.Remove(serviceId);
        core.Navigate(target);
    }

    private async Task<WebView2> EnsureWebViewAsync(string serviceId)
    {
        if (_webViews.TryGetValue(serviceId, out var existing) && existing.CoreWebView2 is not null)
        {
            if (_extensionsNeedRetry)
                await EnsureInstalledExtensionsAsync(existing.CoreWebView2.Profile, serviceId);
            return existing;
        }
        if (_webViewInitTasks.TryGetValue(serviceId, out var inFlight))
            return await inFlight;
        var task = InitWebViewAsync(serviceId);
        _webViewInitTasks[serviceId] = task;
        try { return await task; }
        finally
        {
            if (_webViewInitTasks.TryGetValue(serviceId, out var current) && current == task)
                _webViewInitTasks.Remove(serviceId);
        }
    }

    private async Task<WebView2> InitWebViewAsync(string serviceId)
    {
        CrashLog.Step($"WebView init start {serviceId} panel={_currentPanel}");
        var environment = await EnsureBrowserEnvironmentAsync();
        // Create VISIBLE and stretched. Initialising a Collapsed / zero-size
        // WPF WebView2 can produce a 0-size HWND that never paints even
        // after it is later made visible. Inactive views are collapsed only
        // after init, below / in OpenServiceAsync.
        var webView = new WebView2
        {
            Visibility = Visibility.Visible,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        webView.CoreWebView2InitializationCompleted += (_, e) =>
            CrashLog.Step($"WebView init completed {serviceId} success={e.IsSuccess}" +
                          (e.InitializationException is null ? "" : $" error={e.InitializationException.Message}"));
        BrowserHost.Children.Add(webView);
        _webViews[serviceId] = webView;
        try
        {
            await WaitForBrowserLayoutAsync(webView, serviceId);
            CrashLog.Step($"WebView EnsureCore {serviceId} host={BrowserHost.ActualWidth:0}x{BrowserHost.ActualHeight:0} " +
                          $"view={webView.ActualWidth:0}x{webView.ActualHeight:0} loaded={webView.IsLoaded}");
            await webView.EnsureCoreWebView2Async(environment)
                .WaitAsync(TimeSpan.FromSeconds(30));
            var core = webView.CoreWebView2
                ?? throw new InvalidOperationException("WebView2 core is null after initialisation.");
            CrashLog.Step($"WebView core ready {serviceId} source='{core.Source}'");
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;
            HookWebViewEvents(serviceId, core);
            // Load installed browser extensions into the shared profile
            // BEFORE OpenServiceAsync navigates, so content scripts apply
            // to the first page too. Never throws: a broken extension
            // must not break navigation.
            await EnsureInstalledExtensionsAsync(core.Profile, serviceId);
            // Keep-alive visibility: only the active service on the browser
            // panel stays visible; a view created from another panel (e.g.
            // Plugins asking for the profile) must not steal the stage.
            ApplyServiceKeepAlive();
            return webView;
        }
        catch (Exception ex)
        {
            // Remove the half-initialised view so the next click retries
            // cleanly instead of reusing a dead control forever.
            CrashLog.Write($"WebViewInit {serviceId}", ex);
            _webViews.Remove(serviceId);
            BrowserHost.Children.Remove(webView);
            try { webView.Dispose(); } catch { /* already broken */ }
            if (ex is TimeoutException)
                throw new TimeoutException(
                    "The browser took too long to start. Close any other copy of the app and try again.", ex);
            throw;
        }
    }

    private async Task WaitForBrowserLayoutAsync(WebView2 webView, string serviceId)
    {
        // Give WPF a few render passes to put the view in the visual tree
        // with a real size. Bounded: if the browser panel itself is
        // collapsed (init requested from Plugins), the host can never size,
        // and 2.x proved core init still works then — proceed, and
        // OpenServiceAsync makes it visible + navigates afterwards.
        var deadline = DateTime.UtcNow.AddMilliseconds(_currentPanel == "browser" ? 2000 : 300);
        while (DateTime.UtcNow < deadline)
        {
            BrowserHost.UpdateLayout();
            if (webView.IsLoaded && webView.ActualWidth > 0 && webView.ActualHeight > 0)
                return;
            try
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render).Task
                    .WaitAsync(TimeSpan.FromMilliseconds(250));
            }
            catch (TimeoutException) { /* busy UI thread; loop re-checks size */ }
            await Task.Delay(16);
        }
        CrashLog.Step($"WebView layout wait ended {serviceId} view={webView.ActualWidth:0}x{webView.ActualHeight:0} " +
                      $"loaded={webView.IsLoaded} panel={_currentPanel} (continuing)");
    }

    private Task<CoreWebView2Environment> EnsureBrowserEnvironmentAsync()
    {
        if (_browserEnvironment is not null)
            return Task.FromResult(_browserEnvironment);
        if (_browserEnvironmentTask is { IsFaulted: true } or { IsCanceled: true })
            _browserEnvironmentTask = null;
        return _browserEnvironmentTask ??= CreateBrowserEnvironmentAsync();
    }

    private async Task<CoreWebView2Environment> CreateBrowserEnvironmentAsync()
    {
        try
        {
            var folder = AppPaths.BrowserUserDataDirectory;
            Directory.CreateDirectory(folder);
            CrashLog.Step($"WebView environment folder={folder}");
            try
            {
                var version = CoreWebView2Environment.GetAvailableBrowserVersionString();
                CrashLog.Step($"WebView2 runtime version={version}");
            }
            catch (Exception ex)
            {
                CrashLog.Write("WebViewRuntimeCheck", ex);
                throw new InvalidOperationException(
                    "Microsoft Edge WebView2 Runtime was not found. Install the free Evergreen Runtime, then reopen X-TREME PLAY'S.", ex);
            }
            // Proven 2.x approach: extensions-enabled first, retried once
            // (a transient failure must not permanently cost extensions
            // for the whole session)…
            Exception? extensionsError = null;
            for (var attempt = 1; attempt <= 2 && _browserEnvironment is null; attempt++)
            {
                try
                {
                    _browserEnvironment = await CoreWebView2Environment.CreateAsync(
                            null, folder,
                            new CoreWebView2EnvironmentOptions
                            {
                                AreBrowserExtensionsEnabled = true,
                                AdditionalBrowserArguments =
                                    "--disable-background-timer-throttling " +
                                    "--disable-backgrounding-occluded-windows " +
                                    "--disable-renderer-backgrounding"
                            })
                        .WaitAsync(TimeSpan.FromSeconds(30));
                    _extensionsEnabledInEnvironment = true;
                    CrashLog.Step($"WebView environment created (extensions enabled, attempt {attempt})");
                }
                catch (Exception ex)
                {
                    extensionsError = ex;
                    CrashLog.Write($"WebViewEnvironmentExtensions attempt {attempt}", ex);
                    CrashLog.Step($"WebView extensions environment attempt {attempt} failed: {ex.Message}");
                    if (attempt == 1) await Task.Delay(500);
                }
            }
            if (_browserEnvironment is null)
            {
                // …and only then fall back to a plain environment so a
                // runtime that rejects the extensions option still
                // browses. This fallback DISABLES all browser extensions,
                // so it is logged loudly and surfaced to the user by
                // EnsureInstalledExtensionsAsync — never silent.
                CrashLog.Step("WARNING WebView environment falling back WITHOUT extensions " +
                              $"(browser extensions will NOT load): {extensionsError?.Message}");
                _browserEnvironment = await CoreWebView2Environment.CreateAsync(null, folder)
                    .WaitAsync(TimeSpan.FromSeconds(30));
                _extensionsEnabledInEnvironment = false;
                CrashLog.Step("WebView environment created (plain fallback, extensions OFF)");
            }
            return _browserEnvironment;
        }
        catch
        {
            _browserEnvironmentTask = null; // allow a later click to retry
            throw;
        }
    }

    /// <summary>Heals browser-extension loading on every WebView init.
    /// Install (Plugins panel) adds the extension once, but nothing
    /// re-added it afterwards: if that add failed/was skipped, the profile
    /// was reset, or the app was upgraded with records on disk but a fresh
    /// profile, the extension silently never loaded again ("installed"
    /// card, no blocking). All service WebViews share one profile (same
    /// environment + user-data folder), so this is idempotent: present
    /// extensions are skipped with their enabled state respected (a user
    /// toggle-off is never overridden), missing ones are added from their
    /// installed folder and the ACTUAL returned extension id is persisted
    /// back to installed.json. Never throws.</summary>
    private async Task EnsureInstalledExtensionsAsync(CoreWebView2Profile profile, string serviceId)
    {
        List<InstalledPluginRecord> records;
        try
        {
            records = PluginPackageInstaller.GetInstalled().Values
                .Where(r => r.Type == "browser-extension")
                .ToList();
            records = records
                .OrderBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            CrashLog.Write("ExtensionEnsureList", ex);
            return;
        }
        if (records.Count == 0)
        {
            _extensionsNeedRetry = false;
            CrashLog.Step("Extensions: no browser-extension plugins installed, nothing to load");
            return;
        }
        if (_extensionsEnabledInEnvironment == false)
        {
            _extensionsNeedRetry = true;
            CrashLog.Step($"WARNING Extensions NOT loaded ({string.Join(", ", records.Select(r => r.Id))}): " +
                          "environment was created without AreBrowserExtensionsEnabled");
            if (!_extensionFallbackToasted)
            {
                _extensionFallbackToasted = true;
                ShowToast("Browser extensions could not load in this session. Restart the app; " +
                          "if it repeats, update the Microsoft Edge WebView2 Runtime.");
            }
            return;
        }

        await _extensionEnsureGate.WaitAsync();
        try
        {
            IReadOnlyList<CoreWebView2BrowserExtension> present;
            try
            {
                present = await profile.GetBrowserExtensionsAsync()
                    .WaitAsync(TimeSpan.FromSeconds(15));
            }
            catch (Exception ex)
            {
                _extensionsNeedRetry = true;
                CrashLog.Write("ExtensionListProfile", ex);
                CrashLog.Step($"Extensions: could not list profile extensions ({serviceId}): {ex.Message}");
                if (_extensionFailureToasted.Add("(profile)"))
                    ShowToast($"Browser extensions could not be checked: {ex.Message}");
                return;
            }
            CrashLog.Step($"Extensions in shared profile ({serviceId}): {present.Count} " +
                          $"[{string.Join(", ", present.Select(e => $"{e.Id} enabled={e.IsEnabled}"))}]");

            var allLoaded = true;
            foreach (var record in records)
            {
                var existing = string.IsNullOrWhiteSpace(record.ExtensionId) ? null
                    : present.FirstOrDefault(e =>
                        string.Equals(e.Id, record.ExtensionId, StringComparison.OrdinalIgnoreCase));
                if (existing is not null)
                {
                    CrashLog.Step($"Extension already in profile {record.Id} id={existing.Id} " +
                                  $"enabled={existing.IsEnabled} (left as-is)");
                    continue;
                }

                var folder = PluginPackageInstaller.ResolveExtensionDirectory(record);
                if (folder is null)
                {
                    allLoaded = false;
                    CrashLog.Step($"Extension FAILED {record.Id}: no manifest.json under " +
                                  $"'{record.InstallDirectory}' — reinstall it from Plugins");
                    if (_extensionFailureToasted.Add(record.Id))
                        ShowToast($"{record.Id} extension files are missing. Reinstall it from Plugins.");
                    continue;
                }

                try
                {
                    var manifest = PluginPackageInstaller.InspectExtensionManifest(folder);
                    CrashLog.Step($"Extension loading {record.Id} expectedId={record.ExtensionId ?? "(none)"} " +
                                  $"path={folder} manifest='{manifest.Name}' mv={manifest.ManifestVersion}");
                    var started = DateTime.UtcNow;
                    var extension = await profile.AddBrowserExtensionAsync(folder)
                        .WaitAsync(TimeSpan.FromSeconds(30));
                    CrashLog.Step($"Extension loaded {record.Id} id={extension.Id} name='{extension.Name}' " +
                                  $"enabled={extension.IsEnabled} in {(DateTime.UtcNow - started).TotalMilliseconds:0}ms");
                    if (!string.Equals(extension.Id, record.ExtensionId, StringComparison.OrdinalIgnoreCase))
                    {
                        // Unpacked folder without a manifest "key" gets a
                        // path-derived id, not the catalog/store id. Persist
                        // the real one so future checks match instead of
                        // re-adding a duplicate every start.
                        CrashLog.Step($"Extension id differs for {record.Id}: record={record.ExtensionId ?? "(none)"} " +
                                      $"actual={extension.Id} — persisting actual id");
                        PluginPackageInstaller.RecordExtensionId(record.Id, extension.Id);
                    }
                    if (!extension.IsEnabled)
                    {
                        await extension.EnableAsync(true)
                            .WaitAsync(TimeSpan.FromSeconds(15));
                        CrashLog.Step($"Extension enabled {record.Id} id={extension.Id}");
                    }
                    _extensionFailureToasted.Remove(record.Id);
                }
                catch (TimeoutException ex)
                {
                    allLoaded = false;
                    // The add may still complete in the background; the next
                    // service init re-checks and skips it if it landed.
                    CrashLog.Write($"ExtensionLoadTimeout {record.Id}", ex);
                    CrashLog.Step($"Extension load TIMED OUT {record.Id} path={folder} (may still finish; will re-check)");
                    if (_extensionFailureToasted.Add(record.Id))
                        ShowToast($"{record.Id} extension is taking too long to load. Reload the page in a moment.");
                }
                catch (Exception ex)
                {
                    allLoaded = false;
                    CrashLog.Write($"ExtensionLoad {record.Id}", ex);
                    CrashLog.Step($"Extension FAILED {record.Id} path={folder}: {ex.Message}");
                    if (_extensionFailureToasted.Add(record.Id))
                        ShowToast($"{record.Id} extension could not load: {ex.Message}");
                }
            }
            _extensionsNeedRetry = !allLoaded;
        }
        finally { _extensionEnsureGate.Release(); }
    }

    private void HookWebViewEvents(string serviceId, CoreWebView2 core)
    {
        // AudioContext tracking for hearing-output routing; must run
        // before page scripts create contexts.
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserOutputHookScript)
            .ContinueWith(t =>
            {
                if (t.IsFaulted) CrashLog.Write("BrowserOutputHook", t.Exception!.GetBaseException());
            }, TaskScheduler.Default);
        core.DocumentTitleChanged += (_, _) =>
        {
            if (serviceId == _activeServiceId) Dispatcher.BeginInvoke(UpdateNowPlaying);
        };
        core.SourceChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (serviceId != _activeServiceId || !IsRealPage(core.Source)) return;
            AddressBox.Text = core.Source;
            _prefs.LastUrl = core.Source;
            AddRecent(core.Source);
            QueueSave();
        });
        core.NavigationStarting += (_, e) =>
            CrashLog.Step($"NavigationStarting {serviceId} -> {e.Uri}");
        core.NavigationCompleted += (_, e) =>
        {
            CrashLog.Step($"NavigationCompleted {serviceId} success={e.IsSuccess} " +
                          $"status={e.WebErrorStatus} source='{core.Source}'");
            if (e.IsSuccess)
            {
                _navigationRetried.Remove(serviceId);
                _ = ApplyBrowserOutputAsync(BrowserOutputName(), toast: false);
                return;
            }
            // Retry a failed first navigation exactly once (transient
            // network / process hiccup). OperationCanceled means a newer
            // navigation superseded this one — never fight it.
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            if (!_lastNavigationTarget.TryGetValue(serviceId, out var target)) return;
            if (!_navigationRetried.Add(serviceId)) return;
            CrashLog.Step($"Navigation retry {serviceId} -> {target}");
            Dispatcher.BeginInvoke(() =>
            {
                try { core.Navigate(target); }
                catch (Exception ex) { CrashLog.Write("NavigationRetry", ex); }
            });
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true; // navigate in place, no tab sprawl
            if (!string.IsNullOrWhiteSpace(e.Uri))
            {
                _navigatedServices.Add(serviceId);
                _lastNavigationTarget[serviceId] = e.Uri;
                core.Navigate(e.Uri);
            }
        };
        core.ProcessFailed += (_, e) =>
        {
            CrashLog.Step($"WebView process failed ({serviceId}): {e.ProcessFailedKind}");
            // A dead renderer can leave a blank page; if we never got a
            // real page, the next OpenService click re-navigates home.
            if (!IsRealPage(core.Source)) _navigatedServices.Remove(serviceId);
            Dispatcher.BeginInvoke(() =>
                ShowToast($"{MusicServices.ById(serviceId).Name} browser process restarted. Reload if the page is blank."));
        };
        try
        {
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) => OnWebResourceRequested(core, e);
        }
        catch (Exception ex)
        {
            // AdBlock plumbing must never take the browser down with it.
            CrashLog.Write("AdBlockFilter", ex);
        }
    }

    private void OnWebResourceRequested(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        // Whole handler fails open: an exception here must never break a
        // navigation or leave a blank page.
        try
        {
            if (!_adBlock.IsEnabled) return;
            // Never block the top-level document itself.
            if (e.ResourceContext == CoreWebView2WebResourceContext.Document) return;
            var type = e.ResourceContext switch
            {
                CoreWebView2WebResourceContext.Script => "script",
                CoreWebView2WebResourceContext.Image => "image",
                CoreWebView2WebResourceContext.Stylesheet => "stylesheet",
                CoreWebView2WebResourceContext.Media => "media",
                CoreWebView2WebResourceContext.Font => "font",
                CoreWebView2WebResourceContext.XmlHttpRequest => "xmlhttprequest",
                CoreWebView2WebResourceContext.Fetch => "fetch",
                CoreWebView2WebResourceContext.Websocket => "websocket",
                _ => "other"
            };
            if (_adBlock.ShouldBlock(e.Request.Uri, core.Source, type, e.Request.Method))
                e.Response = core.Environment.CreateWebResourceResponse(
                    null, 204, "Blocked by X-TREME PLAY'S AdBlock", string.Empty);
        }
        catch (Exception ex) { CrashLog.Write("AdBlockRequest", ex); } // fail open
    }

    private void BuildServiceTabs()
    {
        ServiceTabs.Children.Clear();
        foreach (var id in _prefs.PinnedServiceIds)
        {
            var service = MusicServices.ById(id);
            var chip = Btn(service.Name, () => _ = OpenServiceAsync(id),
                id == _activeServiceId && _currentPanel == "browser" ? "ChipButtonSelected" : "ChipButton");
            ServiceTabs.Children.Add(chip);
        }
        ServiceTabs.Children.Add(Btn("All Services", () => ShowPanel("services"), "ChipButton"));
        var custom = Btn("Custom URL", () =>
        {
            AddressBox.Focus();
            AddressBox.SelectAll();
            ShowToast("Type any http/https address and press Enter.");
        }, "ChipButton");
        ServiceTabs.Children.Add(custom);
    }

    private void AddRecent(string url)
    {
        if (SettingsStore.NormalizeWebUrl(url) is null) return;
        _prefs.RecentUrls.RemoveAll(u => u.Equals(url, StringComparison.OrdinalIgnoreCase));
        _prefs.RecentUrls.Insert(0, url);
        _prefs.RecentUrls = _prefs.RecentUrls.Take(20).ToList();
    }

    private async Task PollBrowserStateSoonAsync()
    {
        await Task.Delay(350);
        await PollBrowserStateAsync();
        await Task.Delay(650);
        await PollBrowserStateAsync();
    }

    private async Task PollBrowserStateAsync()
    {
        var webView = ActiveWebView();
        if (webView?.CoreWebView2 is null) return;
        try
        {
            var json = await webView.CoreWebView2.ExecuteScriptAsync(
                "(function(){var ms=[].slice.call(document.querySelectorAll('video,audio'));" +
                "var md=navigator.mediaSession&&navigator.mediaSession.metadata;" +
                "var st=navigator.mediaSession?navigator.mediaSession.playbackState:'';" +
                "return JSON.stringify({playing:ms.some(function(m){return !m.paused&&!m.ended;})||st==='playing'," +
                "title:md?md.title:'',artist:md?md.artist:''," +
                "state:navigator.mediaSession?navigator.mediaSession.playbackState:''});})()");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.String)
            {
                using var inner = JsonDocument.Parse(root.GetString() ?? "{}");
                ApplyBrowserState(inner.RootElement);
            }
            else ApplyBrowserState(root);
        }
        catch { /* page navigating; next poll retries */ }
    }

    private void ApplyBrowserState(JsonElement root)
    {
        var playing = root.TryGetProperty("playing", out var p) && p.ValueKind == JsonValueKind.True;
        var title = root.TryGetProperty("title", out var t) ? t.GetString() : null;
        var artist = root.TryGetProperty("artist", out var a) ? a.GetString() : null;
        var changed = playing != _browserPlaying ||
                      (title ?? string.Empty) != (_mediaSession?.Title ?? string.Empty);
        _browserPlaying = playing;
        _mediaSession = string.IsNullOrWhiteSpace(title)
            ? null
            : (title.Trim(), string.IsNullOrWhiteSpace(artist) ? null : artist.Trim(),
               MusicServices.ById(_activeServiceId).Name);
        if (changed) UpdateNowPlaying();
    }

    private void BrowserBack_Click(object sender, RoutedEventArgs e)
    {
        var core = ActiveWebView()?.CoreWebView2;
        if (core is { CanGoBack: true }) core.GoBack();
    }

    private void BrowserForward_Click(object sender, RoutedEventArgs e)
    {
        var core = ActiveWebView()?.CoreWebView2;
        if (core is { CanGoForward: true }) core.GoForward();
    }

    private void BrowserReload_Click(object sender, RoutedEventArgs e) =>
        ActiveWebView()?.CoreWebView2?.Reload();

    private async void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        try
        {
            var url = SettingsStore.ResolveAddressInput(AddressBox.Text);
            ShowPanel("browser");
            var webView = await EnsureWebViewAsync(_activeServiceId);
            var core = webView.CoreWebView2
                ?? throw new InvalidOperationException("Browser core did not initialise.");
            ApplyServiceKeepAlive();
            BrowserHost.UpdateLayout();
            NavigateService(_activeServiceId, core, url, "address-bar");
        }
        catch (Exception ex)
        {
            CrashLog.Write("AddressBarNavigate", ex);
            ShowToast($"Could not open that address: {ex.Message}");
        }
    }

    private void BookmarkPage_Click(object sender, RoutedEventArgs e)
    {
        var core = ActiveWebView()?.CoreWebView2;
        if (core is null) { ShowToast("Open a page first."); return; }
        ShowBookmarkDialog(new Bookmark
        {
            Title = TitleResolver.CleanBrowserTitle(core.DocumentTitle) is { Length: > 0 } cleaned
                ? cleaned : core.DocumentTitle,
            Url = core.Source
        }, isNew: true);
    }

    private void Account_Click(object sender, RoutedEventArgs e)
    {
        // Navigate DIRECTLY — no confirmation dialog. The old dialog was
        // a WPF overlay, and the WebView2 HWND always paints above WPF
        // content in the same window (airspace), so the dialog card and
        // its buttons were hidden behind the page: clicking Account
        // appeared to do nothing.
        // accounts.google.com is the login-appropriate entry point: it
        // shows sign-in when signed out and the account home/chooser
        // when already signed in (myaccount.google.com would bounce a
        // signed-out user through sign-in and land on account settings
        // instead). All service WebViews share one persistent profile
        // (AppPaths.BrowserUserDataDirectory), so signing in here also
        // signs in YouTube / YouTube Music, and Spotify's
        // "Continue with Google". Back returns to the previous page.
        CrashLog.Step($"Account click -> Google sign-in in {_activeServiceId} view");
        _ = OpenServiceAsync(_activeServiceId, "https://accounts.google.com/");
    }

    private void UpdateAdBlockChip() =>
        AdBlockChipText.Text = _adBlock.IsEnabled
            ? $"AdBlock: {_adBlock.BlockedToday} blocked today"
            : "AdBlock: off";

    private async Task EnableAdBlockIfWantedAsync()
    {
        UpdateAdBlockChip();
        if (!_prefs.AdBlockingEnabled) return;
        var payload = PluginPackageInstaller.GetPayloadFile("brave-adblock", "xtreme_adblock_bridge.dll");
        if (payload is null) return; // plugin not installed yet; Plugins panel explains
        try
        {
            var rules = await _adBlock.EnableAsync(payload);
            CrashLog.Step($"AdBlock enabled with {rules} rules");
            UpdateAdBlockChip();
        }
        catch (Exception ex)
        {
            CrashLog.Write("AdBlockEnable", ex);
            ShowToast($"AdBlock could not start: {ex.Message}");
        }
    }

    // ------------------------------------------------ browser music output
    // WebView2 has no managed per-device audio API, so browser music is
    // routed with the standard web platform API: enumerateDevices +
    // setSinkId, matched by device label. Known limits, handled below:
    //  * Labels are blank until the origin has media permission, and
    //    setSinkId to a non-default device needs authorization. We never
    //    auto-grant microphone permission to a music site; instead a
    //    deviceId that matched once is cached per origin (localStorage)
    //    and reused while it still enumerates, and blank labels are
    //    reported honestly instead of silently playing elsewhere.
    //  * Routing is per media element; SPA-created elements and
    //    AudioContexts (some players) are covered by a document-created
    //    hook + a light interval that only calls setSinkId when the
    //    sink actually differs (re-setting every 2 s caused glitches).
    //  * Duplicate labels are ambiguous: never guess between two
    //    identically named devices.
    private string? BrowserOutputName() =>
        _prefs.BrowserOutputDeviceId is null ? null
        : _prefs.BrowserOutputDeviceName
          ?? _prefs.ListenOutputDeviceName
          ?? AudioEndpointDiscovery.GetEndpointName(_prefs.BrowserOutputDeviceId)
          ?? _endpoints.FirstOrDefault(o => o.Id == _prefs.BrowserOutputDeviceId)?.Name;

    /// <summary>Installed once per WebView: tracks AudioContexts so the
    /// output script can route them too, and remembers the target across
    /// navigations of the same origin.</summary>
    private const string BrowserOutputHookScript = """
        (() => {
          if (window.__xtOutputHooked) return;
          window.__xtOutputHooked = true;
          window.__xtAudioContexts = [];
          try {
            const saved = localStorage.getItem('xt-output-target');
            if (saved) window.__xtOutputTarget = saved;
          } catch (e) { }
          const Native = window.AudioContext || window.webkitAudioContext;
          if (Native) {
            const Wrapped = function (...args) {
              const ctx = new Native(...args);
              window.__xtAudioContexts.push(ctx);
              if (window.__xtApplyOutput) window.__xtApplyOutput();
              return ctx;
            };
            Wrapped.prototype = Native.prototype;
            window.AudioContext = Wrapped;
            if (window.webkitAudioContext) window.webkitAudioContext = Wrapped;
          }
        })();
        """;

    private static string BrowserOutputScript(string? deviceName)
    {
        var target = JsonSerializer.Serialize(deviceName ?? "");
        return $$"""
            (async () => {
              const target = {{target}};
              window.__xtOutputTarget = target;
              try {
                if (target) localStorage.setItem('xt-output-target', target);
                else localStorage.removeItem('xt-output-target');
              } catch (e) { }
              const norm = s => (s || '').toLowerCase()
                .replace(/^(default|communications)\s*-\s*/, '')
                .replace(/[^\p{L}\p{N}]+/gu, '');
              async function resolveSink() {
                if (!target) return { sink: '' };
                if (!navigator.mediaDevices || !navigator.mediaDevices.enumerateDevices)
                  return { error: 'no-api' };
                const devices = await navigator.mediaDevices.enumerateDevices();
                const outs = devices.filter(d => d.kind === 'audiooutput');
                const nt = norm(target);
                const labelled = outs.filter(d => norm(d.label));
                const exact = labelled.filter(d => norm(d.label) === nt);
                if (exact.length === 1) return { sink: exact[0].deviceId, cache: true };
                if (exact.length > 1) return { error: 'ambiguous:' + target };
                const partial = labelled.filter(d => {
                  const nl = norm(d.label);
                  return nl.length >= 4 && nt.length >= 4 && (nl.includes(nt) || nt.includes(nl));
                });
                if (partial.length === 1) return { sink: partial[0].deviceId, cache: true };
                if (partial.length > 1) return { error: 'ambiguous:' + target };
                // Labels blank (no media permission on this origin) or
                // name drifted: reuse the id that matched before, if it
                // still enumerates on this origin.
                try {
                  const cached = localStorage.getItem('xt-sink:' + nt);
                  if (cached && outs.some(d => d.deviceId === cached))
                    return { sink: cached };
                } catch (e) { }
                if (labelled.length === 0) return { error: 'no-labels' };
                return { error: 'not-found:' + labelled.map(d => d.label).join('|') };
              }
              async function apply() {
                try {
                  const resolved = await resolveSink();
                  if (resolved.error) return resolved.error;
                  const sink = resolved.sink;
                  if (resolved.cache && sink) {
                    try { localStorage.setItem('xt-sink:' + norm(target), sink); } catch (e) { }
                  }
                  let applied = 0, already = 0, failed = 0;
                  for (const m of document.querySelectorAll('video,audio')) {
                    if (!m.setSinkId) continue;
                    if ((m.sinkId || '') === sink) { already++; continue; }
                    try { await m.setSinkId(sink); applied++; }
                    catch (e) { failed++; }
                  }
                  for (const ctx of (window.__xtAudioContexts || [])) {
                    if (!ctx.setSinkId) continue;
                    const current = typeof ctx.sinkId === 'string' ? ctx.sinkId : '';
                    if (current === sink) { already++; continue; }
                    try { await ctx.setSinkId(sink); applied++; }
                    catch (e) { failed++; }
                  }
                  if (applied + already === 0 && failed > 0) return 'error:setSinkId-rejected';
                  return 'ok:' + applied + '+' + already;
                } catch (e) { return 'error:' + e.message; }
              }
              window.__xtApplyOutput = apply;
              if (window.__xtOutputTimer) clearInterval(window.__xtOutputTimer);
              window.__xtOutputTimer = setInterval(() => { apply(); }, 3000);
              if (navigator.mediaDevices && !window.__xtDeviceChangeHooked) {
                window.__xtDeviceChangeHooked = true;
                navigator.mediaDevices.addEventListener('devicechange', () => { apply(); });
              }
              return await apply();
            })()
            """;
    }

    private async Task<string> ApplyBrowserOutputToAsync(CoreWebView2 core)
    {
        try
        {
            var result = await core.ExecuteScriptAsync(BrowserOutputScript(BrowserOutputName()));
            var text = JsonSerializer.Deserialize<string>(result) ?? result;
            CrashLog.Step($"Browser output apply -> {text}");
            return text;
        }
        catch (Exception ex)
        {
            CrashLog.Write("BrowserOutput", ex);
            return "error:" + ex.Message;
        }
    }

    /// <summary>Apply the hearing device to every open service page.
    /// Returns the per-page results so callers can report honestly.</summary>
    private async Task<IReadOnlyList<string>> ApplyBrowserOutputAsync(string? deviceName, bool toast)
    {
        var cores = _webViews.Values
            .Select(v => v.CoreWebView2).Where(c => c is not null).Cast<CoreWebView2>().ToList();
        if (cores.Count == 0)
        {
            if (toast) ShowToast(
                $"Hearing output: {deviceName ?? "System default"}. Browser music applies when a service opens.");
            return [];
        }
        var results = new List<string>();
        // Primary route: Windows per-app policy moves the whole
        // WebView2 process tree, even when the page hides device
        // labels from setSinkId. The script below stays as fallback.
        foreach (var pid in cores.Select(c => c.BrowserProcessId).Distinct())
        {
            if (PerAppAudioRouting.RouteProcessTree(pid, _prefs.BrowserOutputDeviceId))
                results.Add("ok:per-app");
        }
        foreach (var core in cores) results.Add(await ApplyBrowserOutputToAsync(core));
        if (!toast) return results;
        if (results.Any(r => r.StartsWith("ok", StringComparison.Ordinal)))
            ShowToast($"Hearing output: {deviceName ?? "System default"}");
        else if (results.Any(r => r.StartsWith("no-labels", StringComparison.Ordinal)))
            ShowToast("Browser music could not be moved: the page does not expose device names. " +
                      "SFX and Downloads already use the chosen output.");
        else if (results.Any(r => r.StartsWith("ambiguous", StringComparison.Ordinal)))
            ShowToast("Browser music could not be moved: two output devices have the same name. " +
                      "Rename one in Windows sound settings, then Save again.");
        else
            ShowToast("Browser music output will apply when the service page reloads or reopens.");
        return results;
    }
}
