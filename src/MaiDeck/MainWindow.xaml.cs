using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MaiDeck.Helpers;
using MaiDeck.Models;
using MaiDeck.Services;

namespace MaiDeck;

public partial class MainWindow : Window
{
    public GamePaths Paths { get; }
    public SessionStore Session { get; }
    public AquaNetClient Aqua { get; }
    public Catalog? Catalog { get; private set; }
    public ChartImportService? Importer { get; private set; }
    public JacketService Jackets { get; }
    public string ApiBase { get; }
    public string WebBase { get; }
    public bool Ready { get; private set; }

    private string _converterPath = "";
    private bool _ready;
    private bool _initStarted;
    private TaskCompletionSource<bool>? _dialogTcs;

    public MainWindow()
    {
        InitializeComponent();

        ApiBase = (Environment.GetEnvironmentVariable("MAIDECK_AQUA_API") ?? "https://api.my-aqua.cn").TrimEnd('/');
        WebBase = (Environment.GetEnvironmentVariable("MAIDECK_AQUA_WEB") ?? "https://web.my-aqua.net").TrimEnd('/');

        Paths = GamePaths.Discover();
        Session = new SessionStore(Paths);
        Aqua = new AquaNetClient(ApiBase);
        Jackets = new JacketService(Paths, embeddedJacket: Embedded.Jacket, defaultCover: DefaultCoverBytes);

        B50Page.Attach(this);
        AimePage.Attach(this);
        ImportPage.Attach(this);
        SettingsPage.Attach(this);

        _ready = true;
        NavB50.IsChecked = true;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_initStarted) return;
        _initStarted = true;
        EnsureVisibleOnScreen();
        await InitializeAsync();
    }

    private void Window_ContentRendered(object? sender, EventArgs e)
    {
        // CenterScreen positions can be off on multi-monitor / high-DPI setups; re-check once
        // the real window size & position are known, then once more after the layout settles.
        EnsureVisibleOnScreen();
        Dispatcher.BeginInvoke(new Action(EnsureVisibleOnScreen), DispatcherPriority.ApplicationIdle);
    }

    // ------------------------------------------------------- multi-monitor / DPI safety
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private const uint MonitorDefaultToNearest = 2;
    private const uint MonitorDefaultToPrimary = 1;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    /// <summary>
    /// WPF's CenterScreen can put the window on a secondary monitor or partly outside the
    /// work area on high-DPI / multi-monitor setups. Clamp/recenter it onto the primary monitor.
    /// </summary>
    private void EnsureVisibleOnScreen()
    {
        var logPath = Path.Combine(Paths.DataDir, "logs", "window.log");
        void Log(string s)
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(logPath)!); File.AppendAllText(logPath, $"[{DateTime.Now:HH:mm:ss.fff}] {s}\n"); } catch { }
        }
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Log($"ensure: hwnd={hwnd} actual={ActualWidth}x{ActualHeight} left={Left} top={Top}");
            if (hwnd == IntPtr.Zero) return;
            if (!GetWindowRect(hwnd, out var r)) { Log("GetWindowRect failed"); return; }
            var w = r.Right - r.Left;
            var h = r.Bottom - r.Top;
            var mon = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
            {
                var wa = mi.rcWork;
                Log($"rect=({r.Left},{r.Top},{r.Right},{r.Bottom}) {w}x{h}; work=({wa.Left},{wa.Top},{wa.Right},{wa.Bottom})");
                var fits = w <= wa.Right - wa.Left && h <= wa.Bottom - wa.Top;
                var inside = r.Left >= wa.Left && r.Top >= wa.Top && r.Right <= wa.Right && r.Bottom <= wa.Bottom;
                if (fits && inside) { Log("already inside -> skip"); return; }
            }
            else
            {
                Log("GetMonitorInfo failed");
            }

            // Put it on the primary monitor, centered and clamped to its work area.
            var primary = MonitorFromWindow(GetDesktopWindow(), MonitorDefaultToPrimary);
            var pmi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (primary == IntPtr.Zero || !GetMonitorInfo(primary, ref pmi)) return;
            var work = pmi.rcWork;
            var ww = work.Right - work.Left;
            var wh = work.Bottom - work.Top;
            var targetW = Math.Min(w, ww - 24);
            var targetH = Math.Min(h, wh - 24);
            var x = work.Left + (ww - targetW) / 2;
            var y = work.Top + (wh - targetH) / 2;
            var ok = SetWindowPos(hwnd, IntPtr.Zero, x, y, targetW, targetH, SwpNoZOrder | SwpNoActivate);
            Log($"SetWindowPos -> ({x},{y},{targetW},{targetH}) ok={ok} err={Marshal.GetLastWin32Error()}");
        }
        catch (Exception ex)
        {
            Log("ensure exception: " + ex.Message);
        }
    }

    public async Task InitializeAsync()
    {
        try
        {
            var result = await Task.Run(() =>
            {
                // Folder app: use the shipped tools directly. Optional single-file build falls back to extraction.
                var conv = File.Exists(Paths.ConverterPath) ? Paths.ConverterPath : Embedded.EnsureConverter(Paths);
                LoadGameServices(conv, out var cat, out var imp);
                return (conv, cat, imp);
            });
            _converterPath = result.conv;
            Catalog = result.cat;
            Importer = result.imp;
        }
        catch (Exception ex)
        {
            BootSubText.Text = "初始化失败：" + ex.Message;
            BootSubText.Foreground = Palette.Danger;
            return;
        }

        Ready = true;
        UpdateSidebar();
        BootOverlay.Visibility = Visibility.Collapsed;
        await B50Page.OnActivatedAsync();
    }

    private void LoadGameServices(string converterPath, out Catalog? cat, out ChartImportService? imp)
    {
        cat = null;
        imp = null;
        if (Paths.StreamingAssets is null) return;
        try { cat = new Catalog(Paths.StreamingAssets); }
        catch { cat = null; }
        if (cat is null) return;
        try
        {
            imp = new ChartImportService(Paths.StreamingAssets, Paths.DataDir, Paths.AssetsDir, cat, converterPath, DefaultCoverBytes());
        }
        catch
        {
            imp = null;
        }
    }

    /// <summary>Folder app: read assets\default_cover.png next to the exe; single-file build: embedded fallback.</summary>
    private byte[] DefaultCoverBytes()
    {
        try
        {
            if (File.Exists(Paths.DefaultCover))
            {
                var bytes = File.ReadAllBytes(Paths.DefaultCover);
                if (bytes.Length > 0) return bytes;
            }
        }
        catch
        {
            // fall through to embedded/default
        }
        return Embedded.DefaultCover;
    }

    public AppStatus GetStatus()
    {
        ImportConverterInfo? ci = null;
        try { ci = Importer?.ConverterInfo(); } catch { ci = null; }
        var custom = 0;
        try { custom = Importer?.ListCustom().Count ?? 0; } catch { custom = 0; }
        var sa = Paths.StreamingAssets;
        var error = Paths.GameError;
        if (Catalog is null && sa is not null && string.IsNullOrEmpty(error))
            error = "检测到游戏数据目录，但曲库读取失败。请确认这是完整的舞萌 DX 日服 1.71 数据。";
        return new AppStatus
        {
            Detected = Catalog is not null && sa is not null,
            PackageDir = Paths.PackageDir,
            StreamingAssets = sa,
            GameError = error,
            MusicCount = Catalog?.Songs.Count ?? 0,
            LatestVersionName = Catalog?.LatestVersion.Name ?? "",
            LatestVersionCount = Catalog?.LatestVersion.SongCount ?? 0,
            CustomCount = custom,
            CustomDirExists = sa is not null && Directory.Exists(Path.Combine(sa, GamePaths.CustomDataDir)),
            IsCustomPath = Paths.IsCustomPath,
            AppliedFrom = Paths.AppliedFrom,
            ConverterAvailable = ci?.Available ?? false,
            ConverterVersion = ci?.Version,
            DataDir = Paths.DataDir,
            AccountDir = Paths.AccountDir,
            LoggedIn = Session.LoggedIn,
            UserName = string.IsNullOrEmpty(Session.UserName) ? null : Session.UserName,
            Email = string.IsNullOrEmpty(Session.Email) ? null : Session.Email,
            Remember = Session.Remember,
            ApiBase = ApiBase,
            WebBase = WebBase,
        };
    }

    public void UpdateSidebar()
    {
        if (!_ready) return;
        var loggedIn = Session.LoggedIn;
        SideAuthDot.Fill = loggedIn ? Palette.B("#1FB57D") : Palette.B("#A9C0CD");
        SideAuthText.Text = loggedIn ? "Aqua Net 已登录" : "Aqua Net 未登录";
        SideAuthText.Foreground = loggedIn ? Palette.B("#176B52") : Palette.B("#5E7A8C");
        var displayName = loggedIn
            ? (string.IsNullOrWhiteSpace(Session.UserName) ? "已登录" : Session.UserName)
            : "未登录";
        SideAuthUser.Text = displayName;
        SideAuthUser.Foreground = loggedIn ? Palette.B("#16394D") : Palette.B("#4E6C80");
        var initial = "M";
        if (loggedIn && !string.IsNullOrWhiteSpace(Session.UserName))
        {
            var trimmed = Session.UserName.Trim();
            if (trimmed.Length > 0) initial = trimmed[..1].ToUpperInvariant();
        }
        SideAvatarText.Text = initial;
        SideAvatarBorder.Opacity = loggedIn ? 1 : 0.5;
        try
        {
            var n = Importer?.ListCustom().Count ?? 0;
            NavCountText.Text = n.ToString();
            NavCountBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch
        {
            NavCountBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (sender is RadioButton rb && rb.Tag is string page) Navigate(page);
    }

    public void Navigate(string page)
    {
        if (!_ready) return;
        try
        {
            NavB50.IsChecked = page == "b50";
            NavAime.IsChecked = page == "aime";
            NavImport.IsChecked = page == "import";
            NavSettings.IsChecked = page == "settings";
        }
        finally
        {
        }
        B50Page.Visibility = page == "b50" ? Visibility.Visible : Visibility.Collapsed;
        AimePage.Visibility = page == "aime" ? Visibility.Visible : Visibility.Collapsed;
        ImportPage.Visibility = page == "import" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
        var target = page switch
        {
            "b50" => (FrameworkElement)B50Page,
            "aime" => AimePage,
            "import" => ImportPage,
            "settings" => SettingsPage,
            _ => null,
        };
        if (target is not null) AnimatePageIn(target);
        if (!Ready) return;
        if (page == "b50") _ = B50Page.OnActivatedAsync();
        else if (page == "aime") _ = AimePage.OnActivatedAsync();
        else if (page == "import") _ = ImportPage.OnActivatedAsync();
        else if (page == "settings") _ = SettingsPage.OnActivatedAsync();
    }

    private static void AnimatePageIn(FrameworkElement target)
    {
        try
        {
            target.Opacity = 0;
            var tt = new TranslateTransform(0, 10);
            target.RenderTransform = tt;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            target.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(210)) { EasingFunction = ease });
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease });
        }
        catch
        {
            target.Opacity = 1;
        }
    }

    public void NotifyGameChanged()
    {
        ImageCache.Clear();
        try { B50Page.OnGameChanged(); } catch { }
        try { AimePage.OnGameChanged(); } catch { }
        try { ImportPage.OnGameChanged(); } catch { }
        try { SettingsPage.RefreshView(); } catch { }
        UpdateSidebar();
    }

    public async Task<(bool ok, string? error)> ApplyGamePathAsync(string raw)
    {
        raw = (raw ?? "").Trim();
        if (raw.Length == 0)
        {
            await ResetGamePathAsync();
            return (true, null);
        }
        if (!GamePaths.TryResolveGamePathInput(raw, out var sa, out var err)) return (false, err);

        Catalog newCat;
        try
        {
            newCat = await Task.Run(() => new Catalog(sa));
        }
        catch (Exception ex)
        {
            return (false, "该路径下的曲库无法读取：" + ex.Message);
        }

        ChartImportService? newImp = null;
        try
        {
            newImp = await Task.Run(() => new ChartImportService(sa, Paths.DataDir, Paths.AssetsDir, newCat, _converterPath, DefaultCoverBytes()));
        }
        catch
        {
            newImp = null;
        }

        try
        {
            Paths.SaveCustomGamePath(sa);
        }
        catch (Exception ex)
        {
            return (false, "保存配置失败：" + ex.Message);
        }

        Catalog = newCat;
        Importer = newImp;
        ImageCache.Clear();
        UpdateSidebar();
        NotifyGameChanged();
        return (true, null);
    }

    public async Task ResetGamePathAsync()
    {
        try { Paths.ClearCustomGamePath(); } catch { }
        Catalog? cat = null;
        ChartImportService? imp = null;
        if (Paths.StreamingAssets is not null)
        {
            await Task.Run(() =>
            {
                LoadGameServices(_converterPath, out var c, out var i);
                cat = c;
                imp = i;
            });
        }
        Catalog = cat;
        Importer = imp;
        ImageCache.Clear();
        UpdateSidebar();
        NotifyGameChanged();
    }

    public Task RefreshStatusAsync()
    {
        UpdateSidebar();
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------- toasts / dialogs
    public void ShowToast(string message, bool error = false)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => ShowToast(message, error)));
            return;
        }
        while (ToastPanel.Children.Count >= 4) ToastPanel.Children.RemoveAt(0);

        var border = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(15, 10, 15, 10),
            Margin = new Thickness(0, 8, 0, 0),
            MaxWidth = 460,
            HorizontalAlignment = HorizontalAlignment.Right,
            Background = error ? Palette.B("#FFF1F0") : Palette.B("#0E2433"),
            BorderBrush = error ? Palette.B("#F6CFCC") : Palette.B("#0E2433"),
            BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 22, ShadowDepth = 4, Direction = 270, Opacity = 0.22, Color = Palette.B("#0E2433").Color },
        };
        border.Child = new TextBlock
        {
            Text = message,
            FontSize = 12.5,
            Foreground = error ? Palette.Danger : Palette.White,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19,
        };
        ToastPanel.Children.Add(border);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(error ? 5 : 3.6) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            ToastPanel.Children.Remove(border);
        };
        timer.Start();
    }

    public async Task<bool> ConfirmAsync(string title, string description, string confirmText = "确认", bool danger = true)
    {
        _dialogTcs?.TrySetResult(false);
        _dialogTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        DialogTitle.Text = title;
        DialogDesc.Text = description;
        DialogConfirmBtn.Content = confirmText;
        DialogConfirmBtn.Style = (Style)FindResource(danger ? "BtnDangerSolid" : "BtnPrimary");
        DialogOverlay.Visibility = Visibility.Visible;
        try
        {
            DialogCancelBtn.Focus();
        }
        catch
        {
            // ignore
        }
        var result = await _dialogTcs.Task;
        DialogOverlay.Visibility = Visibility.Collapsed;
        return result;
    }

    private void DialogConfirm_Click(object sender, RoutedEventArgs e)
    {
        _dialogTcs?.TrySetResult(true);
    }

    private void DialogCancel_Click(object sender, RoutedEventArgs e)
    {
        _dialogTcs?.TrySetResult(false);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DialogOverlay.Visibility == Visibility.Visible)
        {
            _dialogTcs?.TrySetResult(false);
            e.Handled = true;
        }
    }

    public void OpenExternal(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast("无法打开链接：" + ex.Message, error: true);
        }
    }
}
