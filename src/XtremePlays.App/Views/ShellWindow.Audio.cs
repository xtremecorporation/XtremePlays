using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using NAudio.CoreAudioApi;
using XtremePlays.App.Controls;
using XtremePlays.App.Services;

namespace XtremePlays.App.Views;

public partial class ShellWindow
{
    private IReadOnlyList<AudioEndpointInfo> _endpoints = [];
    private bool _endpointsLoaded;
    private string _audioStatus = string.Empty;
    // VB-CABLE requirement prompt: shown only here in Audio Studio
    // (and from Start sharing), never at launch. "Later" silences the
    // card for this session; the permanent install button stays in
    // Settings and in the Output card below.
    // Unified hearing output: selecting a device applies everywhere
    // immediately (no Start Sharing, no extra save step needed).
    private string? _pendingHearingId;
    private bool _hearingDirty;
    // Sharing start/restart serialization + fault auto-recovery budget.
    private readonly SemaphoreSlim _sharingGate = new(1, 1);
    private bool _sharingRestartPending;
    private int _sharingFaultStreak;
    private DateTime _lastSharingFaultAt = DateTime.MinValue;
    private DateTime _lastBrowserCaptureRetryAt = DateTime.MinValue;

    private async void BuildAudioPanel()
    {
        AudioContent.Children.Clear();
        if (!_endpointsLoaded)
        {
            AudioContent.Children.Add(CompactCard(Text("Finding audio devices…")));
            try
            {
                _endpoints = await AudioEndpointDiscovery.DiscoverAsync();
                _endpointsLoaded = true;
            }
            catch (Exception ex)
            {
                CrashLog.Write("EndpointDiscovery", ex);
                _audioStatus = $"Could not list audio devices: {ex.Message}";
                _endpointsLoaded = true;
            }
            if (_currentPanel == "audio") BuildAudioPanel();
            return;
        }

        // Virtual-cable capture (CABLE Output) is NOT a microphone: picking
        // it feeds the mix back into itself (endless voice repeat).
        var microphones = _endpoints.Where(e => e.Direction == "Capture" && !e.IsVirtualCable).ToList();
        var outputs = _endpoints.Where(e => e.Direction == "Render").ToList();
        var cable = outputs.FirstOrDefault(e => e.IsVirtualCable);
        if (_prefs.SelectedAudioOutputId is null && cable is not null)
            _prefs.SelectedAudioOutputId = cable.Id;
        // Sanitize a saved selection that is a virtual cable or gone.
        _prefs.SelectedMicrophoneIds = _prefs.SelectedMicrophoneIds
            .Where(id => microphones.Any(m => m.Id == id)).ToList();
        if (_prefs.SelectedMicrophoneIds.Count == 0 && microphones.Count > 0)
        {
            var defaultMic = AudioEndpointDiscovery.GetDefaultEndpointId(DataFlow.Capture, Role.Communications);
            _prefs.SelectedMicrophoneIds.Add(
                microphones.FirstOrDefault(m => m.Id == defaultMic)?.Id ?? microphones[0].Id);
        }
        // Call output must be a virtual cable; sanitize a saved speaker pick.
        if (_prefs.SelectedAudioOutputId is not null &&
            outputs.FirstOrDefault(o => o.Id == _prefs.SelectedAudioOutputId) is { IsVirtualCable: false })
            _prefs.SelectedAudioOutputId = cable?.Id;
        // Hearing device must be a real speaker/headphone that still
        // exists; a vanished choice falls back to system default.
        NormalizeHearingPrefs();
        if (_prefs.ListenOutputDeviceId is not null &&
            outputs.FirstOrDefault(o => o.Id == _prefs.ListenOutputDeviceId) is not { IsVirtualCable: false })
        {
            SetHearingPrefs(null, null);
            QueueSave();
        }
        if (!_hearingDirty)
            _pendingHearingId = _prefs.ListenOutputDeviceId ?? "";

        // Sources — one small microphone dropdown; browser + soundboard automatic
        var sources = new StackPanel();
        sources.Children.Add(SectionTitle("Sources"));
        sources.Children.Add(CaptionLabel("Microphone"));
        var selectedMicId = _prefs.SelectedMicrophoneIds.FirstOrDefault();
        sources.Children.Add(ThemedDropdown(
            microphones.Select(m => (m.Id, m.Name)).ToList(), selectedMicId,
            microphones.Count == 0 ? "No microphone found" : "Select microphone",
            microphones.Count > 0,
            id =>
            {
                _prefs.SelectedMicrophoneIds = [id];
                _prefs.SelectedMicrophoneId = id;
                QueueSave();
                var name = microphones.FirstOrDefault(m => m.Id == id)?.Name ?? "microphone";
                if (_sharing)
                {
                    ShowToast($"Microphone: {name}. Reconnecting sharing…");
                    _ = RestartSharingAsync("microphone changed");
                }
                else ShowToast($"Microphone: {name}");
            }));
        var browserChip = Chip(_sharing ? "LIVE" : "AUTO", gradient: _sharing);
        browserChip.Margin = new Thickness(0);
        sources.Children.Add(CompactSettingRow("Browser music", "Automatic — in-app music joins the mix.", browserChip));
        var sfxChip = Chip("AUTO", gradient: false);
        sfxChip.Margin = new Thickness(0);
        sources.Children.Add(CompactSettingRow("Soundboard", "Automatic — SFX joins the mix (music mute does not stop SFX). Downloads join as music.", sfxChip));
        sources.Children.Add(CompactSettingRow("AI noise reduction",
            "RNNoise AI removes fan/room noise from your voice.",
            Toggle(_prefs.NoiseReductionEnabled, v =>
            {
                _prefs.NoiseReductionEnabled = v; QueueSave();
                if (_sharing) _ = RestartSharingAsync("noise reduction changed");
            })));
        AudioContent.Children.Add(CompactCard(sources));

        // Levels — Master / Music / Voice / Soundboard
        var levels = new StackPanel();
        levels.Children.Add(SectionTitle("Levels"));
        levels.Children.Add(GainRow("Master", _prefs.MasterVolumePercent, v =>
        { _prefs.MasterVolumePercent = v; ApplyGains(); QueueSave(); }));
        levels.Children.Add(GainRow("Music", _prefs.MusicVolumePercent, v =>
        { _prefs.MusicVolumePercent = v; ApplyGains(); QueueSave(); }));
        levels.Children.Add(GainRow("Voice", _prefs.VoiceVolumePercent, v =>
        { _prefs.VoiceVolumePercent = v; ApplyGains(); QueueSave(); }));
        levels.Children.Add(GainRow("Soundboard", _prefs.SfxVolumePercent, v =>
        { _prefs.SfxVolumePercent = v; _sfx.Volume = v / 100f; QueueSave(); }));
        levels.Children.Add(new VisualizerControl { BarCount = 28, Height = 24, Margin = new Thickness(0, 4, 0, 0) });
        AudioContent.Children.Add(CompactCard(levels));

        // Hearing — ONE output for everything the user hears: browser
        // music, SFX, Downloads and the sharing monitor. Select, then
        // Save & Apply: it takes effect immediately, sharing or not —
        // Start Sharing is never required to change where you hear.
        var hearing = new StackPanel();
        hearing.Children.Add(SectionTitle("Hearing"));
        var realOutputs = outputs.Where(o => !o.IsVirtualCable).ToList();
        hearing.Children.Add(CaptionLabel("Hearing output — browser music, SFX and Downloads play here. Selecting applies immediately."));
        var hearingItems = new List<(string, string)> { ("", "System default (Windows)") };
        hearingItems.AddRange(realOutputs.Select(o => (o.Id, o.Name)));
        hearing.Children.Add(ThemedDropdown(hearingItems,
            _pendingHearingId ?? "", "System default (Windows)", true,
            id =>
            {
                // Selection applies immediately: browser music, SFX,
                // Downloads and monitor all move together, no extra
                // step. The button below only reflects saved state.
                _pendingHearingId = id;
                _hearingDirty = id != (_prefs.ListenOutputDeviceId ?? "");
                _ = SaveHearingAsync();
            }));
        var saveHearing = CompactBtn(
            _hearingDirty ? "Save & Apply hearing output" : "Hearing output saved",
            () => _ = SaveHearingAsync(),
            _hearingDirty ? "PrimaryButton" : "GlassButton", height: 40, fontSize: 13.5);
        saveHearing.IsEnabled = _hearingDirty;
        var saveRow = Row(saveHearing);
        saveRow.Margin = new Thickness(0, 0, 0, 10);
        hearing.Children.Add(saveRow);
        var hearingName = _prefs.ListenOutputDeviceId is null
            ? $"System default ({AudioEndpointDiscovery.ResolveListenRenderEndpoint()?.Name ?? "Windows"})"
            : _prefs.ListenOutputDeviceName
              ?? realOutputs.FirstOrDefault(o => o.Id == _prefs.ListenOutputDeviceId)?.Name
              ?? "chosen device";
        var micName = microphones.FirstOrDefault(m => m.Id == selectedMicId)?.Name ?? "no microphone";
        var routing = Text(
            $"You hear: {hearingName} — browser music + SFX + Downloads.\n" +
            $"Call / Discord hears: {cable?.Name ?? "virtual cable (not installed)"} — your voice + music + SFX. " +
            "In Discord, choose CABLE Output as the microphone.\n" +
            $"Microphone: {micName}.", "CaptionText");
        routing.Margin = new Thickness(0, 0, 0, 10);
        hearing.Children.Add(routing);
        hearing.Children.Add(CompactSettingRow("Monitor while sharing",
            "Hear the music and SFX yourself on the hearing output while sharing. Your voice is excluded, so no feedback.",
            Toggle(_prefs.MonitorEnabled, v =>
            {
                _prefs.MonitorEnabled = v; QueueSave();
                if (_sharing) _ = RestartSharingAsync("monitor changed");
            })));
        AudioContent.Children.Add(CompactCard(hearing));

        // Output — call cable
        var output = new StackPanel();
        output.Children.Add(SectionTitle("Output"));
        output.Children.Add(CaptionLabel("Call output (virtual cable)"));
        output.Children.Add(ThemedDropdown(
            outputs.Where(o => o.IsVirtualCable).Select(o => (o.Id, o.Name)).ToList(), _prefs.SelectedAudioOutputId,
            outputs.Count == 0 ? "No output devices found" : "Select call output",
            outputs.Count > 0,
            id =>
            {
                _prefs.SelectedAudioOutputId = id; QueueSave();
                if (_sharing)
                {
                    ShowToast("Call output changed. Reconnecting sharing…");
                    _ = RestartSharingAsync("call output changed");
                }
            }));
        output.Children.Add(CaptionLabel(cable is null
            ? "VB-CABLE not detected. Install it from Full Setup to share audio into calls."
            : "VB-CABLE detected. In your call app, choose CABLE Output as the microphone."));
        output.Children.Add(CompactSettingRow("Quick mute voice",
            $"Hotkey {_prefs.VoiceMuteHotkey}. Music hotkey {_prefs.MusicMuteHotkey}. Rebind in Settings.",
            Toggle(_voiceMuted, v => SetVoiceMuted(v))));
        var refreshRow = Row(CompactBtn("Refresh devices", () =>
        { _endpointsLoaded = false; BuildAudioPanel(); }));
        refreshRow.Margin = new Thickness(0, 2, 0, 0);
        output.Children.Add(refreshRow);
        AudioContent.Children.Add(CompactCard(output));

        // Start sharing — compact primary action, not a hero block.
        var hero = new StackPanel();
        var heroTitle = SectionTitle(_sharing ? "Sharing is live" : "Start sharing");
        heroTitle.Margin = new Thickness(0, 0, 0, 4);
        hero.Children.Add(heroTitle);
        var heroBody = Text(
            "Capture starts only when you press Start. Nothing is recorded or uploaded — " +
            "audio is mixed in memory and sent to your virtual cable.");
        heroBody.FontSize = 12.5;
        heroBody.LineHeight = 17;
        hero.Children.Add(heroBody);
        if (_audioStatus.Length > 0)
        {
            var status = Text(_audioStatus, "CaptionText");
            status.Margin = new Thickness(0, 6, 0, 0);
            hero.Children.Add(status);
        }
        var shareButton = _sharing
            ? CompactBtn("Stop sharing", StopSharing, "DangerButton", height: 42, fontSize: 13.5)
            : CompactBtn("Start sharing", () => _ = StartSharingAsync(), "PrimaryButton", height: 42, fontSize: 13.5);
        var shareRow = Row(shareButton);
        shareRow.Margin = new Thickness(0, 10, 0, 0);
        hero.Children.Add(shareRow);
        var heroCard = CompactCard(hero);
        heroCard.Padding = new Thickness(16, 14, 16, 14);
        heroCard.Margin = new Thickness(0);
        AudioContent.Children.Add(heroCard);
    }

