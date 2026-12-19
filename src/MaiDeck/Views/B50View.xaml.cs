using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MaiDeck.Helpers;
using MaiDeck.Models;
using MaiDeck.Services;

namespace MaiDeck.Views;

public partial class B50View : UserControl
{
    private MainWindow _main = null!;
    private B50Payload? _payload;
    private bool _demo;
    private bool _busy;
    private bool _hasActivated;
    private bool _retryDemo;

    public B50View()
    {
        InitializeComponent();
        Scroll.ScrollToTop();
    }

    public void Attach(MainWindow main) => _main = main;

    public void OnGameChanged()
    {
        _hasActivated = false;
        if (_demo)
        {
            _demo = false;
            _payload = null;
        }
    }

    public async Task OnActivatedAsync()
    {
        if (_main is null || !_main.Ready) return;
        if (_hasActivated) return;
        _hasActivated = true;
        if (_main.Session.Token is not null)
            await LoadAsync(false);
        else
            ShowLoginView();
    }

    /// <summary>Called by Settings when the user logs out from there.</summary>
    public void OnExternalLogout()
    {
        _hasActivated = true;
        _demo = false;
        _payload = null;
        ShowLoginView(clearPassword: true);
    }

    // ------------------------------------------------------------ view switching
    private void ShowOnly(UIElement target)
    {
        LoginPanel.Visibility = Visibility.Collapsed;
        LoadingPanel.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Collapsed;
        target.Visibility = Visibility.Visible;
        Scroll.ScrollToTop();
    }

    private void ShowLoginView(string? error = null, bool clearPassword = false)
    {
        _payload = null;
        _demo = false;
        if (clearPassword) PasswordBox.Clear();
        ShowErrorInLogin(error);
        ShowOnly(LoginPanel);
        try { EmailBox.Focus(); } catch { }
    }

