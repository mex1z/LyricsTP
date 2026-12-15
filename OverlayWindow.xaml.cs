using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace LyricsTP;

public partial class OverlayWindow : Window
{
    private sealed record Preferences(double Left, double Top, double Width, double Height, double FontSize, double Offset);

    private const int ExtendedStyle = -20;
    private const int TransparentStyle = 0x20;
    private const int NoActivateStyle = 0x08000000;
    private const int HotKeyMessage = 0x0312;
    private const int EditHotKey = 1;
    private const int VisibilityHotKey = 2;
    private const uint ControlAltNoRepeat = 0x4003;
    private const uint KeyH = 0x48;
    private const uint KeyL = 0x4C;

    private static readonly string PreferencesPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LyricsTP", "preferences.json");

    private readonly bool demo;
    private readonly Stopwatch demoClock = new();
    private readonly LyricsClient lyrics = new();
    private readonly SpotifyPlayback playback;
    private readonly DispatcherTimer timer;
    private readonly Forms.NotifyIcon tray;
    private readonly Forms.ToolStripMenuItem editItem;
    private readonly Forms.ToolStripMenuItem visibilityItem;
    private readonly Forms.ContextMenuStrip trayMenu;
    private CancellationTokenSource? lookup;
    private LyricLine[] lines = [];
    private string status = "Play a song in Spotify";
    private double fontSize = 32;
    private double offset;
    private bool editing;
    private bool editHotKeyRegistered;
    private bool visibilityHotKeyRegistered;
    private IntPtr handle;
    private IntPtr previousForeground;

    public OverlayWindow(bool demo)
    {
        this.demo = demo;
        InitializeComponent();
        RestorePreferences();

        var shadow = new DropShadowEffect { Color = Colors.Black, BlurRadius = 9, ShadowDepth = 1, Opacity = 1 };
        shadow.Freeze();
        CurrentLine.Effect = shadow;
        NextLine.Effect = shadow;
        TrackLabel.Text = demo ? "Demo lyrics" : "Spotify · LRCLIB";
        UpdateAppearance();

        trayMenu = new Forms.ContextMenuStrip();
        editItem = new Forms.ToolStripMenuItem("Move and resize", null, (_, _) => ToggleEditing());
        visibilityItem = new Forms.ToolStripMenuItem("Hide overlay", null, (_, _) => ToggleVisibility());
        trayMenu.Items.Add(editItem);
        trayMenu.Items.Add(visibilityItem);
        trayMenu.Items.Add(new Forms.ToolStripSeparator());
        trayMenu.Items.Add("Quit LyricsTP", null, (_, _) => Close());
        tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            ContextMenuStrip = trayMenu,
            Text = demo ? "LyricsTP Demo" : "LyricsTP",
            Visible = true
        };
        tray.DoubleClick += (_, _) => ToggleEditing();