    // ------------------------------------------------------------ compact themed building blocks
    // AuroraComboBox/AuroraCheckBox in Controls.xaml carry no ControlTemplate,
    // so the native Windows chrome shows through. These code-built controls use
    // only DynamicResource theme brushes — no native look anywhere.

    private Border CompactCard(UIElement child)
    {
        var card = Card(child);
        card.Padding = new Thickness(14);
        card.Margin = new Thickness(0, 0, 0, 10);
        card.CornerRadius = new CornerRadius(18);
        return card;
    }

    private TextBlock SectionTitle(string text)
    {
        var title = Text(text, "CardTitle");
        title.FontSize = 14.5;
        title.Margin = new Thickness(0, 0, 0, 8);
        return title;
    }

    private TextBlock CaptionLabel(string text)
    {
        var caption = Text(text, "CaptionText");
        caption.Margin = new Thickness(0, 2, 0, 6);
        return caption;
    }

    private Grid CompactSettingRow(string title, string caption, UIElement control)
    {
        var row = SettingRow(title, caption, control);
        row.Margin = new Thickness(0, 0, 0, 10);
        return row;
    }

    private Button CompactBtn(string label, Action onClick, string style = "GlassButton",
        double height = 38, double fontSize = 13)
    {
        var button = Btn(label, onClick, style);
        button.Height = height;
        button.Padding = new Thickness(18, 0, 18, 0);
        button.FontSize = fontSize;
        return button;
    }

