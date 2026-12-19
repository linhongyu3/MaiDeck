using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using MaiDeck.Helpers;
using MaiDeck.Models;
using MaiDeck.Services;

namespace MaiDeck.Views;

public partial class AimeView : UserControl
{
    private MainWindow _main = null!;
    private AimeSnapshot? _snapshot;
    private bool _busy;
    private string? _loadedToken;
    private AimeCardReadResult? _physicalRead;

    public AimeView()
    {
        InitializeComponent();
    }

    public void Attach(MainWindow main) => _main = main;

    public void OnGameChanged()
    {
        _snapshot = null;
        _loadedToken = null;
        if (IsVisible && _main?.Ready == true) _ = OnActivatedAsync();
    }

    public async Task OnActivatedAsync()
    {
        if (_main is null || !_main.Ready) return;
        var token = _main.Session.Token;
        if (string.IsNullOrEmpty(token))
        {
            ShowLogin();
            return;
        }
        if (_busy) return;
        if (_loadedToken == token && _snapshot is not null) return;
        if (_loadedToken is not null && _loadedToken != token) _physicalRead = null;
        if (_physicalRead is not null)
        {
            _busy = true;
            try { await ApplyPhysicalReadAsync(_physicalRead); }
            finally { _busy = false; }
        }
        else
        {
            await LoadAsync();
        }
    }

    private void ShowOnly(UIElement target)
    {
        LoginPanel.Visibility = Visibility.Collapsed;
        LoadingPanel.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Collapsed;
        ContentPanel.Visibility = Visibility.Collapsed;
        target.Visibility = Visibility.Visible;
    }

    private void ShowLogin()
    {
        var card = _main is null ? new AimeCardReadResult() : AimeCardFile.Read(_main.Paths);
        LoginLocalCardText.Text = card.Found
            ? $"本机卡文件（{(card.Source == "felica.txt" ? "DEVICE\\felica.txt" : "DEVICE\\aime.txt")}）：卡号 {AimeCardFile.Mask(card.AccessCode)}。实体 Aime 卡请在登录后点「读取实体 Aime 卡」或输入游戏「查看卡号」里的卡号。"
            : "本机卡：" + (card.Error ?? "未读取到 DEVICE\\aime.txt / felica.txt") + "；实体卡请登录后点「读取实体 Aime 卡」或输入卡号。";
        ShowOnly(LoginPanel);
        Scroll.ScrollToTop();
    }

    private void ShowError(string message, bool showLoginBtn)
    {
        ErrorMessage.Text = message;
        ErrorLoginBtn.Visibility = showLoginBtn ? Visibility.Visible : Visibility.Collapsed;
        ShowOnly(ErrorPanel);
        Scroll.ScrollToTop();
    }