        playback = new SpotifyPlayback(Dispatcher);
        playback.TrackChanged += (next, duration) => { _ = LoadTrackAsync(next, duration); };
        playback.Unavailable += () =>
        {
            if (lines.Length == 0)
                status = "Couldn’t read Spotify playback";
        };

        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => RenderLyrics();
        Loaded += (_, _) => StartPlayback();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WindowMessage);
        editHotKeyRegistered = RegisterHotKey(handle, EditHotKey, ControlAltNoRepeat, KeyL);
        visibilityHotKeyRegistered = RegisterHotKey(handle, VisibilityHotKey, ControlAltNoRepeat, KeyH);
        if (editHotKeyRegistered)
            editItem.ShortcutKeyDisplayString = "Ctrl+Alt+L";
        if (visibilityHotKeyRegistered)
            visibilityItem.ShortcutKeyDisplayString = "Ctrl+Alt+H";
        SetEditing(false);
    }

    private void StartPlayback()
    {
        if (timer.IsEnabled)
            return;

        if (demo)
        {
            lines = Lrc.Parse("""
                [00:00.00] Morning light across the floor
                [00:03.00] I leave my shoes beside the door
                [00:06.00] The city wakes a street away
                [00:09.00] I’ve got a little time to stay
                [00:12.00]
                """);
            demoClock.Start();
        }
        else
        {
            _ = playback.StartAsync();
        }

        RenderLyrics();
        timer.Start();
    }

    private async Task LoadTrackAsync(Track? next, double duration)
    {
        lookup?.Cancel();
        lines = [];
        TrackLabel.Text = next is null ? "Spotify · LRCLIB" : $"{next.Title} · {next.Artist}";
        status = next is null ? "Play a song in Spotify" : "Finding lyrics…";
        RenderLyrics();
        if (next is null)
            return;

        var request = new CancellationTokenSource();
        lookup = request;
        try
        {
            var result = await lyrics.FindAsync(next, duration, request.Token);
            if (request.IsCancellationRequested)
                return;

            lines = result.Lines;
            status = result.Instrumental ? "Instrumental" : "No synced lyrics for this track";
        }
        catch (Exception exception) when (exception is System.Net.Http.HttpRequestException or
                   JsonException or OperationCanceledException)
        {
            if (!request.IsCancellationRequested)
                status = "Couldn’t reach LRCLIB";
        }
        finally
        {
            if (lookup == request)
                lookup = null;
            request.Dispose();
        }
    }

    private void RenderLyrics()
    {
        if (lines.Length == 0)
        {
            SetCaption(status, "", isStatus: true);
            return;
        }

        double? position = demo ? demoClock.Elapsed.TotalSeconds % 14 : playback.GetPosition();
        if (position is null)
        {
            SetCaption("Waiting for Spotify’s playback position…", "", isStatus: true);
            return;
        }

        double seconds = position.Value + offset;
        int current = Lrc.ActiveIndex(lines, seconds);
        string text = current < 0 ? "" : lines[current].Text;
        int next = current + 1;
        string preview = next < lines.Length && lines[next].Seconds - seconds <= 5 ? lines[next].Text : "";
        SetCaption(text, preview, isStatus: false);
    }

    private void SetCaption(string text, string preview, bool isStatus)
    {
        if (CurrentLine.Text != text)
            CurrentLine.Text = text;
        if (NextLine.Text != preview)
            NextLine.Text = preview;
        NextLine.Visibility = preview.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        CurrentLine.FontSize = isStatus ? Math.Min(fontSize, 20) : fontSize;
    }

    private void ToggleEditing()
    {
        if (!IsVisible)
            Show();
        SetEditing(!editing);
        if (editing)
            Activate();
        else
            SavePreferences();
    }

    private void SetEditing(bool enabled)
    {
        if (enabled && !editing)
            previousForeground = GetForegroundWindow();
        editing = enabled;
        EditSurface.Visibility = EditControls.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        Captions.Margin = enabled ? new Thickness(24, 48, 24, 30) : new Thickness(24, 12, 24, 12);
        int style = GetWindowLong(handle, ExtendedStyle);
        int clickThrough = TransparentStyle | NoActivateStyle;
        SetWindowLong(handle, ExtendedStyle, enabled ? style & ~clickThrough : style | clickThrough);
        editItem.Text = enabled ? "Lock overlay" : "Move and resize";
        visibilityItem.Text = "Hide overlay";

        if (!enabled && previousForeground != IntPtr.Zero)
        {
            if (GetForegroundWindow() == handle && previousForeground != handle)
                SetForegroundWindow(previousForeground);
            previousForeground = IntPtr.Zero;
        }
    }

    private void ToggleVisibility()
    {
        if (IsVisible)
        {
            SetEditing(false);
            SavePreferences();
            Hide();
            visibilityItem.Text = "Show overlay";
        }
        else
        {
            Show();
            SetEditing(false);
        }
    }

    private void LockClicked(object sender, RoutedEventArgs args)
    {
        SetEditing(false);
        SavePreferences();
    }

    private void DragOverlay(object sender, MouseButtonEventArgs args) => DragMove();

    private void ResizeOverlay(object sender, DragDeltaEventArgs args)
    {
        Width = Math.Max(MinWidth, Width + args.HorizontalChange);
        Height = Math.Max(MinHeight, Height + args.VerticalChange);
    }

    private void SmallerText(object sender, RoutedEventArgs args) => ChangeTextSize(-2);
    private void LargerText(object sender, RoutedEventArgs args) => ChangeTextSize(2);
    private void DelayLyrics(object sender, RoutedEventArgs args) => ChangeOffset(-0.25);
    private void AdvanceLyrics(object sender, RoutedEventArgs args) => ChangeOffset(0.25);

    private void ChangeTextSize(double delta)
    {
        fontSize = Math.Clamp(fontSize + delta, 16, 64);
        UpdateAppearance();
    }

    private void ChangeOffset(double delta)
    {
        offset = Math.Clamp(offset + delta, -15, 15);
        UpdateAppearance();
    }

    private void UpdateAppearance()
    {
        NextLine.FontSize = fontSize * 0.65;
        OffsetLabel.Text = $"{offset:+0.00;-0.00;0.00} s";
        RenderLyrics();
    }

    private void RestorePreferences()
    {
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Left + (workArea.Width - Width) / 2;
        Top = Math.Max(workArea.Top, workArea.Bottom - Height - 44);
        if (demo)
            return;

        try
        {
            if (!File.Exists(PreferencesPath))
                return;
            var saved = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(PreferencesPath));
            if (saved is null)
                return;

            fontSize = Math.Clamp(saved.FontSize, 16, 64);
            offset = Math.Clamp(saved.Offset, -15, 15);
            var desktop = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (desktop.Contains(new Point(saved.Left + 30, saved.Top + 15)))
            {
                Left = saved.Left;
                Top = saved.Top;
                Width = Math.Clamp(saved.Width, MinWidth, Math.Max(MinWidth, desktop.Width));
                Height = Math.Clamp(saved.Height, MinHeight, Math.Max(MinHeight, desktop.Height));
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            Debug.WriteLine(exception);
        }
    }

    private void SavePreferences()
    {
        if (demo)
            return;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PreferencesPath)!);
            string temporary = PreferencesPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Preferences(Left, Top, Width, Height, fontSize, offset)));
            File.Move(temporary, PreferencesPath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(exception);
        }
    }

    private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != HotKeyMessage)
            return IntPtr.Zero;

        switch (wParam.ToInt32())
        {
            case EditHotKey:
                handled = true;
                ToggleEditing();
                break;
            case VisibilityHotKey:
                handled = true;
                ToggleVisibility();
                break;
        }
        return IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        if (editHotKeyRegistered)
            UnregisterHotKey(handle, EditHotKey);
        if (visibilityHotKeyRegistered)
            UnregisterHotKey(handle, VisibilityHotKey);
        timer.Stop();
        lookup?.Cancel();
        playback.Dispose();
        lyrics.Dispose();
        tray.Dispose();
        trayMenu.Dispose();
        SavePreferences();
        base.OnClosed(e);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