    /// <summary>
    /// Fully custom call-output selector: glass pill (40px, radius 14, chevron)
    /// opening a themed Popup list. Selection writes the same preference and
    /// QueueSave() the old ComboBox SelectionChanged handler did.
    /// </summary>
    private FrameworkElement OutputSelector(IReadOnlyList<AudioEndpointInfo> outputs)
    {
        var selected = outputs.FirstOrDefault(o => o.Id == _prefs.SelectedAudioOutputId);

        var name = new TextBlock
        {
            Text = selected?.Name ?? (outputs.Count == 0 ? "No output devices found" : "Select call output"),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        name.SetResourceReference(TextElement.FontFamilyProperty, "AppFont");

        var chevron = new Path
        {
            Data = Geometry.Parse("M0,0 L9,0 L4.5,5.5 Z"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 2, 0, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(0)
        };
        chevron.SetResourceReference(Shape.FillProperty, "TextSecondaryBrush");

        var pillContent = new Grid();
        pillContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pillContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pillContent.Children.Add(name);
        Grid.SetColumn(chevron, 1);
        pillContent.Children.Add(chevron);

        var pill = new Border
        {
            Height = 40,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 0, 14, 0),
            Margin = new Thickness(0, 0, 0, 10),
            Child = pillContent,
            Cursor = Cursors.Hand,
            Focusable = true
        };
        pill.SetResourceReference(Border.BackgroundProperty, "GlassRaisedBrush");
        pill.SetResourceReference(Border.BorderBrushProperty, "GlassStrokeBrush");

        var list = new StackPanel();
        var popupBorder = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            Child = list,
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 8, Opacity = 0.35 }
        };
        // MiniGlassBrush is the theme's near-opaque glass — readable over content.
        popupBorder.SetResourceReference(Border.BackgroundProperty, "MiniGlassBrush");
        popupBorder.SetResourceReference(Border.BorderBrushProperty, "GlassStrokeBrush");

        var popup = new Popup
        {
            PlacementTarget = pill,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            VerticalOffset = 6,
            Child = popupBorder
        };

