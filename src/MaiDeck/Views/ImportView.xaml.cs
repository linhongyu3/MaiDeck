using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MaiDeck.Helpers;
using MaiDeck.Models;
using MaiDeck.Services;
using Microsoft.Win32;

namespace MaiDeck.Views;

public partial class ImportView : UserControl
{
    private sealed class ChartRowUi
    {
        public int DifficultyIndex;
        public string Difficulty = "";
        public string SourceFile = "";
        public int Notes;
        public required TextBox Box;
    }

    private MainWindow _main = null!;
    private ImportAnalysis? _analysis;
    private string? _token;
    private Song? _audioSource;
    private readonly List<ChartRowUi> _chartRows = new();
    private List<AudioItemVm> _audioItems = new();
    private bool _audioUpdating;
    private bool _busy;
    private bool _suppressAudioSearch;
    private bool _usePackageAudio;
    private string? _packageAudioName;
    private readonly DispatcherTimer _audioTimer;

    public ImportView()
    {
        InitializeComponent();
        _audioTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(330) };
        _audioTimer.Tick += (_, _) =>
        {
            _audioTimer.Stop();
            LoadAudio(AudioSearchBox.Text);
        };

        TitleBox.TextChanged += (_, _) => { ClearCommitError(); UpdateCommitHint(); };
        ArtistBox.TextChanged += (_, _) => { ClearCommitError(); };
        DesignerBox.TextChanged += (_, _) => { ClearCommitError(); };
        BpmBox.TextChanged += (_, _) => { BpmBox.ClearValue(Control.BorderBrushProperty); ClearCommitError(); UpdateCommitHint(); };
    }

    public void Attach(MainWindow main) => _main = main;

    public void OnGameChanged()
    {
        ResetFlow();
        UpdateGameState();
        _ = RefreshCustomAsync();
    }

    public async Task OnActivatedAsync()
    {
        if (_main is null || !_main.Ready) return;
        UpdateGameState();
        await RefreshCustomAsync();
    }

    // ------------------------------------------------------------ game state
    private bool GameReady => _main is not null && _main.Catalog is not null && _main.Importer is not null;

    private void UpdateGameState()
    {
        var detected = GameReady;
        UndetectedBanner.Visibility = detected ? Visibility.Collapsed : Visibility.Visible;
        if (!detected)
        {
            UndetectedText.Text = _main?.GetStatus().GameError ?? "设置游戏路径后即可解析谱面并写入 A002。";
            DropZone.Opacity = 0.55;
            CustomUndetectedCard.Visibility = Visibility.Visible;
            CustomEmptyCard.Visibility = Visibility.Collapsed;
            CustomList.Visibility = Visibility.Collapsed;
            CustomErrorBorder.Visibility = Visibility.Collapsed;
        }
        else
        {
            DropZone.Opacity = 1;
            CustomUndetectedCard.Visibility = Visibility.Collapsed;
        }
        UpdateCommitHint();
    }

    private bool EnsureGame()
    {
        if (GameReady) return true;
        ShowPickError("未检测到游戏数据。请先到「设置 → 游戏数据」中设置游戏路径，然后再导入自制谱。");
        return false;
    }

    private void GoSettingsBtn_Click(object sender, RoutedEventArgs e) => _main.Navigate("settings");

    // ------------------------------------------------------------ step 1: pick / upload
    private void ShowPickError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            PickErrorBorder.Visibility = Visibility.Collapsed;
            PickErrorText.Text = "";
        }
        else
        {
            PickErrorText.Text = message!;
            PickErrorBorder.Visibility = Visibility.Visible;
        }
    }

    private void SetPickBusy(string? busyText)
    {
        if (busyText is null)
        {
            PickBusyPanel.Visibility = Visibility.Collapsed;
            PathBtn.IsEnabled = true;
            PathBox.IsEnabled = true;
            DropZone.IsEnabled = true;
            DropZone.Opacity = GameReady ? 1 : 0.55;
        }
        else
        {
            PickBusyText.Text = busyText;
            PickBusyPanel.Visibility = Visibility.Visible;
            PickBusyPanel.UpdateLayout();
            PathBtn.IsEnabled = false;
            PathBox.IsEnabled = false;
            DropZone.IsEnabled = false;
            DropZone.Opacity = 0.6;
        }
    }

    private async void DropZone_Click(object sender, MouseButtonEventArgs e)
    {
        if (_busy || !EnsureGame()) return;
        var dlg = new OpenFileDialog
        {
            Title = "选择自制谱包",
            Filter = "自制谱包 (*.zip;*.txt;*.ma2)|*.zip;*.txt;*.ma2|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dlg.ShowDialog() == true) await UploadFileAsync(dlg.FileName);
    }

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        if (!_busy && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            DropZone.BorderBrush = Palette.Primary;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void DropZone_DragLeave(object sender, DragEventArgs e)
    {
        DropZone.ClearValue(Border.BorderBrushProperty);
    }

    private async void DropZone_Drop(object sender, DragEventArgs e)
    {
        DropZone.ClearValue(Border.BorderBrushProperty);
        if (_busy || !EnsureGame()) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            await UploadFileAsync(files[0]);
    }

    private async Task UploadFileAsync(string filePath)
    {
        if (_busy || !EnsureGame()) return;
        var name = Path.GetFileName(filePath);
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext is not (".zip" or ".txt" or ".ma2"))
        {
            ShowPickError("仅支持 .zip、.txt（maidata.txt）或 .ma2 文件。");
            return;
        }
        long size;
        try { size = new FileInfo(filePath).Length; }
        catch (Exception ex) { ShowPickError("无法读取文件：" + ex.Message); return; }
        if (size <= 0) { ShowPickError("文件内容为空。"); return; }
        if (size > 80L * 1024 * 1024) { ShowPickError("文件过大（上限 80 MB）。"); return; }

        ShowPickError(null);
        _busy = true;
        try
        {
            SetPickBusy($"正在读取 {name} …");
            var bytes = await Task.Run(() => File.ReadAllBytes(filePath));
            SetPickBusy("正在上传并解析谱面…");
            var token = await Task.Run(() => _main.Importer!.Upload(name, bytes));
            SetPickBusy("正在调用 MuConvert 转换 / 解析谱面…");
            var an = await Task.Run(() => _main.Importer!.Analyze(token: token));
            ShowAnalysis(an);
        }
        catch (ImportException ex)
        {
            ShowPickError("解析失败：" + ex.Message);
        }
        catch (Exception ex)
        {
            ShowPickError("解析失败：" + ex.Message);
        }
        finally
        {
            _busy = false;
            SetPickBusy(null);
        }
    }

    private void PathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            PathBtn_Click(sender, e);
        }
    }

    private async void PathBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !EnsureGame()) return;
        var value = PathBox.Text.Trim().Trim('"');
        if (value.Length == 0)
        {
            ShowPickError("请输入本机谱面文件夹或 zip 的完整路径。");
            PathBox.Focus();
            return;
        }
        ShowPickError(null);
        _busy = true;
        try
        {
            SetPickBusy("正在读取并解析本机路径…");
            var an = await Task.Run(() => _main.Importer!.Analyze(path: value));
            ShowAnalysis(an);
        }
        catch (ImportException ex)
        {
            ShowPickError("解析失败：" + ex.Message);
        }
        catch (Exception ex)
        {
            ShowPickError("解析失败：" + ex.Message);
        }
        finally
        {
            _busy = false;
            SetPickBusy(null);
        }
    }

    // ------------------------------------------------------------ step 2: analysis form
    private void ShowAnalysis(ImportAnalysis? an)
    {
        if (an is null || an.Charts is null || an.Charts.Count == 0)
        {
            ShowPickError("解析结果为空：没有识别到可导入的难度谱面。请检查谱面文件后重试。");
            return;
        }
        if (an.Errors is { Count: > 0 })
        {
            ShowPickError("解析失败：" + string.Join("；", an.Errors));
            return;
        }
        ShowPickError(null);
        _analysis = an;
        _token = an.Token;
        _audioSource = null;
        _chartRows.Clear();
        ChartsPanel.Children.Clear();
        ClearCommitError();
        ChartErrorBorder.Visibility = Visibility.Collapsed;
        SuccessCard.Visibility = Visibility.Collapsed;

        SourcePillText.Text = an.SourceType == "simai" ? "SIMAI · 已解析" : "MA2 · 已解析";
        TitleBox.Text = an.Title ?? "";
        ArtistBox.Text = an.Artist ?? "";
        DesignerBox.Text = an.Designer ?? (an.Title ?? "");
        BpmBox.Text = an.Bpm.HasValue ? an.Bpm.Value.ToString("0.##", CultureInfo.InvariantCulture) : "";
        TitleBox.ClearValue(Control.BorderBrushProperty);
        BpmBox.ClearValue(Control.BorderBrushProperty);

        try
        {
            var bytes = _main.Importer?.GetStagedJacket(an.Token);
            CoverBrush.ImageSource = bytes is { Length: > 0 } ? (ImageCache.Decode(bytes) ?? ImageCache.Default) : ImageCache.Default;
        }
        catch
        {
            CoverBrush.ImageSource = ImageCache.Default;
        }

        var warnings = (an.Warnings ?? new List<string>()).Where(w => !string.IsNullOrWhiteSpace(w)).ToList();
        if (warnings.Count > 0)
        {
            WarningsText.Text = string.Join("\n", warnings.Select(w => "• " + w));
            WarningsBorder.Visibility = Visibility.Visible;
        }
        else
        {
            WarningsBorder.Visibility = Visibility.Collapsed;
        }

        _usePackageAudio = an.HasAudio;
        _packageAudioName = an.AudioFile;

        // difficulty rows
        foreach (var c in an.Charts.Where(c => c.Included).OrderBy(c => c.DifficultyIndex))
        {
            var idx = c.DifficultyIndex;
            var diffName = string.IsNullOrWhiteSpace(c.Difficulty) ? (idx is >= 0 and < 5 ? Palette.DifficultyNames[idx] : "—") : c.Difficulty;
            var (bg, fg) = Palette.DifficultyColors(idx);

            var row = new Border
            {
                Background = Palette.B("#F8FCFF"),
                BorderBrush = Palette.B("#E7F3FA"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 7),
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var badge = new Border
            {
                Background = bg, CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock
                {
                    Text = diffName.ToUpperInvariant(), Foreground = fg, FontSize = 10.5, FontWeight = FontWeights.Bold,
                },
            };
            Grid.SetColumn(badge, 0);
            grid.Children.Add(badge);

            var info = new StackPanel { Margin = new Thickness(11, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = $"音符 {c.Notes}", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Palette.B("#2E4F62") });
            info.Children.Add(new TextBlock
            {
                Text = Path.GetFileName(c.SourceFile ?? ""), FontSize = 10.5, Foreground = Palette.Muted2,
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = c.SourceFile ?? "",
            });
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(new TextBlock { Text = "定数", FontSize = 11.5, Foreground = Palette.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
            var box = new TextBox
            {
                Text = c.Constant.HasValue ? c.Constant.Value.ToString("0.0", CultureInfo.InvariantCulture) : "",
                Style = (Style)FindResource("InputBox"),
                Width = 82,
                MinHeight = 0,
                Height = 36,
                Padding = new Thickness(10, 6, 10, 6),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                ToolTip = "1.0 – 15.9，例如 13.7；14+ 可填 14.5 或 14.7（按实际定数）",
            };
            AutomationProperties.SetAutomationId(box, $"chart-constant-{idx}");
            AutomationProperties.SetName(box, $"{diffName} 定数");
            box.TextChanged += (_, _) =>
            {
                box.ClearValue(Control.BorderBrushProperty);
                ClearCommitError();
                UpdateCommitHint();
            };
            right.Children.Add(box);
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);

            row.Child = grid;
            ChartsPanel.Children.Add(row);
            _chartRows.Add(new ChartRowUi { DifficultyIndex = idx, Difficulty = diffName, SourceFile = c.SourceFile ?? "", Notes = c.Notes, Box = box });
        }

        // audio defaults
        _audioUpdating = true;
        _suppressAudioSearch = true;
        AudioSearchBox.Text = "";
        _suppressAudioSearch = false;
        _audioUpdating = false;
        UpdateSelectedAudio();
        LoadAudio("");

        Step2Card.Visibility = Visibility.Visible;
        ApplyAudioModeUi();
        UpdateCommitHint();
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try { Step2Card.BringIntoView(); } catch { }
        }), DispatcherPriority.Background);
    }

    // ------------------------------------------------------------ audio picker
    private void AudioSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressAudioSearch || _audioUpdating) return;
        _audioTimer.Stop();
        _audioTimer.Start();
    }

    private void AudioSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _audioTimer.Stop();
            LoadAudio(AudioSearchBox.Text);
        }
    }

    private void AudioSearchBtn_Click(object sender, RoutedEventArgs e)
    {
        _audioTimer.Stop();
        LoadAudio(AudioSearchBox.Text);
    }

    private void LoadAudio(string? query)
    {
        if (_main?.Catalog is null)
        {
            AudioListBox.ItemsSource = null;
            AudioEmptyText.Visibility = Visibility.Visible;
            AudioStatusText.Text = "";
            return;
        }
        var q = (query ?? "").Trim();
        var limit = q.Length == 0 ? 12 : 20;
        var (items, total) = _main.Catalog.Search(q, limit);
        var songs = items.Where(s => s.AudioAvailable).ToList();
        _audioItems = songs.Select(s => new AudioItemVm
        {
            Song = s,
            Title = s.Title,
            Artist = string.IsNullOrWhiteSpace(s.Artist) ? "—" : s.Artist,
            Meta = $"{(string.IsNullOrWhiteSpace(s.AddVersionName) ? "—" : s.AddVersionName)} · {(string.IsNullOrWhiteSpace(s.GenreName) ? "—" : s.GenreName)}",
            Badge = "音源可用",
            BadgeBg = Palette.PrimarySoft,
            BadgeFg = Palette.PrimaryDeep,
        }).ToList();

        _audioUpdating = true;
        try
        {
            AudioListBox.ItemsSource = _audioItems;
            AudioListBox.SelectedItem = _audioSource is null ? null : _audioItems.FirstOrDefault(a => a.Song.Id == _audioSource.Id);
        }
        finally
        {
            _audioUpdating = false;
        }
        AudioEmptyText.Visibility = _audioItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AudioListBox.Visibility = _audioItems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        AudioStatusText.Text = q.Length == 0
            ? $"热门推荐 · 显示 {songs.Count} / {total} 首（{_main.Catalog.Songs.Count} 首曲库）"
            : (total == 0 ? $"没有找到与「{q}」匹配的曲目" : $"搜索「{q}」· 找到 {total} 首（显示 {songs.Count} 首）");
    }

    private void AudioListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_audioUpdating) return;
        if (AudioListBox.SelectedItem is AudioItemVm vm)
        {
            _audioSource = vm.Song;
            UpdateSelectedAudio();
            ClearCommitError();
            UpdateCommitHint();
        }
    }

    private void UpdateSelectedAudio()
    {
        if (_audioSource is null)
        {
            AudioSelectedBorder.Visibility = Visibility.Collapsed;
            AudioSelectedText.Text = "";
        }
        else
        {
            var s = _audioSource;
            AudioSelectedText.Text = $"已选音源：{s.Title} — {s.Artist}（{s.AddVersionName}）";
            AudioSelectedBorder.Visibility = Visibility.Visible;
        }
    }

    private void AudioClearBtn_Click(object sender, RoutedEventArgs e)
    {
        _audioSource = null;
        _audioUpdating = true;
        try { AudioListBox.SelectedItem = null; }
        finally { _audioUpdating = false; }
        UpdateSelectedAudio();
        UpdateCommitHint();
    }

    // ------------------------------------------------------------ package audio mode
    private void ApplyAudioModeUi()
    {
        var hasPkg = _analysis?.HasAudio == true;
        if (hasPkg && _usePackageAudio)
        {
            PackageAudioBorder.Visibility = Visibility.Visible;
            AudioPickArea.Visibility = Visibility.Collapsed;
            AudioHintBorder.Visibility = Visibility.Collapsed;
            AudioSectionTitle.Text = "音源 · 使用谱面包内音频";
            AudioSectionDesc.Text = "检测到包内音频，将自动转码为游戏 ACB/AWB 并写入 A002\\SoundData，无需再选择音源。";
            PackageAudioTitle.Text = $"使用谱面包内的音频：{_packageAudioName ?? "audio"}";
            PackageAudioText.Text = "导入时会自动转码为游戏 ACB/AWB 并写入 A002\\SoundData；如 maidata 填写了 &first，会自动裁剪音频开头以对齐谱面。也可改用游戏内歌曲音源。";
        }
        else if (hasPkg)
        {
            PackageAudioBorder.Visibility = Visibility.Collapsed;
            AudioPickArea.Visibility = Visibility.Visible;
            AudioSectionTitle.Text = "改用游戏内歌曲音源";
            AudioSectionDesc.Text = "已改用游戏内歌曲音源（包内音频将被忽略）。请搜索并选中一首歌作为音源：";
            AudioHintBorder.Visibility = Visibility.Visible;
            AudioHintText.Text = "已改用游戏内歌曲音源：包内音频不会被使用，将复用你选中的歌曲音频。";
        }
        else
        {
            PackageAudioBorder.Visibility = Visibility.Collapsed;
            AudioPickArea.Visibility = Visibility.Visible;
            AudioHintBorder.Visibility = Visibility.Collapsed;
            AudioSectionTitle.Text = "选择游戏内音源 *";
            AudioSectionDesc.Text = "谱面包内没有可用音频：自制谱将复用游戏内已有曲目的音频。请搜索并选中一首歌作为音源：";
        }
        UpdateCommitHint();
    }

    private void UseGameAudioBtn_Click(object sender, RoutedEventArgs e)
    {
        _usePackageAudio = false;
        ClearCommitError();
        ApplyAudioModeUi();
    }

    // ------------------------------------------------------------ validation / commit
    private void ClearCommitError()
    {
        CommitErrorBorder.Visibility = Visibility.Collapsed;
        CommitErrorText.Text = "";
    }

    private void SetCommitError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            ClearCommitError();
        }
        else
        {
            CommitErrorText.Text = message!;
            CommitErrorBorder.Visibility = Visibility.Visible;
        }
    }

    private sealed class ValidationResult
    {
        public List<string> Errors { get; } = new();
        public double? Bpm { get; set; }
        public List<(ChartRowUi Row, double Constant)> Charts { get; } = new();
    }

    private ValidationResult ValidateForm(bool mark)
    {
        var res = new ValidationResult();
        var title = TitleBox.Text.Trim();
        if (title.Length == 0)
        {
            res.Errors.Add("请填写曲目标题。");
            if (mark) { TitleBox.BorderBrush = Palette.Danger; TitleBox.Focus(); }
        }
        else
        {
            TitleBox.ClearValue(Control.BorderBrushProperty);
        }

        var bpmText = BpmBox.Text.Trim().Replace(',', '.');
        if (bpmText.Length > 0)
        {
            if (double.TryParse(bpmText, NumberStyles.Float, CultureInfo.InvariantCulture, out var bpm) && bpm >= 20 && bpm <= 1000)
            {
                res.Bpm = bpm;
                BpmBox.ClearValue(Control.BorderBrushProperty);
            }
            else
            {
                res.Errors.Add("BPM 需为 20–1000 的数字，或留空（默认 120）。");
                if (mark) { BpmBox.BorderBrush = Palette.Danger; BpmBox.Focus(); }
            }
        }
        else
        {
            BpmBox.ClearValue(Control.BorderBrushProperty);
        }

        foreach (var row in _chartRows)
        {
            var text = row.Box.Text.Trim().Replace(',', '.');
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var c) && c >= 1.0 && c <= 15.9)
            {
                res.Charts.Add((row, Math.Round(c, 1)));
                row.Box.ClearValue(Control.BorderBrushProperty);
            }
            else
            {
                res.Errors.Add($"请填写「{row.Difficulty}」的定数（1.0–15.9，例如 13.7）。");
                if (mark)
                {
                    row.Box.BorderBrush = Palette.Danger;
                    if (!row.Box.IsKeyboardFocused) row.Box.Focus();
                }
            }
        }

        if (_chartRows.Count == 0) res.Errors.Add("没有可导入的难度谱面。");
        if (!_usePackageAudio && _audioSource is null) res.Errors.Add("请选择一首游戏内歌曲作为音源。");
        return res;
    }

    private void UpdateCommitHint()
    {
        if (CommitHintText is null) return;
        if (!GameReady)
        {
            CommitHintText.Text = "未检测到游戏数据，请先设置游戏路径。";
            return;
        }
        var v = ValidateForm(mark: false);
        if (v.Errors.Count == 0)
            CommitHintText.Text = _usePackageAudio
                ? "校验通过：将把谱面写入 A002，并把包内音频转码后写入 A002\\SoundData（不覆盖官谱）。"
                : "校验通过：将写入 A002（不覆盖官谱），导入后可在下方移除。";
        else
            CommitHintText.Text = "提交前还需完善：" + string.Join("；", v.Errors);
    }

    private async void CommitBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !EnsureGame()) return;
        if (_analysis is null || string.IsNullOrEmpty(_token))
        {
            SetCommitError("谱面包尚未解析成功，请重新选择谱面。");
            return;
        }
        ChartErrorBorder.Visibility = Visibility.Collapsed;
        var v = ValidateForm(mark: true);
        if (v.Errors.Count > 0)
        {
            SetCommitError(string.Join("\n", v.Errors));
            ChartErrorText.Text = string.Join("\n", v.Errors.Where(x => x.Contains("定数") || x.Contains("难度")));
            ChartErrorBorder.Visibility = ChartErrorText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateCommitHint();
            return;
        }

        var title = TitleBox.Text.Trim();
        var artist = ArtistBox.Text.Trim();
        var designer = DesignerBox.Text.Trim();
        if (designer.Length == 0) designer = title;
        var options = new ImportCommitOptions
        {
            Title = title,
            Artist = artist,
            Designer = designer,
            Bpm = v.Bpm,
            GenreId = 105,
            AudioSourceId = _usePackageAudio ? null : _audioSource!.Id,
            UsePackageAudio = _usePackageAudio,
            Charts = v.Charts.OrderBy(c => c.Row.DifficultyIndex).Select(c => new ImportChartOption
            {
                SourceFile = c.Row.SourceFile,
                DifficultyIndex = c.Row.DifficultyIndex,
                Constant = c.Constant,
                Designer = designer,
            }).ToList(),
        };

        _busy = true;
        CommitBtn.IsEnabled = false;
        CommitBtn.Content = "正在导入…";
        ClearCommitError();
        try
        {
            var token = _token;
            var result = await Task.Run(() => _main.Importer!.Commit(token, options));
            ShowSuccess(result);
            await RefreshCustomAsync();
            _main.UpdateSidebar();
        }
        catch (ImportException ex)
        {
            SetCommitError(ex.Message);
        }
        catch (Exception ex)
        {
            SetCommitError("导入失败：" + ex.Message);
        }
        finally
        {
            _busy = false;
            CommitBtn.IsEnabled = true;
            CommitBtn.Content = "导入到游戏";
        }
    }

    private void ShowSuccess(ImportCommitResult r)
    {
        _analysis = null;
        _token = null;
        _audioSource = null;
        Step2Card.Visibility = Visibility.Collapsed;
        SuccessCard.Visibility = Visibility.Visible;
        SuccessSubText.Text = $"《{r.Title}》已写入 A002，新的曲目编号如下。";
        SuccessIdText.Text = $"#{r.MusicId}";
        SuccessChartsText.Text = string.Join("   ·   ", (r.Charts ?? new List<ImportedChartSummary>()).Select(c => $"{c.Difficulty} {c.Constant.ToString("0.0", CultureInfo.InvariantCulture)}（{c.Notes} 音符）"));
        SuccessAudioText.Text = r.UsePackageAudio
            ? $"音频：{r.AudioSourceTitle ?? "包内音频"}（导入时已转码为游戏 ACB/AWB 并写入 A002\\SoundData）"
            : $"音源：{r.AudioSourceTitle ?? "—"}（复用游戏内已有音频，不复制音频文件）";
        foreach (var row in _chartRows) row.Box.ClearValue(Control.BorderBrushProperty);
        _chartRows.Clear();
        ChartsPanel.Children.Clear();
        _main.ShowToast($"导入成功：{r.Title} → #{r.MusicId}（重启游戏后生效）");
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try { SuccessCard.BringIntoView(); } catch { }
        }), DispatcherPriority.Background);
    }

    private void ContinueImportBtn_Click(object sender, RoutedEventArgs e)
    {
        ResetFlow();
        Scroll.ScrollToTop();
    }

    private void ViewCustomBtn_Click(object sender, RoutedEventArgs e)
    {
        try { CustomSection.BringIntoView(); } catch { }
    }

    private void ResetFlow_Click(object sender, RoutedEventArgs e)
    {
        ResetFlow();
        Scroll.ScrollToTop();
    }

    private void ResetFlow()
    {
        _analysis = null;
        _token = null;
        _audioSource = null;
        _usePackageAudio = false;
        _packageAudioName = null;
        PackageAudioBorder.Visibility = Visibility.Collapsed;
        AudioPickArea.Visibility = Visibility.Visible;
        AudioHintBorder.Visibility = Visibility.Collapsed;
        AudioSectionTitle.Text = "选择游戏内音源 *";
        AudioSectionDesc.Text = "谱面包内没有可用音频：自制谱将复用游戏内已有曲目的音频。请搜索并选中一首歌作为音源：";
        _chartRows.Clear();
        ChartsPanel.Children.Clear();
        Step2Card.Visibility = Visibility.Collapsed;
        SuccessCard.Visibility = Visibility.Collapsed;
        CommitErrorBorder.Visibility = Visibility.Collapsed;
        ChartErrorBorder.Visibility = Visibility.Collapsed;
        AudioSelectedBorder.Visibility = Visibility.Collapsed;
        _audioTimer.Stop();
        _audioUpdating = true;
        try
        {
            AudioListBox.ItemsSource = null;
            AudioSearchBox.Text = "";
        }
        finally
        {
            _audioUpdating = false;
        }
        UpdateCommitHint();
    }

    // ------------------------------------------------------------ custom list
    private async Task RefreshCustomAsync()
    {
        if (_main is null || _main.Importer is null)
        {
            CustomList.ItemsSource = null;
            return;
        }
        try
        {
            var items = await Task.Run(() => _main.Importer.ListCustom());
            var vms = items.Select(i => VmFactory.Custom(i, _main.Jackets)).ToList();
            CustomList.ItemsSource = vms;
            CustomCountText.Text = $"{vms.Count} 首";
            CustomErrorBorder.Visibility = Visibility.Collapsed;
            if (GameReady)
            {
                CustomEmptyCard.Visibility = vms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                CustomList.Visibility = vms.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            CustomErrorText.Text = "读取已导入列表失败：" + ex.Message;
            CustomErrorBorder.Visibility = Visibility.Visible;
        }
    }

    private async void CustomRefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        CustomRefreshBtn.IsEnabled = false;
        await RefreshCustomAsync();
        CustomRefreshBtn.IsEnabled = true;
    }

    private async void CustomRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (sender is not Button btn || btn.Tag is not CustomItemVm vm) return;
        if (!EnsureGame()) return;
        var ok = await _main.ConfirmAsync(
            $"移除自制谱 #{vm.MusicId}？",
            $"将删除 A002 中本工具导入的《{vm.Title}》相关文件，不影响官谱。移除后请重启游戏。\n只会删除本工具登记在清单中、位于 A002 下的文件，不会改动任何官方数据或其他自制谱。",
            "确认移除", true);
        if (!ok) return;
        _busy = true;
        try
        {
            await Task.Run(() => _main.Importer!.RemoveCustom(vm.MusicId));
            ImageCache.Clear();
            _main.UpdateSidebar();
            _main.ShowToast($"已移除自制谱 #{vm.MusicId}");
            await RefreshCustomAsync();
        }
        catch (Exception ex)
        {
            _main.ShowToast("移除失败：" + ex.Message, error: true);
        }
        finally
        {
            _busy = false;
        }
    }
}