    private async Task LoadAsync()
    {
        if (_busy) return;
        if (_main.Session.Token is null)
        {
            ShowLogin();
            return;
        }
        _busy = true;
        LoadingText.Text = "正在读取本机 Aime 卡与游戏数据…";
        if (_snapshot is null) ShowOnly(LoadingPanel);
        try
        {
            var token = _main.Session.Token!;
            var snap = await AimeDataService.LoadAsync(_main.Aqua, token, _main.Paths, _main.Catalog);
            _physicalRead = null;
            _snapshot = snap;
            _loadedToken = token;
            Bind(snap);
            ShowOnly(ContentPanel);
            Scroll.ScrollToTop();
        }
        catch (AquaNetException ex) when (ex.Code == "NOT_LOGGED_IN")
        {
            _main.Session.Clear();
            _main.UpdateSidebar();
            _snapshot = null;
            _loadedToken = null;
            ShowLogin();
            _main.ShowToast("登录已失效，请重新登录", error: true);
        }
        catch (Exception ex)
        {
            if (_snapshot is not null)
            {
                ShowOnly(ContentPanel);
                _main.ShowToast("刷新失败：" + ex.Message, error: true);
            }
            else
            {
                ShowError(ex.Message, showLoginBtn: true);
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
        RefreshBtn.IsEnabled = false;
        try
        {
            _loadedToken = null;
            if (_physicalRead is not null)
            {
                _busy = true;
                try { await ApplyPhysicalReadAsync(_physicalRead); }
                finally { _busy = false; }
            }
            else
            {
                await LoadAsync();
            }
            if (_snapshot is not null) _main.ShowToast("已刷新 Aime 卡游戏数据");
        }
        finally
        {
            RefreshBtn.IsEnabled = true;
        }
    }

    private void GoLoginBtn_Click(object sender, RoutedEventArgs e) => _main.Navigate("b50");

    private async void ErrorRetryBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _loadedToken = null;
        if (_physicalRead is not null)
        {
            _busy = true;
            try { await ApplyPhysicalReadAsync(_physicalRead); }
            finally { _busy = false; }
        }
        else
        {
            await LoadAsync();
        }
    }

    // ------------------------------------------------------------------ entity Aime card reading

    private void SetScanStatus(string text, bool error = false)
    {
        ScanStatusText.Text = text;
        ScanStatusText.Foreground = error ? Palette.Danger : Palette.B("#245A73");
        ScanStatusBorder.Background = error ? Palette.B("#FFF1F0") : Palette.B("#F1FAFF");
        ScanStatusBorder.BorderBrush = error ? Palette.B("#F6CFCC") : Palette.B("#CDECFB");
        ScanStatusBorder.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void ScanPhysicalBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_main.Session.Token is null)
        {
            SetScanStatus("请先登录 Aqua Net 账号，再读取实体 Aime 卡。", error: true);
            ShowLogin();
            return;
        }
        _busy = true;
        ScanPhysicalBtn.IsEnabled = false;
        ManualReadBtn.IsEnabled = false;
        ScanPhysicalBtn.Content = "等待刷卡…";
        SetScanStatus("正在查找 PC/SC 读卡器… 请将实体 Aime 卡平放在读卡器上（最多等待 20 秒）。");
        try
        {
            var res = await Task.Run(() => AimePcscReader.Read(TimeSpan.FromSeconds(20)));
            if (res.Card is null)
            {
                SetScanStatus("实体 Aime 卡读取失败：" + (res.Error ?? "未知错误"), error: true);
                return;
            }
            var read = new AimeCardReadResult
            {
                AccessCode = res.Card.CardId,
                Source = "reader",
                CardKind = res.Card.CardKind,
                ReaderName = res.Card.ReaderName,
            };
            SetScanStatus($"已读到实体 Aime 卡：{AimeCardFile.Mask(read.AccessCode)}（{read.CardKind} · {read.ReaderName}）");
            await ApplyPhysicalReadAsync(read);
        }
        catch (Exception ex)
        {
            SetScanStatus("实体 Aime 卡读取失败：" + ex.Message, error: true);
        }
        finally
        {
            _busy = false;
            ScanPhysicalBtn.IsEnabled = true;
            ManualReadBtn.IsEnabled = true;
            ScanPhysicalBtn.Content = "读取实体 Aime 卡";
        }
    }

