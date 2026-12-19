using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MaiDeck.Helpers;

namespace MaiDeck.Views;

public partial class SettingsView : UserControl
{
    private MainWindow _main = null!;
    private bool _busy;

    public SettingsView()
    {
        InitializeComponent();
    }

    public void Attach(MainWindow main) => _main = main;

    public Task OnActivatedAsync()
    {
        RefreshView();
        return Task.CompletedTask;
    }

    public void RefreshView()
    {
        if (_main is null) return;
        Apply(_main.GetStatus(), setInput: true);
    }

    private void Apply(AppStatus s, bool setInput)
    {
        // detection pill
        DetectPill.Background = s.Detected ? Palette.B("#EAFBF4") : Palette.B("#FFF8EC");
        DetectDot.Fill = s.Detected ? Palette.Success : Palette.B("#C58A2A");
        DetectText.Text = s.Detected ? "已检测" : "未检测";
        DetectText.Foreground = s.Detected ? Palette.B("#0C6B50") : Palette.B("#8A5A12");

        PathSourceText.Text = s.AppliedFrom switch
        {
            "config" => "自定义路径（已保存到 app\\data\\config.json）",
            "env" => "由环境变量 MAIDECK_STREAMING_ASSETS 指定",
            "auto" => "自动检测（MaiDeck 位于模拟器目录附近）",
            _ => "—",
        };
        PackageText.Text = string.IsNullOrWhiteSpace(s.PackageDir) ? "—" : s.PackageDir!;
        StreamingText.Text = string.IsNullOrWhiteSpace(s.StreamingAssets) ? "—" : s.StreamingAssets!;
        MusicCountText.Text = s.Detected ? $"{s.MusicCount} 首 · 来自 A000 / A001 官谱，不含 A002" : "—";
        VersionText.Text = s.Detected ? $"日服 1.71 · {s.LatestVersionName} · {s.LatestVersionCount} 首" : "—";
        CustomDirText.Text = s.Detected
            ? $"A002 · {(s.CustomDirExists ? "已就绪" : "首次导入时创建")} · 已导入 {s.CustomCount} 首"
            : "未检测";
        DataDirText.Text = s.DataDir;
        DataDirText.ToolTip = s.DataDir;
        AccountDirNote.Text = $"账号数据（仅登录令牌 session.json）：{Path.Combine(s.AccountDir, "session.json")}";

        GameWarningBorder.Visibility = s.Detected ? Visibility.Collapsed : Visibility.Visible;
        if (!s.Detected) GameWarningText.Text = s.GameError ?? "请填写游戏路径。";

        if (setInput)
        {
            var text = s.PackageDir ?? s.StreamingAssets ?? "";
            GamePathBox.Text = text;
        }
        ResetPathBtn.IsEnabled = s.IsCustomPath && !_busy;

        // account
        AuthPill.Background = s.LoggedIn ? Palette.B("#EAFBF4") : Palette.B("#F3FAFE");
        AuthDot.Fill = s.LoggedIn ? Palette.B("#1FB57D") : Palette.B("#A9C0CD");
        AuthStatusText.Text = s.LoggedIn ? "已登录" : "未登录";
        AuthStatusText.Foreground = s.LoggedIn ? Palette.B("#0C6B50") : Palette.Muted;
        AuthUserText.Text = string.IsNullOrWhiteSpace(s.UserName) ? "—" : s.UserName!;
        AuthEmailText.Text = string.IsNullOrWhiteSpace(s.Email) ? "—" : s.Email!;
        AuthRememberText.Text = s.LoggedIn ? (s.Remember ? "已开启（仅本机保存登录令牌）" : "未开启") : "—";
        ApiBaseText.Text = s.ApiBase;
        LogoutSettingsBtn.Visibility = s.LoggedIn ? Visibility.Visible : Visibility.Collapsed;
        GoLoginBtn.Visibility = s.LoggedIn ? Visibility.Collapsed : Visibility.Visible;
        AuthSummaryText.Text = s.LoggedIn ? $"{s.UserName ?? "—"} · {s.Email ?? "—"}" : "未登录（登录后可查询 B50）";

        // about
        AboutVersionText.Text = s.Detected ? $"日服 1.71 · {s.LatestVersionName} · {s.LatestVersionCount} 首" : "未检测到游戏数据";
        ConverterText.Text = s.ConverterAvailable
            ? $"可用 · MuConvert v{s.ConverterVersion}（位于 app\\vendor\\MuConvert）"
            : "不可用（未检测到游戏数据，或缺少 app\\vendor\\MuConvert；仍可导入 MA2 谱面）";
    }

    private void GamePathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        PathErrorBorder.Visibility = Visibility.Collapsed;
        GamePathBox.ClearValue(Control.BorderBrushProperty);
    }

    private void GamePathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SavePathBtn_Click(sender, e);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        RefreshBtn.IsEnabled = !busy;
        GoLoginBtn.IsEnabled = !busy;
        SavePathBtn.IsEnabled = !busy;
        ResetPathBtn.IsEnabled = !busy && _main.GetStatus().IsCustomPath;
        GamePathBox.IsEnabled = !busy;
        SavePathBtn.Content = busy ? "检测中…" : "保存并重新检测";
    }

    private async void SavePathBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var text = GamePathBox.Text.Trim();
        if (text.Length == 0)
        {
            await ResetAndRefreshAsync("已恢复自动检测并重新载入曲库");
            return;
        }
        PathErrorBorder.Visibility = Visibility.Collapsed;
        GamePathBox.ClearValue(Control.BorderBrushProperty);
        SetBusy(true);
        try
        {
            var (ok, error) = await _main.ApplyGamePathAsync(text);
            if (ok)
            {
                Apply(_main.GetStatus(), setInput: true);
                _main.ShowToast("已更新游戏路径并重新载入曲库");
            }
            else
            {
                PathErrorText.Text = error ?? "路径无效。";
                PathErrorBorder.Visibility = Visibility.Visible;
                GamePathBox.BorderBrush = Palette.Danger;
                GamePathBox.Focus();
            }
        }
        catch (Exception ex)
        {
            PathErrorText.Text = "保存失败：" + ex.Message;
            PathErrorBorder.Visibility = Visibility.Visible;
            GamePathBox.BorderBrush = Palette.Danger;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task ResetAndRefreshAsync(string toastMessage)
    {
        if (_busy) return;
        PathErrorBorder.Visibility = Visibility.Collapsed;
        GamePathBox.ClearValue(Control.BorderBrushProperty);
        SetBusy(true);
        try
        {
            await _main.ResetGamePathAsync();
            Apply(_main.GetStatus(), setInput: true);
            _main.ShowToast(toastMessage);
        }
        catch (Exception ex)
        {
            _main.ShowToast("恢复自动检测失败：" + ex.Message, error: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ResetPathBtn_Click(object sender, RoutedEventArgs e)
    {
        await ResetAndRefreshAsync("已恢复自动检测并重新载入曲库");
    }

    private async void RefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            await _main.RefreshStatusAsync();
            Apply(_main.GetStatus(), setInput: true);
            _main.ShowToast("已重新检测本机状态");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void LogoutSettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _main.Session.Clear();
        _main.UpdateSidebar();
        _main.B50Page.OnExternalLogout();
        Apply(_main.GetStatus(), setInput: false);
        _main.ShowToast("已退出登录");
    }

    private void GoLoginBtn_Click(object sender, RoutedEventArgs e)
    {
        _main.Navigate("b50");
    }

    private void WebLinkBtn_Click(object sender, RoutedEventArgs e)
    {
        _main.OpenExternal(_main.WebBase);
    }
}