        void RefreshItems()
        {
            list.Children.Clear();
            foreach (var device in outputs)
            {
                var captured = device;
                var isSelected = selected is not null && captured.Id == selected.Id;

                var check = new TextBlock
                {
                    Text = "✓",
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    Width = 18,
                    VerticalAlignment = VerticalAlignment.Center,
                    Visibility = isSelected ? Visibility.Visible : Visibility.Hidden
                };
                check.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryBrush");
                check.SetResourceReference(TextElement.FontFamilyProperty, "AppFont");

                var label = new TextBlock
                {
                    Text = captured.Name,
                    FontSize = 13,
                    FontWeight = isSelected ? FontWeights.Bold : FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                label.SetResourceReference(TextBlock.ForegroundProperty,
                    isSelected ? "TextBrush" : "TextSecondaryBrush");
                label.SetResourceReference(TextElement.FontFamilyProperty, "AppFont");

                var itemContent = new Grid();
                itemContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                itemContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                itemContent.Children.Add(check);
                Grid.SetColumn(label, 1);
                itemContent.Children.Add(label);

                var item = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10, 7, 12, 7),
                    Margin = new Thickness(0, 1, 0, 1),
                    Child = itemContent,
                    Cursor = Cursors.Hand
                };
                if (isSelected)
                    item.SetResourceReference(Border.BackgroundProperty, "GlassRaisedBrush");
                else
                    item.Background = Brushes.Transparent;

                item.MouseEnter += (_, _) =>
                {
                    if (!isSelected)
                        item.SetResourceReference(Border.BackgroundProperty, "GlassBrush");
                };
                item.MouseLeave += (_, _) =>
                {
                    if (isSelected)
                        item.SetResourceReference(Border.BackgroundProperty, "GlassRaisedBrush");
                    else
                        item.Background = Brushes.Transparent;
                };
                item.MouseLeftButtonUp += (_, _) =>
                {
                    selected = captured;
                    _prefs.SelectedAudioOutputId = captured.Id;
                    QueueSave();
                    name.Text = captured.Name;
                    popup.IsOpen = false;
                };
                list.Children.Add(item);
            }
        }

        void OpenPopup()
        {
            if (outputs.Count == 0 || _sharing) return;
            popupBorder.Width = pill.ActualWidth;
            RefreshItems();
            popup.IsOpen = true;
        }

        // StaysOpen=false closes on the mouse-down that precedes a click on the
        // pill; ignore the matching mouse-up so the pill toggles instead of
        // instantly reopening.
        var closedAt = DateTime.MinValue;
        popup.Opened += (_, _) =>
        {
            ((RotateTransform)chevron.RenderTransform).Angle = 180;
            pill.SetResourceReference(Border.BorderBrushProperty, "SecondaryBrush");
        };
        popup.Closed += (_, _) =>
        {
            closedAt = DateTime.UtcNow;
            ((RotateTransform)chevron.RenderTransform).Angle = 0;
            pill.SetResourceReference(Border.BorderBrushProperty,
                pill.IsKeyboardFocused ? "SecondaryBrush" : "GlassStrokeBrush");
        };
        pill.MouseLeftButtonUp += (_, _) =>
        {
            if ((DateTime.UtcNow - closedAt).TotalMilliseconds < 250) return;
            if (popup.IsOpen) popup.IsOpen = false;
            else OpenPopup();
        };
        pill.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space or Key.Down)
            {
                if (popup.IsOpen) popup.IsOpen = false;
                else OpenPopup();
                e.Handled = true;
            }
        };
        pill.GotKeyboardFocus += (_, _) =>
            pill.SetResourceReference(Border.BorderBrushProperty, "SecondaryBrush");
        pill.LostKeyboardFocus += (_, _) =>
        {
            if (!popup.IsOpen)
                pill.SetResourceReference(Border.BorderBrushProperty, "GlassStrokeBrush");
        };

        if (_sharing || outputs.Count == 0)
        {
            pill.Opacity = 0.45;
            pill.IsHitTestVisible = false;
            pill.Focusable = false;
            pill.Cursor = Cursors.Arrow;
        }
        return pill;
    }

    /// <summary>
    /// Custom themed check row replacing the native CheckBox: glass pill row,
    /// gradient check box when on. Same toggle semantics as Checked/Unchecked.
    /// </summary>
    private Border CheckRow(string label, bool isChecked, bool enabled, Action<bool> onChanged)
    {
        var current = isChecked;

        var checkGlyph = new TextBlock
        {
            Text = "✓",
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        checkGlyph.SetResourceReference(TextBlock.ForegroundProperty, "OnGradientBrush");
        checkGlyph.SetResourceReference(TextElement.FontFamilyProperty, "AppFont");

        var box = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = checkGlyph,
            VerticalAlignment = VerticalAlignment.Center
        };

        var text = new TextBlock
        {
            Text = label,
            FontSize = 13,
            Margin = new Thickness(10, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        text.SetResourceReference(TextElement.FontFamilyProperty, "AppFont");

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(box);
        Grid.SetColumn(text, 1);
        content.Children.Add(text);

        var row = new Border
        {
            Height = 38,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 0, 6),
            Child = content,
            Cursor = Cursors.Hand,
            Focusable = enabled
        };
        row.SetResourceReference(Border.BackgroundProperty, "GlassBrush");
        row.SetResourceReference(Border.BorderBrushProperty, "GlassStrokeBrush");

        void Apply()
        {
            checkGlyph.Visibility = current ? Visibility.Visible : Visibility.Hidden;
            if (current)
            {
                box.SetResourceReference(Border.BackgroundProperty, "GradientBrush");
                box.BorderBrush = Brushes.Transparent;
                text.FontWeight = FontWeights.SemiBold;
                text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            }
            else
            {
                box.SetResourceReference(Border.BackgroundProperty, "TrackBrush");
                box.SetResourceReference(Border.BorderBrushProperty, "GlassStrokeBrush");
                text.FontWeight = FontWeights.Normal;
                text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            }
        }

        void Toggle()
        {
            current = !current;
            Apply();
            onChanged(current);
        }

        Apply();
        if (enabled)
        {
            row.MouseEnter += (_, _) =>
                row.SetResourceReference(Border.BorderBrushProperty, "SecondaryBrush");
            row.MouseLeave += (_, _) =>
                row.SetResourceReference(Border.BorderBrushProperty,
                    row.IsKeyboardFocused ? "SecondaryBrush" : "GlassStrokeBrush");
            row.MouseLeftButtonUp += (_, _) => Toggle();
            row.KeyDown += (_, e) =>
            {
                if (e.Key is Key.Enter or Key.Space)
                {
                    Toggle();
                    e.Handled = true;
                }
            };
            row.GotKeyboardFocus += (_, _) =>
                row.SetResourceReference(Border.BorderBrushProperty, "SecondaryBrush");
            row.LostKeyboardFocus += (_, _) =>
                row.SetResourceReference(Border.BorderBrushProperty, "GlassStrokeBrush");
        }
        else
        {
            row.Opacity = 0.45;
            row.IsHitTestVisible = false;
            row.Cursor = Cursors.Arrow;
        }
        return row;
    }


    /// <summary>Small custom themed dropdown (glass pill + popup list).</summary>
    private FrameworkElement ThemedDropdown(List<(string Id, string Label)> items,
        string? selectedId, string placeholder, bool enabled, Action<string> onSelect)
    {
        var selected = items.FirstOrDefault(i => i.Id == selectedId);
        var name = new TextBlock
        {
            Text = selected.Label ?? placeholder, FontSize = 13,
            FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        name.SetResourceReference(TextElement.FontFamilyProperty, "AppFont");
        var chevron = new TextBlock { Text = "▾", FontSize = 13, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        chevron.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(name); Grid.SetColumn(chevron, 1); content.Children.Add(chevron);
        var pill = new Border
        {
            Height = 36, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 0, 12, 0), Margin = new Thickness(0, 0, 0, 10),
            Child = content, Cursor = Cursors.Hand, Focusable = enabled
        };
        pill.SetResourceReference(Border.BackgroundProperty, "GlassRaisedBrush");
        pill.SetResourceReference(Border.BorderBrushProperty, "GlassStrokeBrush");
        var list = new StackPanel();
        var popupBorder = new Border
        {
            CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
            Padding = new Thickness(6), Child = list,
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 8, Opacity = 0.35 }
        };
        popupBorder.SetResourceReference(Border.BackgroundProperty, "MiniGlassBrush");
        popupBorder.SetResourceReference(Border.BorderBrushProperty, "GlassStrokeBrush");
        var popup = new Popup
        {
            PlacementTarget = pill, Placement = PlacementMode.Bottom, StaysOpen = false,
            AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade,
            VerticalOffset = 6, Child = popupBorder
        };
        var closedAt = DateTime.MinValue;
        popup.Closed += (_, _) => closedAt = DateTime.UtcNow;
        pill.MouseLeftButtonUp += (_, _) =>
        {
            if (!enabled || (DateTime.UtcNow - closedAt).TotalMilliseconds < 250) return;
            if (popup.IsOpen) { popup.IsOpen = false; return; }
            list.Children.Clear();
            foreach (var item in items)
            {
                var captured = item;
                var isSel = captured.Id == selectedId;
                var label = new TextBlock
                {
                    Text = (isSel ? "✓  " : "    ") + captured.Label, FontSize = 13,
                    FontWeight = isSel ? FontWeights.Bold : FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                label.SetResourceReference(TextBlock.ForegroundProperty, isSel ? "TextBrush" : "TextSecondaryBrush");
                label.SetResourceReference(TextElement.FontFamilyProperty, "AppFont");
                var row = new Border
                {
                    CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 12, 7),
                    Margin = new Thickness(0, 1, 0, 1), Child = label, Cursor = Cursors.Hand,
                    Background = Brushes.Transparent
                };
                if (isSel) row.SetResourceReference(Border.BackgroundProperty, "GlassRaisedBrush");
                row.MouseEnter += (_, _) => { if (!isSel) row.SetResourceReference(Border.BackgroundProperty, "GlassBrush"); };
                row.MouseLeave += (_, _) => { if (!isSel) row.Background = Brushes.Transparent; };
                row.MouseLeftButtonUp += (_, _) =>
                {
                    selectedId = captured.Id; name.Text = captured.Label;
                    popup.IsOpen = false; onSelect(captured.Id);
                };
                list.Children.Add(row);
            }
            popupBorder.Width = Math.Max(pill.ActualWidth, 260);
            popup.IsOpen = true;
        };
        if (!enabled) { pill.Opacity = 0.45; pill.IsHitTestVisible = false; pill.Cursor = Cursors.Arrow; }
        return pill;
    }

    private Grid GainRow(string label, int percent, Action<int> onChanged)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        var name = Text(label);
        name.FontSize = 13;
        name.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(name);
        var slider = new Slider
        {
            Style = (Style)FindResource("AuroraSlider"), Minimum = 0, Maximum = 200, Value = percent,
            Height = 24
        };
        var value = new TextBlock
        {
            Text = $"{percent}%", FontSize = 12.5, FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0)
        };
        value.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryBrush");
        value.SetResourceReference(TextElement.FontFamilyProperty, "AppFont");
        slider.ValueChanged += (_, e) =>
        {
            value.Text = $"{(int)e.NewValue}%";
            if (!_refreshing) onChanged((int)e.NewValue);
        };
        Grid.SetColumn(slider, 1);
        grid.Children.Add(slider);
        Grid.SetColumn(value, 2);
        grid.Children.Add(value);
        return grid;
    }

    private void ApplyGains() => _router.SetGains(
        _prefs.VoiceVolumePercent / 100f,
        _prefs.MusicVolumePercent / 100f,
        _prefs.MasterVolumePercent / 100f);

    private void SetVoiceMuted(bool muted)
    {
        _voiceMuted = muted;
        _router.SetMutes(_voiceMuted, _musicMuted);
        RefreshSidebarMutes();
        ShowToast(muted ? "Voice muted" : "Voice unmuted");
    }

    private void SetMusicMuted(bool muted)
    {
        _musicMuted = muted;
        _router.SetMutes(_voiceMuted, _musicMuted);
        RefreshSidebarMutes();
        ShowToast(muted ? "Music muted" : "Music unmuted");
    }

    // Sidebar quick-mute box (bottom of the sidebar): Music + Voice mute
    // without entering Audio Studio. Same state as the Audio Studio
    // toggle and the global hotkeys — every path goes through
    // SetVoiceMuted/SetMusicMuted, which refresh this box.
    private void SidebarMusicMuteButton_Click(object sender, RoutedEventArgs e)
    {
        SetMusicMuted(!_musicMuted);
        if (_currentPanel == "audio") BuildAudioPanel();
    }

    private void SidebarVoiceMuteButton_Click(object sender, RoutedEventArgs e)
    {
        SetVoiceMuted(!_voiceMuted);
        if (_currentPanel == "audio") BuildAudioPanel();
    }

    private void RefreshSidebarMutes()
    {
        StyleSidebarMute(SidebarMusicMuteButton, SidebarMusicMuteIcon, SidebarMusicMuteLabel,
            _musicMuted, "\uE8D6", "Music");
        StyleSidebarMute(SidebarVoiceMuteButton, SidebarVoiceMuteIcon, SidebarVoiceMuteLabel,
            _voiceMuted, "\uE720", "Voice");
    }

    private void StyleSidebarMute(Button button, TextBlock icon, TextBlock label,
        bool muted, string glyph, string name)
    {
        // Discord-style filled button: live = bold green gradient,
        // muted = bold red gradient with a slash glyph. White text,
        // smooth colour cross-fade + small scale pulse. Literal 0.18s
        // durations (DynamicResource in a Storyboard timeline prevents
        // freezing and crashed startup before).
        var from = muted ? Color.FromRgb(0xFF, 0x45, 0x3A) : Color.FromRgb(0x30, 0xD1, 0x58);
        var to = muted ? Color.FromRgb(0xD7, 0x00, 0x15) : Color.FromRgb(0x24, 0x8A, 0x3D);
        icon.Text = muted ? "\uE74F" : glyph;
        label.Text = muted ? name + " off" : name;
        icon.Foreground = Brushes.White;
        label.Foreground = Brushes.White;
        button.Foreground = Brushes.White;
        button.BorderBrush = new SolidColorBrush(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF));
        var stopFrom = new GradientStop(from, 0);
        var stopTo = new GradientStop(to, 1);
        // Start from the opposite state's colours so the change visibly
        // cross-fades instead of snapping.
        var prevFrom = muted ? Color.FromRgb(0x30, 0xD1, 0x58) : Color.FromRgb(0xFF, 0x45, 0x3A);
        var prevTo = muted ? Color.FromRgb(0x24, 0x8A, 0x3D) : Color.FromRgb(0xD7, 0x00, 0x15);
        stopFrom.Color = prevFrom;
        stopTo.Color = prevTo;
        button.Background = new LinearGradientBrush(
            new GradientStopCollection { stopFrom, stopTo },
            new Point(0, 0), new Point(0, 1));
        var fadeFrom = new System.Windows.Media.Animation.ColorAnimation
        {
            From = prevFrom, To = from,
            Duration = new Duration(TimeSpan.FromSeconds(0.25))
        };
        var fadeTo = new System.Windows.Media.Animation.ColorAnimation
        {
            From = prevTo, To = to,
            Duration = new Duration(TimeSpan.FromSeconds(0.25))
        };
        stopFrom.BeginAnimation(GradientStop.ColorProperty, fadeFrom);
        stopTo.BeginAnimation(GradientStop.ColorProperty, fadeTo);
        button.RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = new ScaleTransform(1, 1);
        button.RenderTransform = scale;
        var pulse = new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames
        {
            Duration = new Duration(TimeSpan.FromSeconds(0.18))
        };
        pulse.KeyFrames.Add(new System.Windows.Media.Animation.EasingDoubleKeyFrame(
            0.94, System.Windows.Media.Animation.KeyTime.FromPercent(0.5)));
        pulse.KeyFrames.Add(new System.Windows.Media.Animation.EasingDoubleKeyFrame(
            1.0, System.Windows.Media.Animation.KeyTime.FromPercent(1.0)));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }

    // ------------------------------------------------------------ hearing prefs
    /// <summary>One hearing device for browser music, SFX, Downloads and
    /// the sharing monitor. Older builds saved SFX and browser outputs
    /// separately; the SFX/listen choice wins and both are re-synced.</summary>
    private void NormalizeHearingPrefs()
    {
        var id = _prefs.ListenOutputDeviceId ?? _prefs.BrowserOutputDeviceId;
        var name = _prefs.ListenOutputDeviceName ?? _prefs.BrowserOutputDeviceName;
        if (_prefs.ListenOutputDeviceId != id || _prefs.BrowserOutputDeviceId != id)
            SetHearingPrefs(id, name);
    }

    private void SetHearingPrefs(string? id, string? name)
    {
        _prefs.ListenOutputDeviceId = id;
        _prefs.BrowserOutputDeviceId = id;
        _prefs.ListenOutputDeviceName = id is null ? null : name;
        _prefs.BrowserOutputDeviceName = id is null ? null : name;
        _prefs.MonitorOutputIds = id is null ? [] : [id];
        _localMonitor.PreferredDeviceId = id;
        _levelMeter.PreferredDeviceId = id;
    }

    /// <summary>Save &amp; Apply: persist immediately, then move every
    /// audible path to the chosen device right now — local monitor
    /// (SFX/Downloads), browser pages (setSinkId), and the sharing
    /// monitor (router restart) — without touching Start Sharing.</summary>
    private async Task SaveHearingAsync()
    {
        var id = string.IsNullOrEmpty(_pendingHearingId) ? null : _pendingHearingId;
        var name = id is null ? null
            : _endpoints.FirstOrDefault(o => o.Id == id)?.Name
              ?? AudioEndpointDiscovery.GetEndpointName(id);
        if (id is not null && !AudioEndpointDiscovery.IsEndpointActive(id))
        {
            ShowToast("That hearing device is no longer available. Refresh devices and choose again.");
            _endpointsLoaded = false;
            BuildAudioPanel();
            return;
        }
        SetHearingPrefs(id, name);
        _hearingDirty = false;
        await SavePreferencesAsync(); // persisted now, not on a debounce
        InvalidateSfxPanelCache();
        CrashLog.Step($"Hearing output saved '{name ?? "System default"}' sharing={_sharing}");
        if (_sharing)
        {
            await RestartSharingAsync("hearing output changed");
        }
        else
        {
            await _localMonitor.RestartAsync();
            if (!_localMonitor.IsRunning) await _localMonitor.StartAsync();
        }
        var results = await ApplyBrowserOutputAsync(name, toast: false);
        var browserNote = results.Count == 0 ? " Browser music applies when a service opens."
            : results.Any(r => r.StartsWith("ok", StringComparison.Ordinal)) ? ""
            : results.Any(r => r.StartsWith("no-labels", StringComparison.Ordinal))
                ? " Browser music could not move (page hides device names); SFX/Downloads moved."
            : results.Any(r => r.StartsWith("ambiguous", StringComparison.Ordinal))
                ? " Browser music could not move (two devices share one name); SFX/Downloads moved."
                : " Browser music applies on page reload.";
        ShowToast($"Hearing output: {name ?? "System default"}.{browserNote}");
        if (_currentPanel == "audio") BuildAudioPanel();
        if (_currentPanel == "sfx") BuildSfxPanel();
    }

    // ------------------------------------------------------------ sharing lifecycle
    private uint CurrentBrowserProcessId()
    {
        var webView = ActiveWebView() ?? _webViews.Values.FirstOrDefault();
        if (webView?.CoreWebView2 is null) return 0;
        try { return webView.CoreWebView2.BrowserProcessId; } catch { return 0; }
    }

    private async Task StartSharingAsync()
    {
        _sharingFaultStreak = 0;
        await _sharingGate.WaitAsync();
        try
        {
            await StartSharingCoreAsync(restart: false);
            // A device change during the start queued a restart.
            while (_sharingRestartPending && _sharing)
            {
                _sharingRestartPending = false;
                await StartSharingCoreAsync(restart: true);
            }
        }
        finally { _sharingGate.Release(); }
    }

    /// <summary>Restart the router in place after a microphone, call
    /// output, hearing, monitor, noise or device change. Coalesced:
    /// rapid changes queue one extra restart, never a pile-up, and
    /// sharing stays "live" from the user's point of view.</summary>
    private async Task RestartSharingAsync(string reason)
    {
        if (!_sharing || _closingForReal) return;
        if (!await _sharingGate.WaitAsync(0))
        {
            _sharingRestartPending = true;
            return;
        }
        try
        {
            do
            {
                _sharingRestartPending = false;
                if (!_sharing || _closingForReal) return;
                CrashLog.Step($"Sharing restart: {reason}");
                await StartSharingCoreAsync(restart: true);
            } while (_sharingRestartPending);
        }
        finally { _sharingGate.Release(); }
    }

    private async Task StartSharingCoreAsync(bool restart)
    {
        try
        {
            if (_prefs.SelectedMicrophoneIds.Count == 0)
            {
                ShowToast("Choose at least one microphone first.");
                _sharing = false;
                return;
            }
            if (string.IsNullOrWhiteSpace(_prefs.SelectedAudioOutputId))
            {
                // Prompt in context, never block the rest of the app.
                _audioStatus = "Audio sharing needs the VB-CABLE virtual cable. " +
                               "Install it below, then press Start sharing again.";
                _sharing = false;
                BuildAudioPanel();
                ShowToast("VB-CABLE is needed for audio sharing. See the card in Audio Studio.");
                return;
            }
            // Browser process: the WebView2 browser process for the active
            // service (created on first open). 0 = none open yet; the router
            // then skips browser capture and CheckSharingBrowserProcess
            // restarts sharing when a browser appears. NEVER our own
            // process: including it captures our monitor/cable output and
            // re-mixes it (echo).
            var browserPid = CurrentBrowserProcessId();
            _localMonitor.Stop(); // one consumer pulls local sources at a time
            var monitorIds = new List<string>();
            string? monitorName = null;
            if (_prefs.MonitorEnabled)
            {
                var listen = AudioEndpointDiscovery.ResolveListenRenderEndpoint(
                    _prefs.ListenOutputDeviceId, _prefs.SelectedAudioOutputId);
                if (listen is not null)
                {
                    monitorIds = [listen.Id];
                    monitorName = listen.Name;
                    CrashLog.Step($"Sharing monitor on '{listen.Name}'");
                }
            }
            await _router.StartAsync(
                _prefs.SelectedMicrophoneIds, _prefs.SelectedAudioOutputId,
                monitorIds,
                browserPid,
                _prefs.VoiceVolumePercent / 100f, _prefs.MusicVolumePercent / 100f,
                _prefs.MasterVolumePercent / 100f,
                _voiceMuted, _musicMuted,
                [_downloads], [_sfx], _prefs.NoiseReductionEnabled);
            if (!_router.IsRunning)
            {
                // Stopped while starting; stay stopped.
                _sharing = false;
                return;
            }
            _sharing = true;
            _audioStatus = "Sharing live. In Discord, choose CABLE Output as the microphone." +
                (monitorName is null ? " Monitor is off." : $" You hear music + SFX on {monitorName}.") +
                (browserPid == 0
                    ? " Open a music service and browser music joins automatically."
                    : !_router.BrowserCaptureActive
                        ? " Browser music capture is reconnecting…"
                        : "");
            BuildNavigation();
            if (_currentPanel == "audio") BuildAudioPanel();
            if (!restart) ShowToast("Audio sharing started.");
        }
        catch (Exception ex)
        {
            CrashLog.Write("StartSharing", ex);
            _sharing = false;
            _localMonitor.Start();
            _audioStatus = ex.Message;
            BuildNavigation();
            if (_currentPanel == "audio") BuildAudioPanel();
            ShowToast(restart
                ? $"Sharing could not reconnect: {ex.Message}"
                : $"Sharing could not start: {ex.Message}");
        }
    }

    private void StopSharing()
    {
        _sharingFaultStreak = 0;
        _sharingRestartPending = false;
        _router.Stop();
        _sharing = false;
        _localMonitor.Start();
        _audioStatus = string.Empty;
        BuildNavigation();
        BuildAudioPanel();
        ShowToast("Audio sharing stopped.");
    }

    /// <summary>Router device fault (mic unplugged, output invalidated,
    /// browser process died): auto-reconnect a few times instead of
    /// leaving _sharing=true on a dead router with only a toast.</summary>
    private void OnRouterFaulted(string message)
    {
        if (!_sharing || _closingForReal)
        {
            ShowToast(message);
            return;
        }
        _sharingFaultStreak++;
        _lastSharingFaultAt = DateTime.UtcNow;
        CrashLog.Step($"Sharing fault #{_sharingFaultStreak}: {message}");
        if (_sharingFaultStreak > 3)
        {
            _router.Stop();
            _sharing = false;
            _localMonitor.Start();
            _audioStatus = message;
            BuildNavigation();
            if (_currentPanel == "audio") BuildAudioPanel();
            ShowToast($"Sharing stopped: {message}");
            return;
        }
        ShowToast("Sharing interrupted — reconnecting…");
        // Streak is NOT reset on a successful restart: a device that
        // faults again immediately must still exhaust the budget. It
        // resets after 30 s of stable sharing (poll) or manual start.
        _ = Task.Run(async () =>
        {
            await Task.Delay(800);
            await Dispatcher.InvokeAsync(() => _ = RestartSharingAsync("device fault"));
        });
    }

    /// <summary>Browser opened/restored after sharing started, or its
    /// process changed: restart the router so process-loopback capture
    /// targets the live browser instead of a dead/absent pid.</summary>
    private void CheckSharingBrowserProcess()
    {
        if (!_sharing || _closingForReal) return;
        if (_sharingFaultStreak > 0 &&
            DateTime.UtcNow - _lastSharingFaultAt > TimeSpan.FromSeconds(30))
            _sharingFaultStreak = 0; // stable again
        var pid = CurrentBrowserProcessId();
        if (pid == 0) return;
        if (pid != _router.BrowserProcessId)
        {
            _lastBrowserCaptureRetryAt = DateTime.UtcNow;
            _ = RestartSharingAsync("browser process appeared/changed");
        }
        else if (!_router.BrowserCaptureActive &&
                 DateTime.UtcNow - _lastBrowserCaptureRetryAt > TimeSpan.FromSeconds(10))
        {
            // Same pid, capture still failing: retry at most every 10 s,
            // never a per-poll restart loop.
            _lastBrowserCaptureRetryAt = DateTime.UtcNow;
            _ = RestartSharingAsync("browser capture retry");
        }
    }

    /// <summary>Hotplug or Windows default-device change. Sharing
    /// restarts only when a device it depends on vanished or the
    /// default-following monitor target moved; otherwise the local
    /// monitor/browser route is refreshed in place.</summary>
    private void OnAudioDevicesChanged()
    {
        InvalidateSfxPanelCache();
        _endpointsLoaded = false;
        if (_sharing)
        {
            var missing = _router.ActiveDeviceIds
                .Any(id => !AudioEndpointDiscovery.IsEndpointActive(id));
            var monitorMoved = _prefs.MonitorEnabled && _prefs.ListenOutputDeviceId is null &&
                AudioEndpointDiscovery.ResolveListenRenderEndpoint(
                    null, _prefs.SelectedAudioOutputId) is { } listen &&
                !_router.ActiveDeviceIds.Contains(listen.Id);
            if (missing || monitorMoved)
            {
                ShowToast("Audio device changed — reconnecting sharing…");
                _ = RestartSharingAsync(missing ? "device removed" : "default output changed");
            }
            else CheckSharingBrowserProcess();
        }
        else
        {
            _localMonitor.RefreshCurrentDeviceName();
            if (_prefs.ListenOutputDeviceId is not null &&
                !AudioEndpointDiscovery.IsEndpointActive(_prefs.ListenOutputDeviceId))
            {
                // Chosen speaker/headphone unplugged: fall back audibly
                // to the Windows default, keep the saved choice for when
                // it returns, and say so.
                ShowToast("Hearing device disconnected — using Windows default until it returns.");
                _ = _localMonitor.RestartAsync();
            }
            _ = ApplyBrowserOutputAsync(BrowserOutputName(), toast: false);
        }
        if (_currentPanel == "sfx") BuildSfxPanel();
        if (_currentPanel == "audio") BuildAudioPanel();
    }
    private void RegisterHotkeys()
    {
        _hotkeys.Clear();
        _hotkeys.Register(_prefs.VoiceMuteHotkey, () => Dispatcher.BeginInvoke(() => SetVoiceMuted(!_voiceMuted)));
        _hotkeys.Register(_prefs.MusicMuteHotkey, () => Dispatcher.BeginInvoke(() => SetMusicMuted(!_musicMuted)));
        foreach (var sound in _sfx.Sounds.Where(s => !string.IsNullOrWhiteSpace(s.Hotkey)))
        {
            var captured = sound;
            _hotkeys.Register(captured.Hotkey!, () => Dispatcher.BeginInvoke(() => PlaySfx(captured)));
        }
    }
}