    private async void ManualReadBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_main.Session.Token is null)
        {
            SetScanStatus("请先登录 Aqua Net 账号，再读取 Aime 卡数据。", error: true);
            ShowLogin();
            return;
        }
        var text = ManualCodeBox.Text.Trim();
        if (!AimeCardFile.IsValidCode(text, out _))
        {
            SetScanStatus("卡号格式无效：应为 16 位或 20 位字母数字（游戏「查看卡号」显示的内容，不含空格、横线）。", error: true);
            return;
        }
        _busy = true;
        ManualReadBtn.IsEnabled = false;
        try
        {
            SetScanStatus($"正在用卡号 {AimeCardFile.Mask(text)} 读取…");
            var read = new AimeCardReadResult { AccessCode = text, Source = "manual" };
            await ApplyPhysicalReadAsync(read);
        }
        finally
        {
            _busy = false;
            ManualReadBtn.IsEnabled = true;
        }
    }

    /// <summary>
    /// Read game data for an entity card read: match it against the account's card list, optionally
    /// bind it (with confirmation), switch the master card temporarily when needed, fetch the data,
    /// then restore the previous master card.
    /// </summary>
    private async Task ApplyPhysicalReadAsync(AimeCardReadResult read)
    {
        if (_main.Session.Token is null)
        {
            ShowLogin();
            return;
        }
        LoadingText.Text = "正在读取实体 Aime 卡的游戏数据…";
        if (_snapshot is null) ShowOnly(LoadingPanel);
        var switched = false;
        AimeCardDto? oldMaster = null;
        try
        {
            var token = _main.Session.Token!;
            var cards = await _main.Aqua.GetCardsAsync(token);
            var match = cards.FirstOrDefault(c => c.AccessCodes.Any(a => AimeCardFile.Matches(a, read.AccessCode)));
            if (match is null)
            {
                var masked = AimeCardFile.Mask(read.AccessCode);
                var ok = await _main.ConfirmAsync(
                    $"绑定实体 Aime 卡 {masked}？",
                    "这张卡还没有绑定到当前 Aqua Net 账号。绑定后它会出现在账号的 Aime 卡列表里，并可以读取它的游戏数据（与 Aqua Net 网页版「卡片 → 绑定新卡片」相同）。\n\n绑定只建立账号与卡片的关联，不会删除任何游戏数据；如果这张卡已经绑定到别的 Aqua Net 账号，服务器会拒绝。",
                    "绑定并读取", danger: false);
                if (!ok)
                {
                    SetScanStatus($"已读取到 Aime 卡 {masked}，但它还没有绑定到当前 Aqua Net 账号；未读取游戏数据。");
                    if (_snapshot is not null) ShowOnly(ContentPanel);
                    return;
                }
                SetScanStatus($"正在绑定 Aime 卡 {masked}…");
                await _main.Aqua.BindCardAsync(token, AimeCardFile.Normalize(read.AccessCode));
                cards = await _main.Aqua.GetCardsAsync(token);
                match = cards.FirstOrDefault(c => c.AccessCodes.Any(a => AimeCardFile.Matches(a, read.AccessCode)));
                if (match is null)
                    throw new AquaNetException("AQUA_NET_ERROR", "绑定请求已提交，但卡片列表中没有找到这张卡；请稍后点「刷新数据」重试。", 502);
            }

            oldMaster = cards.FirstOrDefault(c => c.IsMasterCard);
            if (oldMaster is null || oldMaster.Id != match.Id)
            {
                SetScanStatus($"正在临时切换到 Aime 卡 {AimeCardFile.Mask(read.AccessCode)} 读取数据（读完会切回原主卡）…");
                await _main.Aqua.SetMasterCardAsync(token, match.Id);
                switched = true;
            }

            AimeSnapshot snap;
            string? restoreWarning = null;
            try
            {
                snap = await AimeDataService.LoadAsync(_main.Aqua, token, _main.Paths, _main.Catalog, read);
            }
            finally
            {
                if (switched && oldMaster is not null)
                {
                    try { await _main.Aqua.SetMasterCardAsync(token, oldMaster.Id); }
                    catch (Exception ex)
                    {
                        restoreWarning = "读取完成，但恢复原主卡（#" + oldMaster.Id + "）失败：" + ex.Message + "。请到 Aqua Net 网页版把主卡切回。";
                    }
                }
            }
            if (switched && oldMaster is not null && restoreWarning is null)
                snap.Warnings.Add($"读取时临时把主卡切换为 #{match.Id}（{AimeCardFile.Mask(read.AccessCode)}），读取后已切回原主卡 #{oldMaster.Id}；Aqua Net 账号的主卡设置没有改变。");
            if (restoreWarning is not null) snap.Warnings.Add(restoreWarning);

            _physicalRead = read;
            _snapshot = snap;
            _loadedToken = token;
            Bind(snap);
            ShowOnly(ContentPanel);
            Scroll.ScrollToTop();
            SetScanStatus($"已读取实体 Aime 卡：{AimeCardFile.Mask(read.AccessCode)}（{read.CardKind ?? (read.Source == "manual" ? "手动输入卡号" : read.Source == "reader" ? "PC/SC 读卡器" : "Aime 卡")}{(string.IsNullOrWhiteSpace(read.ReaderName) ? "" : " · " + read.ReaderName)}）");
            _main.ShowToast("已读取实体 Aime 卡的游戏数据");
        }
        catch (AquaNetException ex) when (ex.Code == "NOT_LOGGED_IN")
        {
            _main.Session.Clear();
            _main.UpdateSidebar();
            _snapshot = null;
            _loadedToken = null;
            _physicalRead = null;
            ShowLogin();
            _main.ShowToast("登录已失效，请重新登录", error: true);
        }
        catch (Exception ex)
        {
            SetScanStatus("读取实体 Aime 卡游戏数据失败：" + ex.Message, error: true);
            if (_snapshot is null) ShowError(ex.Message, showLoginBtn: true);
            else ShowOnly(ContentPanel);
            _main.ShowToast("读取失败：" + ex.Message, error: true);
        }
    }

    // ------------------------------------------------------------------ binding

    private static string When(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return "—";
        if (DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dt))
            return dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return iso!.Trim();
    }

    private void Bind(AimeSnapshot s)
    {
        var p = s.Profile;
        var display = s.DisplayCard;

        // ---- Aime card visual (local card when matched, else account's master/first card)
        var displayCode = s.LocalCard is not null
            ? (s.LocalCode ?? "")
            : (display?.AccessCodes.FirstOrDefault() ?? p.AccessCode ?? s.LocalCode ?? "");
        CardCodeText.Text = AimeCardFile.Mask(displayCode);
        CardHolderText.Text = string.IsNullOrWhiteSpace(p.UserName) ? "—" : p.UserName;
        CardIdText.Text = display is null ? "" : $"CARD #{display.Id}";
        var isPhysical = s.LocalSource is "reader" or "manual";
        CardTypeText.Text = isPhysical ? "PHYSICAL CARD" : display is not null && display.IsMasterCard ? "MASTER CARD" : "AIME CARD";
        CardDatesText.Text = display is null
            ? "账号下未绑定 Aime 卡"
            : $"绑定 {When(display.RegisterTime)}  ·  最近使用 {When(display.AccessTime)}";

        var where = s.LocalSource switch
        {
            "reader" => $"实体 Aime 卡 · PC/SC 读卡器：{ValueOrDash(s.LocalReaderName)}（{ValueOrDash(s.LocalCardKind)}）",
            "manual" => "实体 Aime 卡 · 手动输入卡号",
            "felica.txt" => "本机 DEVICE\\felica.txt",
            "aime.txt" => "本机 DEVICE\\aime.txt",
            _ => "本机 Aime 卡",
        };
        if (s.LocalCard is not null)
            CardSourceText.Text = $"{where} 已匹配" + (s.Cards.Count > 1 ? $"；账号下共 {s.Cards.Count} 张卡" : "");
        else if (s.LocalCode is null)
            CardSourceText.Text = "未读取到本机 Aime 卡" + (s.LocalFileError is null ? "" : "（" + s.LocalFileError + "）") + "；以下显示账号绑定的" + (display?.IsMasterCard == true ? "主卡" : "卡片") + "对应的游戏数据。";
        else
            CardSourceText.Text = where + " 的卡号不在当前账号卡片列表中；以下显示账号绑定卡对应的游戏数据。";

        // ---- profile
        ProfileNameText.Text = string.IsNullOrWhiteSpace(p.UserName) ? "—" : p.UserName;
        ProfileTitleText.Text = "称号 · " + (string.IsNullOrWhiteSpace(p.Title) ? "—" : p.Title);
        ProfileRatingText.Text = p.PlayerRating?.ToString(CultureInfo.InvariantCulture) ?? "—";
        ProfileHighestText.Text = p.HighestRating?.ToString(CultureInfo.InvariantCulture) ?? "—";
        ProfilePlayCountText.Text = p.PlayCount?.ToString(CultureInfo.InvariantCulture) ?? "—";
        ProfileIdLine.Text = $"玩家 ID {(p.PlayerId.HasValue ? "#" + p.PlayerId.Value : "—")} · 游戏 {(string.IsNullOrWhiteSpace(p.GameId) ? "—" : p.GameId)}";
        ProfileVersionLine.Text = $"ROM {ValueOrDash(p.LastRomVersion)} · 数据版本 {ValueOrDash(p.LastDataVersion)}";
        ProfileLastPlayLine.Text = "最近游玩 " + When(p.LastPlayDate);
        ProfileFirstPlayLine.Text = "初次游玩 " + When(p.FirstPlayDate);
        if (!string.IsNullOrWhiteSpace(p.Comment))
        {
            ProfileCommentText.Text = "留言：" + p.Comment;
            ProfileCommentText.Visibility = Visibility.Visible;
        }
        else
        {
            ProfileCommentText.Visibility = Visibility.Collapsed;
        }
        ProfileSourceText.Text = $"读取于 {s.FetchedAt:HH:mm:ss}";

        // ---- statistics
        var st = s.Stats;
        StatClearText.Text = st.Clear.ToString(CultureInfo.InvariantCulture);
        StatFcText.Text = (st.FullCombo + st.FullComboPlus).ToString(CultureInfo.InvariantCulture);
        StatFsText.Text = (st.FullSync + st.FullSyncPlus + st.FullSyncDx + st.FullSyncDxPlus).ToString(CultureInfo.InvariantCulture);
        StatApText.Text = (st.AllPerfect + st.AllPerfectPlus).ToString(CultureInfo.InvariantCulture);
        StatSssText.Text = (st.RankSss + st.RankSssp).ToString(CultureInfo.InvariantCulture);
        StatScoresText.Text = s.Scores.Count.ToString(CultureInfo.InvariantCulture);
        StatsSummaryText.Text = $"共 {s.Cards.Count} 张 Aime 卡 · {s.Scores.Count} 张已游玩谱面";

        // ---- recent plays
        var plays = s.RecentPlays.Select(x => AimeVmFactory.Play(x, _main.Jackets)).ToList();
        RecentList.ItemsSource = plays;
        RecentCountText.Text = $"{plays.Count} 次";
        RecentEmpty.Visibility = plays.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentList.Visibility = plays.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        // ---- played scores
        var scores = s.Scores.Select(x => AimeVmFactory.Score(x, _main.Jackets)).ToList();
        ScoresList.ItemsSource = scores;
        ScoresCountText.Text = $"{scores.Count} 张";
        ScoresEmpty.Visibility = scores.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ScoresList.Visibility = scores.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        // ---- warnings
        if (s.Warnings.Count > 0)
        {
            WarnText.Text = string.Join("\n", s.Warnings.Select(w => "• " + w));
            WarnBanner.Visibility = Visibility.Visible;
        }
        else
        {
            WarnBanner.Visibility = Visibility.Collapsed;
        }

        FootText.Text = $"数据来源：Aqua Net 游戏存档（card/list · playerInfo · profile/export · statistic · playlog/listDetail）· 卡号来源：{where} · 读取时间 {s.FetchedAt:yyyy-MM-dd HH:mm:ss} · 卡号仅显示首尾，完整值不写出到任何文件";
    }

    private static string ValueOrDash(string? v) => string.IsNullOrWhiteSpace(v) ? "—" : v!.Trim();
}