    private void ShowErrorInLogin(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            LoginErrorBorder.Visibility = Visibility.Collapsed;
            LoginErrorText.Text = "";
        }
        else
        {
            LoginErrorText.Text = message!;
            LoginErrorBorder.Visibility = Visibility.Visible;
        }
    }

    private void SetLoginBusy(bool busy)
    {
        LoginBtn.IsEnabled = !busy;
        DemoBtn.IsEnabled = !busy;
        EmailBox.IsEnabled = !busy;
        PasswordBox.IsEnabled = !busy;
        RememberBox.IsEnabled = !busy;
        LoginBtn.Content = busy ? "登录中…" : "登录并查询";
    }

    private void ShowError(string message, bool showLogout, bool retryDemo, bool goSettings = false)
    {
        _retryDemo = retryDemo;
        ErrorTitle.Text = retryDemo ? "示例数据加载失败" : "加载 B50 失败";
        ErrorMessage.Text = message;
        ErrorRetryBtn.Content = "重试";
        ErrorRetryBtn.Visibility = Visibility.Visible;
        if (goSettings)
        {
            ErrorLogoutBtn.Content = "前往设置";
            ErrorLogoutBtn.Tag = "settings";
            ErrorLogoutBtn.Visibility = Visibility.Visible;
        }
        else
        {
            ErrorLogoutBtn.Content = "退出登录";
            ErrorLogoutBtn.Tag = "logout";
            ErrorLogoutBtn.Visibility = showLogout ? Visibility.Visible : Visibility.Collapsed;
        }
        ShowOnly(ErrorPanel);
    }

    // ------------------------------------------------------------ login events
    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            LoginBtn_Click(sender, e);
        }
    }

    private async void LoginBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var email = EmailBox.Text.Trim();
        var password = PasswordBox.Password;
        if (email.Length == 0 || password.Length == 0)
        {
            ShowErrorInLogin("请输入 Aqua Net 邮箱和密码。");
            return;
        }
        if (!email.Contains('@') || !email.Contains('.'))
        {
            ShowErrorInLogin("请输入有效的邮箱地址。");
            return;
        }
        ShowErrorInLogin(null);
        _busy = true;
        SetLoginBusy(true);
        try
        {
            var info = await _main.Aqua.LoginAsync(email, password);
            if (string.IsNullOrWhiteSpace(info.Token))
            {
                ShowErrorInLogin("Aqua Net 登录响应缺少令牌，请稍后重试。");
                return;
            }
            var userName = !string.IsNullOrWhiteSpace(info.Username) ? info.Username : email.Split('@')[0];
            _main.Session.Set(info.Token, userName, email, RememberBox.IsChecked == true);
            _main.UpdateSidebar();
            _busy = false;
            SetLoginBusy(false);
            await LoadAsync(false);
        }
        catch (AquaNetException ex)
        {
            ShowErrorInLogin(ex.Message);
        }
        catch (Exception ex)
        {
            ShowErrorInLogin("登录失败：" + ex.Message);
        }
        finally
        {
            _busy = false;
            SetLoginBusy(false);
        }
    }

    private async void DemoBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        await LoadAsync(true);
    }

    private void AquaWebBtn_Click(object sender, RoutedEventArgs e)
    {
        _main.OpenExternal(_main.WebBase);
    }

    // ------------------------------------------------------------ data loading
    private async Task LoadAsync(bool demo)
    {
        if (_busy) return;
        _busy = true;
        ShowErrorInLogin(null);
        if (!demo && string.IsNullOrEmpty(_main.Session.Token))
        {
            _busy = false;
            ShowLoginView();
            return;
        }

        LoadingText.Text = demo ? "正在生成示例 B50…" : "正在读取 B50 成绩…";
        ShowOnly(LoadingPanel);
        try
        {
            B50Payload p;
            if (demo)
            {
                var cat = _main.Catalog;
                if (cat is null)
                    throw new InvalidOperationException("示例数据需要先设置游戏路径。请到「设置 → 游戏数据」中选择游戏目录后重试。");
                p = await Task.Run(() => DemoB50.Generate(cat));
            }
            else
            {
                var tok = _main.Session.Token!;
                var profile = await _main.Aqua.GetProfileAsync(tok);
                var rating = await _main.Aqua.GetRatingAsync(tok);
                var cat = _main.Catalog;
                p = await Task.Run(() => B50Normalizer.Normalize(profile, rating, cat));
                if (!string.IsNullOrWhiteSpace(p.Player?.UserName))
                {
                    _main.Session.UpdateUserName(p.Player!.UserName!);
                    _main.UpdateSidebar();
                }
            }
            _payload = p;
            _demo = demo;
            BindResult(p, demo);
            ShowOnly(ResultPanel);
            _main.UpdateSidebar();
        }
        catch (AquaNetException ex) when (ex.Code is "NOT_LOGGED_IN" or "SESSION_EXPIRED" or "AUTH_FAILED")
        {
            _main.Session.Clear();
            _main.UpdateSidebar();
            ShowLoginView("登录已失效，请重新登录。", clearPassword: true);
            _main.ShowToast("登录已失效，请重新登录", error: true);
        }
        catch (Exception ex)
        {
            // Keep previously displayed data when a refresh fails.
            if (_payload is not null && !demo && !_demo)
            {
                ShowOnly(ResultPanel);
                _main.ShowToast("刷新失败：" + ex.Message, error: true);
            }
            else if (demo)
            {
                ShowError(ex.Message, showLogout: false, retryDemo: true, goSettings: true);
            }
            else
            {
                ShowError(ex.Message, showLogout: _main.Session.LoggedIn, retryDemo: false);
            }
        }
        finally
        {
            _busy = false;
        }
    }

    private async void RefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var wasDemo = _demo;
        RefreshBtn.IsEnabled = false;
        RefreshBtn.Content = "刷新中…";
        try
        {
            await LoadAsync(wasDemo);
        }
        finally
        {
            RefreshBtn.IsEnabled = true;
            RefreshBtn.Content = "刷新成绩";
        }
    }

    private void DemoExitBtn_Click(object sender, RoutedEventArgs e)
    {
        ShowLoginView();
    }

    private async void LogoutBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _main.Session.Clear();
        _main.UpdateSidebar();
        ShowLoginView(clearPassword: true);
        _main.ShowToast("已退出登录", error: false);
        await Task.CompletedTask;
    }

    private async void ErrorRetryBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        await LoadAsync(_retryDemo);
    }

    private void ErrorLogoutBtn_Click(object sender, RoutedEventArgs e)
    {
        if ((ErrorLogoutBtn.Tag as string) == "settings")
        {
            _main.Navigate("settings");
            return;
        }
        LogoutBtn_Click(sender, e);
    }

    // ------------------------------------------------------------ binding
    private void BindResult(B50Payload p, bool demo)
    {
        DemoBanner.Visibility = demo ? Visibility.Visible : Visibility.Collapsed;

        var player = p.Player ?? new B50Player();
        var name = string.IsNullOrWhiteSpace(player.UserName) ? "—" : player.UserName!;
        PlayerName.Text = name;
        var initial = name.Trim().Length > 0 ? name.Trim()[..1].ToUpperInvariant() : "M";
        AvatarInitial.Text = initial;
        PlayerVersionText.Text = string.IsNullOrWhiteSpace(player.VersionLabel) ? "日服 1.71" : player.VersionLabel;

        var total = player.Rating != 0 ? player.Rating : p.Totals.Total;
        TotalRating.Text = total.ToString(CultureInfo.InvariantCulture);
        HighestText.Text = player.HighestRating.HasValue ? player.HighestRating.Value.ToString(CultureInfo.InvariantCulture) : "—";
        PlayCountText.Text = player.PlayCount.HasValue ? player.PlayCount.Value.ToString(CultureInfo.InvariantCulture) : "—";

        var best = p.Best35 ?? new List<B50Entry>();
        var newest = p.New15 ?? new List<B50Entry>();
        var bestSum = p.Totals?.Best35 ?? best.Sum(x => x.Rating ?? 0);
        var newSum = p.Totals?.New15 ?? newest.Sum(x => x.Rating ?? 0);

        BestTotalText.Text = bestSum.ToString(CultureInfo.InvariantCulture);
        NewTotalText.Text = newSum.ToString(CultureInfo.InvariantCulture);
        BestSumText.Text = bestSum.ToString(CultureInfo.InvariantCulture);
        NewSumText.Text = newSum.ToString(CultureInfo.InvariantCulture);
        BestAvgText.Text = best.Count > 0 ? $"均分 {bestSum / (double)best.Count:0.0}" : "均分 —";
        NewAvgText.Text = newest.Count > 0 ? $"均分 {newSum / (double)newest.Count:0.0}" : "均分 —";

        var oldShare = Math.Max(0, bestSum);
        var newShare = Math.Max(0, newSum);
        if (oldShare + newShare <= 0) { oldShare = 1; newShare = 1; }
        ComposeColOld.Width = new GridLength(oldShare, GridUnitType.Star);
        ComposeColNew.Width = new GridLength(newShare, GridUnitType.Star);

        BestCountText.Text = $"{best.Count} / 35 SONGS";
        NewCountText.Text = $"{newest.Count} / 15 SONGS";
        var latestName = _main.Catalog?.LatestVersion.Name;
        NewSectionDesc.Text = $"当期版本（{(string.IsNullOrWhiteSpace(latestName) ? "MAGiCAL" : latestName)}）中单曲 Rating 最高的 15 首（新曲最佳）";

        BestList.ItemsSource = best.Select(e => VmFactory.SongCard(e, _main.Jackets)).ToList();
        BestEmpty.Visibility = best.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BestList.Visibility = best.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        NewList.ItemsSource = newest.Select(e => VmFactory.SongCard(e, _main.Jackets)).ToList();
        NewEmpty.Visibility = newest.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NewList.Visibility = newest.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        // warnings / notices
        var notices = new List<UIElement>();
        foreach (var w in (p.Warnings ?? new List<string>()).Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            var tb = new TextBlock { Text = "提示：" + w, FontSize = 11.5, Foreground = Palette.B("#8A5A12"), TextWrapping = TextWrapping.Wrap };
            notices.Add(new Border
            {
                Background = Palette.B("#FFF8EC"), BorderBrush = Palette.B("#F3DCB2"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 6),
                Child = tb,
            });
        }
        if ((best.Count > 0 && best.Count < 35) || (newest.Count > 0 && newest.Count < 15))
        {
            var parts = new List<string>();
            if (best.Count < 35) parts.Add($"BEST 35 本次返回 {best.Count} / 35 首，未填满的部分不计入小计");
            if (newest.Count < 15) parts.Add($"NEW 15 本次返回 {newest.Count} / 15 首，未填满的部分不计入小计");
            notices.Add(new Border
            {
                Background = Palette.PrimarySoft, BorderBrush = Palette.B("#D8F0FC"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 7, 10, 7),
                Child = new TextBlock { Text = string.Join("；", parts) + "。", FontSize = 11.5, Foreground = Palette.PrimaryDeep, TextWrapping = TextWrapping.Wrap },
            });
        }
        NoticesList.ItemsSource = notices;
        NoticesList.Visibility = notices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var timeText = p.FetchedAt != default
            ? p.FetchedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        FootText.Text = (demo ? "示例数据（非真实成绩） · " : "数据来源：Aqua Net · ")
                        + $"曲库：本机日服 1.71 · {(demo ? "生成" : "更新")}时间：{timeText} · 封面：本机内置资源 / 本地资源";
    }
}
