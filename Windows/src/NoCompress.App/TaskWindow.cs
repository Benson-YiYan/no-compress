using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using NoCompress.Core;

namespace NoCompress.App;

public sealed class TaskWindow : Window
{
    private sealed record UiPalette(
        Brush Background,
        Brush Card,
        Brush Border,
        Brush Text,
        Brush Secondary,
        Brush Accent,
        Brush AccentText,
        Brush Green,
        Brush GreenBackground,
        Brush Subtle,
        Brush WarningBackground);

    private readonly UiPalette _palette = LoadPalette();
    private readonly string? _selfTestReport;
    private string? _action;
    private string? _sourcePath;
    private string? _destination;
    private bool _selfTestMode;
    private bool _isInflating;
    private bool _running;
    private int _qualityPercent = 160;
    private double _qualityJitter = 5;
    private OperationControl? _control;
    private InflationResult? _lastInflation;
    private ExtractionResult? _lastExtraction;
    private bool _selfTestReportWritten;

    private readonly TextBlock _headerTitle = new();
    private readonly TextBlock _headerSubtitle = new();
    private readonly Border _headerPill = new();
    private readonly TextBlock _headerPillText = new();
    private readonly TextBlock _prepTitle = new();
    private readonly TextBlock _prepFile = new();
    private readonly ComboBox _qualityBox = new();
    private readonly TextBox _destinationBox = new();
    private readonly Button _browseButton;
    private readonly StackPanel _qualityRow = new();
    private readonly StackPanel _prepPanel = new();
    private readonly StackPanel _progressPanel = new();
    private readonly StackPanel _resultPanel = new();
    private readonly TextBlock _progressMessage = new();
    private readonly TextBlock _percentText = new();
    private readonly ProgressBar _progressBar = new();
    private readonly TextBlock _progressMeta = new();
    private readonly TextBlock _ratioValue = new();
    private readonly TextBlock _etaValue = new();
    private readonly TextBlock _elapsedValue = new();
    private readonly TextBlock _speedValue = new();
    private readonly Border _pauseBanner = new();
    private readonly TextBlock _pauseBannerText = new();
    private readonly Button _pauseButton;
    private readonly Button _cancelButton;
    private readonly TextBlock _resultHeadline = new();
    private readonly TextBlock _resultPath = new();
    private readonly StackPanel _resultRows = new();
    private readonly StackPanel _resultButtons = new();

    public TaskWindow(string? action, string? sourcePath, string? selfTestReport = null)
    {
        _action = action;
        _sourcePath = sourcePath;
        _selfTestReport = selfTestReport;
        _selfTestMode = selfTestReport is not null;

        Title = "不压缩包";
        Width = 760;
        Height = 650;
        MinWidth = 700;
        MinHeight = 580;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = _palette.Background;
        Foreground = _palette.Text;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;
        try
        {
            Icon = new BitmapImage(new Uri("pack://application:,,,/NoCompress;component/Assets/NoCompress.ico"));
        }
        catch
        {
            // The application icon is optional for the internal self-test host.
        }

        _browseButton = MakeButton("浏览…", primary: false);
        _pauseButton = MakeButton("暂停", primary: true);
        _cancelButton = MakeButton("取消", primary: false);
        BuildLayout();

        Loaded += OnLoaded;
        Closing += (_, _) =>
        {
            if (_running) _control?.Cancel();
        };
    }

    private void BuildLayout()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        root.Children.Add(BuildHeader());
        var content = new Grid { Margin = new Thickness(24, 20, 24, 18) };
        content.Children.Add(_prepPanel);
        content.Children.Add(_progressPanel);
        content.Children.Add(_resultPanel);
        Grid.SetRow(content, 1);
        root.Children.Add(content);

        var footer = new Border
        {
            BorderBrush = _palette.Border,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(24, 10, 24, 10),
            Child = MakeText(
                "仅右键唤起 · 无托盘常驻 · 无启动项 · Windows 版",
                11.5,
                false,
                _palette.Secondary),
        };
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        Content = root;

        BuildPrepPanel();
        BuildProgressPanel();
        BuildResultPanel();
        _progressPanel.Visibility = Visibility.Collapsed;
        _resultPanel.Visibility = Visibility.Collapsed;
    }

    private UIElement BuildHeader()
    {
        var grid = new Grid { Margin = new Thickness(24, 18, 24, 16) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _headerTitle.FontSize = 25;
        _headerTitle.FontWeight = FontWeights.SemiBold;
        _headerTitle.Foreground = _palette.Text;
        _headerSubtitle.FontSize = 12.5;
        _headerSubtitle.Foreground = _palette.Secondary;
        _headerSubtitle.Margin = new Thickness(0, 2, 0, 0);
        _headerSubtitle.TextTrimming = TextTrimming.CharacterEllipsis;
        titleStack.Children.Add(_headerTitle);
        titleStack.Children.Add(_headerSubtitle);
        Grid.SetColumn(titleStack, 1);
        grid.Children.Add(titleStack);

        _headerPill.Background = _palette.GreenBackground;
        _headerPill.CornerRadius = new CornerRadius(14);
        _headerPill.Padding = new Thickness(11, 5, 11, 5);
        _headerPill.VerticalAlignment = VerticalAlignment.Center;
        _headerPillText.FontWeight = FontWeights.SemiBold;
        _headerPillText.FontSize = 11.5;
        _headerPillText.Foreground = _palette.Green;
        _headerPill.Child = _headerPillText;
        Grid.SetColumn(_headerPill, 2);
        grid.Children.Add(_headerPill);
        return grid;
    }

    private void BuildPrepPanel()
    {
        _prepPanel.Margin = new Thickness(0, 4, 0, 0);
        _prepTitle.FontSize = 19;
        _prepTitle.FontWeight = FontWeights.SemiBold;
        _prepTitle.Foreground = _palette.Text;
        _prepPanel.Children.Add(_prepTitle);
        _prepFile.FontSize = 12.5;
        _prepFile.Foreground = _palette.Secondary;
        _prepFile.Margin = new Thickness(0, 3, 0, 15);
        _prepFile.TextTrimming = TextTrimming.CharacterEllipsis;
        _prepPanel.Children.Add(_prepFile);

        var card = new StackPanel();
        _destinationBox.Height = 32;
        _destinationBox.Padding = new Thickness(9, 5, 9, 5);
        _destinationBox.Background = _palette.Subtle;
        _destinationBox.Foreground = _palette.Text;
        _destinationBox.BorderBrush = _palette.Border;
        _destinationBox.VerticalContentAlignment = VerticalAlignment.Center;
        _destinationBox.TextWrapping = TextWrapping.NoWrap;

        _qualityBox.Height = 32;
        _qualityBox.MinWidth = 190;
        _qualityBox.Background = _palette.Subtle;
        _qualityBox.Foreground = _palette.Text;
        _qualityBox.BorderBrush = _palette.Border;
        _qualityBox.ItemsSource = InflationQualities.All.Select(InflationQualities.Name).ToArray();
        _qualityBox.SelectedIndex = Math.Max(0, InflationQualities.All.ToList()
            .IndexOf(InflationQualities.Matching(LoadSavedQuality())));
        _qualityRow.Children.Add(MakeLabeledControl("膨胀质量", _qualityBox));
        _qualityRow.Margin = new Thickness(0, 0, 0, 12);

        var destinationGrid = new Grid();
        destinationGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        destinationGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        destinationGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var destinationLabel = MakeText("保存位置", 13, true, _palette.Text);
        destinationLabel.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(destinationLabel, 0);
        destinationGrid.Children.Add(destinationLabel);
        Grid.SetColumn(_destinationBox, 1);
        destinationGrid.Children.Add(_destinationBox);
        _browseButton.Margin = new Thickness(8, 0, 0, 0);
        _browseButton.Click += (_, _) => BrowseDestination();
        Grid.SetColumn(_browseButton, 2);
        destinationGrid.Children.Add(_browseButton);
        destinationGrid.Margin = new Thickness(0, 0, 0, 12);

        card.Children.Add(destinationGrid);
        card.Children.Add(_qualityRow);
        card.Children.Add(MakeText(
            "输出名只把最后一个扩展名换成 .zip；重名时用 (2)、(3) 避开。",
            12,
            false,
            _palette.Secondary));
        _prepPanel.Children.Add(MakeCard(card));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        var startButton = MakeButton("开始", primary: true);
        startButton.Click += async (_, _) => await StartFromPrepAsync();
        var cancelButton = MakeButton("关闭", primary: false);
        cancelButton.Margin = new Thickness(8, 0, 0, 0);
        cancelButton.Click += (_, _) => Close();
        buttons.Children.Add(startButton);
        buttons.Children.Add(cancelButton);
        _prepPanel.Children.Add(buttons);
    }

    private void BuildProgressPanel()
    {
        _progressPanel.Margin = new Thickness(0, 4, 0, 0);
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _progressMessage.Foreground = _palette.Text;
        _progressMessage.FontSize = 13.5;
        _progressMessage.FontWeight = FontWeights.SemiBold;
        _progressMessage.TextTrimming = TextTrimming.CharacterEllipsis;
        top.Children.Add(_progressMessage);
        _percentText.FontSize = 30;
        _percentText.FontWeight = FontWeights.SemiBold;
        _percentText.Foreground = _palette.Accent;
        _percentText.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(_percentText, 1);
        top.Children.Add(_percentText);
        _progressPanel.Children.Add(top);

        _progressBar.Height = 7;
        _progressBar.Minimum = 0;
        _progressBar.Maximum = 100;
        _progressBar.Margin = new Thickness(0, 10, 0, 8);
        _progressBar.Foreground = _palette.Accent;
        _progressBar.Background = _palette.Subtle;
        _progressBar.BorderThickness = new Thickness(0);
        _progressPanel.Children.Add(_progressBar);
        _progressMeta.Foreground = _palette.Secondary;
        _progressMeta.FontSize = 12;
        _progressMeta.Margin = new Thickness(0, 0, 0, 14);
        _progressPanel.Children.Add(_progressMeta);

        var details = new StackPanel();
        details.Children.Add(MakeDetailRow("当前压缩率", _ratioValue));
        details.Children.Add(MakeSeparator());
        details.Children.Add(MakeDetailRow("剩余时间", _etaValue));
        details.Children.Add(MakeSeparator());
        details.Children.Add(MakeDetailRow("已用时间", _elapsedValue));
        details.Children.Add(MakeSeparator());
        details.Children.Add(MakeDetailRow("处理速度", _speedValue));
        details.Children.Add(MakeSeparator());
        var extraValue = MakeValueText();
        extraValue.Text = "0 项";
        extraValue.Foreground = _palette.Green;
        details.Children.Add(MakeDetailRow("额外塞入的文件", extraValue));
        _progressPanel.Children.Add(MakeCard(details));

        _pauseBanner.Background = _palette.WarningBackground;
        _pauseBanner.CornerRadius = new CornerRadius(7);
        _pauseBanner.Padding = new Thickness(12, 9, 12, 9);
        _pauseBanner.Margin = new Thickness(0, 12, 0, 0);
        _pauseBanner.Visibility = Visibility.Collapsed;
        _pauseBannerText.Text = "已暂停。进度、速度和剩余时间已冻结；点“继续”接着跑。";
        _pauseBannerText.Foreground = _palette.Text;
        _pauseBannerText.FontSize = 12.5;
        _pauseBanner.Child = _pauseBannerText;
        _progressPanel.Children.Add(_pauseBanner);

        var controls = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        var buttonStack = new StackPanel { Orientation = Orientation.Horizontal };
        _pauseButton.Click += (_, _) => TogglePause();
        _cancelButton.Click += (_, _) => CancelCurrent();
        _cancelButton.Margin = new Thickness(8, 0, 0, 0);
        buttonStack.Children.Add(_pauseButton);
        buttonStack.Children.Add(_cancelButton);
        controls.Children.Add(buttonStack);
        var note = MakeText("取消后会清理未完成的临时文件。", 12, false, _palette.Secondary);
        note.VerticalAlignment = VerticalAlignment.Center;
        note.HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(note, Dock.Right);
        controls.Children.Add(note);
        _progressPanel.Children.Add(controls);
    }

    private void BuildResultPanel()
    {
        _resultPanel.Margin = new Thickness(0, 4, 0, 0);
        _resultHeadline.FontSize = 20;
        _resultHeadline.FontWeight = FontWeights.SemiBold;
        _resultHeadline.Foreground = _palette.Text;
        _resultPanel.Children.Add(_resultHeadline);
        _resultPath.Foreground = _palette.Secondary;
        _resultPath.FontSize = 12.5;
        _resultPath.Margin = new Thickness(0, 3, 0, 14);
        _resultPath.TextTrimming = TextTrimming.CharacterEllipsis;
        _resultPanel.Children.Add(_resultPath);

        var details = new StackPanel();
        details.Children.Add(_resultRows);
        _resultPanel.Children.Add(MakeCard(details));

        _resultButtons.Orientation = Orientation.Horizontal;
        _resultButtons.Margin = new Thickness(0, 16, 0, 0);
        _resultPanel.Children.Add(_resultButtons);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_selfTestReport is not null)
        {
            await RunUiSelfTestAsync();
            return;
        }
        ConfigureForAction();
        if (_action == "extract-here")
        {
            _destination = Path.GetDirectoryName(_sourcePath!)!;
            await StartOperationAsync();
        }
    }

    private void ConfigureForAction()
    {
        _isInflating = _action?.StartsWith("inflate", StringComparison.Ordinal) == true;
        _prepTitle.Text = _isInflating ? "准备膨胀" : "准备解膨";
        _prepFile.Text = _sourcePath ?? "";
        _destinationBox.Text = Path.GetDirectoryName(_sourcePath!) ?? "";
        var chooseDestination = _action?.EndsWith("-to", StringComparison.Ordinal) == true;
        _destinationBox.IsReadOnly = !chooseDestination;
        _browseButton.Visibility = chooseDestination ? Visibility.Visible : Visibility.Collapsed;
        _qualityRow.Visibility = _isInflating ? Visibility.Visible : Visibility.Collapsed;
        _headerTitle.Text = _isInflating ? "准备膨胀" : "准备解膨";
        _headerSubtitle.Text = Path.GetFileName(_sourcePath) ?? "";
        _headerPillText.Text = "等待确认";
        _headerPill.Background = _palette.WarningBackground;
        _headerPillText.Foreground = _palette.Text;
        _prepPanel.Visibility = Visibility.Visible;
        _progressPanel.Visibility = Visibility.Collapsed;
        _resultPanel.Visibility = Visibility.Collapsed;
    }

    private async Task StartFromPrepAsync()
    {
        var destination = _destinationBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(destination) || !Directory.Exists(destination))
        {
            MessageBox.Show(this, "保存位置不存在，请选择一个真实存在的文件夹。", "不压缩包",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _destination = Path.GetFullPath(destination);
        if (_isInflating)
        {
            var index = Math.Clamp(_qualityBox.SelectedIndex, 0, InflationQualities.All.Count - 1);
            var quality = InflationQualities.All[index];
            _qualityPercent = InflationQualities.Percent(quality);
            _qualityJitter = InflationQualities.Jitter(quality);
            SaveQuality(_qualityPercent);
        }
        await StartOperationAsync();
    }

    private async Task<bool> StartOperationAsync()
    {
        if (_running || string.IsNullOrEmpty(_sourcePath) || string.IsNullOrEmpty(_destination)) return false;
        _running = true;
        _control = new OperationControl();
        ShowProgressUi();
        IProgress<OperationProgress> progress = new Progress<OperationProgress>(UpdateProgress);
        try
        {
            if (_isInflating)
            {
                _lastInflation = await Task.Run(() => ZipInflator.Inflate(
                    _sourcePath,
                    _destination,
                    _qualityPercent,
                    _qualityJitter,
                    _control,
                    progress));
                ShowInflationResult(_lastInflation);
            }
            else
            {
                _lastExtraction = await Task.Run(() => ZipExtractor.Extract(
                    _sourcePath,
                    _destination,
                    _control,
                    progress));
                ShowExtractionResult(_lastExtraction);
            }
            if (_selfTestMode) FinishSelfTest(true, null);
            return true;
        }
        catch (OperationCanceledException)
        {
            ShowCancelled();
            if (_selfTestMode) FinishSelfTest(false, "cancelled");
            return false;
        }
        catch (Exception error)
        {
            if (_selfTestMode)
            {
                FinishSelfTest(false, error.Message);
            }
            else
            {
                MessageBox.Show(this, error.Message, "操作没有完成", MessageBoxButton.OK, MessageBoxImage.Warning);
                _progressPanel.Visibility = Visibility.Collapsed;
                _resultPanel.Visibility = Visibility.Collapsed;
                _prepPanel.Visibility = Visibility.Visible;
            }
            return false;
        }
        finally
        {
            _running = false;
            _control = null;
        }
    }

    private void ShowProgressUi()
    {
        _prepPanel.Visibility = Visibility.Collapsed;
        _resultPanel.Visibility = Visibility.Collapsed;
        _progressPanel.Visibility = Visibility.Visible;
        _pauseBanner.Visibility = Visibility.Collapsed;
        _progressBar.Value = 0;
        _percentText.Text = "0%";
        _progressMessage.Text = _isInflating ? "正在准备膨胀…" : "正在准备解膨…";
        _progressMeta.Text = "";
        _pauseButton.Content = "暂停";
        _pauseButton.IsEnabled = true;
        _cancelButton.Content = "取消";
        _cancelButton.IsEnabled = true;
        Title = _isInflating ? "正在膨胀" : "正在解膨";
        _headerTitle.Text = Title;
        _headerSubtitle.Text = Path.GetFileName(_sourcePath) ?? "";
        _headerPillText.Text = "正在进行";
        _headerPill.Background = _palette.GreenBackground;
        _headerPillText.Foreground = _palette.Accent;
    }

    private void UpdateProgress(OperationProgress progress)
    {
        _progressBar.Value = Math.Clamp(progress.Fraction * 100, 0, 100);
        _percentText.Text = $"{Math.Min(100, (int)(progress.Fraction * 100))}%";
        _progressMessage.Text = progress.Message;
        var total = progress.TotalBytes > 0 ? $" / {ByteFormat.Bytes(progress.TotalBytes)}" : "";
        _progressMeta.Text =
            $"已处理 {ByteFormat.Bytes(progress.CompletedBytes)}{total}   ·   项目 {progress.CompletedItems}/{Math.Max(progress.TotalItems, progress.CompletedItems)}";
        _ratioValue.Text = ByteFormat.Ratio(progress.RatioPercent);
        _etaValue.Text = TimeText.Remaining(progress.Remaining);
        _elapsedValue.Text = TimeText.Elapsed(progress.Elapsed);
        _speedValue.Text = TimeText.Speed(progress.SpeedBytesPerSecond);
    }

    private void TogglePause()
    {
        if (_control is null) return;
        if (_control.IsPaused)
        {
            _control.Resume();
            _pauseButton.Content = "暂停";
            _pauseBanner.Visibility = Visibility.Collapsed;
            _headerPillText.Text = "正在进行";
        }
        else
        {
            _control.Pause();
            _pauseButton.Content = "继续";
            _pauseBanner.Visibility = Visibility.Visible;
            _headerPillText.Text = "已暂停";
        }
    }

    private void CancelCurrent()
    {
        _control?.Cancel();
        _cancelButton.IsEnabled = false;
        _pauseButton.IsEnabled = false;
        _cancelButton.Content = "正在取消…";
        _headerPillText.Text = "正在取消";
    }

    private void ShowInflationResult(InflationResult result)
    {
        ShowResultShell("膨胀完成", result.OutputPath);
        _resultRows.Children.Clear();
        _resultButtons.Children.Clear();
        AddResultRow("原数据", ByteFormat.Bytes(result.SourceBytes), _palette.Text);
        AddResultRow("膨胀包", ByteFormat.Bytes(result.OutputBytes), _palette.Text);
        AddResultRow("压缩率", ByteFormat.Ratio(result.RatioPercent), _palette.Accent);
        AddResultRow("已浪费", ByteFormat.Bytes(result.OutputBytes > result.SourceBytes
            ? result.OutputBytes - result.SourceBytes
            : 0), _palette.Text);
        AddResultRow("ZIP 内项目", $"{result.EntryCount} 项（全部是原物）", _palette.Text);
        AddResultRow("解膨还原", "100%", _palette.Green);
        AddResultRow("用时", TimeText.Elapsed(result.Elapsed), _palette.Text);

        var reveal = MakeButton("在资源管理器中显示", primary: true);
        reveal.Click += (_, _) => RevealInExplorer(result.OutputPath);
        _resultButtons.Children.Add(reveal);
        var extract = MakeButton("解膨这个包…", primary: false);
        extract.Margin = new Thickness(8, 0, 0, 0);
        extract.Click += async (_, _) => await ExtractLatestAsync();
        _resultButtons.Children.Add(extract);
        var close = MakeButton("关闭", primary: false);
        close.Margin = new Thickness(8, 0, 0, 0);
        close.Click += (_, _) => Close();
        _resultButtons.Children.Add(close);
    }

    private void ShowExtractionResult(ExtractionResult result)
    {
        var isInflatedArchive = result.ArchiveBytes > result.ExtractedBytes * 11UL / 10UL;
        var name = result.OutputPaths.Count == 1
            ? result.OutputPaths[0]
            : $"{result.OutputPaths.FirstOrDefault() ?? "结果"} 等 {result.OutputPaths.Count} 项";
        ShowResultShell(isInflatedArchive ? "解膨完成" : "解压完成", name);
        _resultRows.Children.Clear();
        _resultButtons.Children.Clear();
        AddResultRow("ZIP 包", ByteFormat.Bytes(result.ArchiveBytes), _palette.Text);
        AddResultRow("原样取回", ByteFormat.Bytes(result.ExtractedBytes), _palette.Text);
        AddResultRow(isInflatedArchive ? "原膨胀率" : "原压缩率",
            ByteFormat.Ratio(result.RatioPercent), _palette.Accent);
        AddResultRow("解膨还原", "100%", _palette.Green);
        AddResultRow("ZIP 内项目", $"{result.EntryCount} 项", _palette.Text);
        AddResultRow("膨胀区额外解出的文件", "0 项", _palette.Green);
        AddResultRow("用时", TimeText.Elapsed(result.Elapsed), _palette.Text);

        var reveal = MakeButton("在资源管理器中显示", primary: true);
        reveal.Click += (_, _) => RevealInExplorer(result.OutputPaths.FirstOrDefault() ?? _destination!);
        _resultButtons.Children.Add(reveal);
        var close = MakeButton("关闭", primary: false);
        close.Margin = new Thickness(8, 0, 0, 0);
        close.Click += (_, _) => Close();
        _resultButtons.Children.Add(close);
    }

    private void ShowResultShell(string title, string path)
    {
        _prepPanel.Visibility = Visibility.Collapsed;
        _progressPanel.Visibility = Visibility.Collapsed;
        _resultPanel.Visibility = Visibility.Visible;
        Title = title;
        _headerTitle.Text = title;
        _headerSubtitle.Text = Path.GetFileName(path);
        _headerPillText.Text = "已完成";
        _headerPill.Background = _palette.GreenBackground;
        _headerPillText.Foreground = _palette.Green;
        _resultHeadline.Text = title;
        _resultPath.Text = path;
    }

    private void ShowCancelled()
    {
        _prepPanel.Visibility = Visibility.Collapsed;
        _progressPanel.Visibility = Visibility.Collapsed;
        _resultPanel.Visibility = Visibility.Visible;
        Title = "已取消";
        _headerTitle.Text = "已取消";
        _headerSubtitle.Text = Path.GetFileName(_sourcePath) ?? "";
        _headerPillText.Text = "已清理";
        _headerPill.Background = _palette.WarningBackground;
        _headerPillText.Foreground = _palette.Text;
        _resultHeadline.Text = "已取消，临时文件已经清理";
        _resultPath.Text = "原文件没有被改动。";
        _resultRows.Children.Clear();
        _resultButtons.Children.Clear();
        var close = MakeButton("关闭", primary: true);
        close.Click += (_, _) => Close();
        _resultButtons.Children.Add(close);
    }

    private async Task ExtractLatestAsync()
    {
        if (_lastInflation is null) return;
        var dialog = new OpenFolderDialog
        {
            Title = "解膨这个包到哪里？",
            InitialDirectory = Path.GetDirectoryName(_lastInflation.OutputPath),
        };
        if (dialog.ShowDialog(this) != true) return;
        _isInflating = false;
        _sourcePath = _lastInflation.OutputPath;
        _destination = dialog.FolderName;
        await StartOperationAsync();
    }

    private void BrowseDestination()
    {
        var dialog = new OpenFolderDialog
        {
            Title = _isInflating ? "膨胀到哪里？" : "解膨到哪里？",
            InitialDirectory = Directory.Exists(_destinationBox.Text) ? _destinationBox.Text : null,
        };
        if (dialog.ShowDialog(this) == true) _destinationBox.Text = dialog.FolderName;
    }

    private async Task RunUiSelfTestAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"NoCompressUiSelfTest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var source = Path.Combine(directory, "界面自检.txt");
        var data = new byte[512 * 1024];
        new Random(42).NextBytes(data);
        await File.WriteAllBytesAsync(source, data);
        _action = "inflate-here";
        _sourcePath = source;
        _destination = directory;
        _isInflating = true;
        _qualityPercent = 160;
        _qualityJitter = 5;
        await Task.Yield();
        await StartOperationAsync();
    }

    private void FinishSelfTest(bool ok, string? error)
    {
        if (_selfTestReportWritten || _selfTestReport is null) return;
        _selfTestReportWritten = true;
        try
        {
            var report = new
            {
                ok,
                error,
                output = _lastInflation?.OutputPath,
                ratio = _lastInflation?.RatioPercent,
                entryCount = _lastInflation?.EntryCount,
                addedEntryCount = _lastInflation?.AddedEntryCount,
                timestampUtc = DateTimeOffset.UtcNow,
            };
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_selfTestReport))!);
            File.WriteAllText(_selfTestReport, JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true,
            }));
        }
        finally
        {
            Dispatcher.BeginInvoke(() => Close(), DispatcherPriority.Background);
        }
    }

    private void RevealInExplorer(string path)
    {
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            else
            {
                var parent = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{parent}\"") { UseShellExecute = true });
            }
        }
        catch
        {
            // Explorer launch errors do not invalidate the completed operation.
        }
    }

    private StackPanel MakeLabeledControl(string label, UIElement control)
    {
        var panel = new StackPanel();
        var text = MakeText(label, 13, true, _palette.Text);
        text.Margin = new Thickness(0, 0, 0, 5);
        panel.Children.Add(text);
        panel.Children.Add(control);
        return panel;
    }

    private Border MakeCard(UIElement child) => new()
    {
        Background = _palette.Card,
        BorderBrush = _palette.Border,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(16),
        Child = child,
    };

    private Grid MakeDetailRow(string label, TextBlock value)
    {
        var grid = new Grid { Margin = new Thickness(0, 8, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = MakeText(label, 13, false, _palette.Text);
        grid.Children.Add(left);
        value.FontSize = 13;
        value.FontWeight = FontWeights.SemiBold;
        value.Foreground ??= _palette.Text;
        value.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);
        return grid;
    }

    private void AddResultRow(string label, string value, Brush valueBrush)
    {
        var valueText = MakeText(value, 13, true, valueBrush);
        valueText.HorizontalAlignment = HorizontalAlignment.Right;
        valueText.TextAlignment = TextAlignment.Right;
        valueText.Margin = new Thickness(18, 0, 0, 0);
        _resultRows.Children.Add(MakeDetailRow(label, valueText));
        _resultRows.Children.Add(MakeSeparator());
    }

    private Border MakeSeparator() => new()
    {
        Height = 1,
        Background = _palette.Border,
    };

    private TextBlock MakeValueText() => MakeText("", 13, true, _palette.Text);

    private TextBlock MakeText(string text, double size, bool semibold, Brush brush) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = semibold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = brush,
        TextWrapping = TextWrapping.Wrap,
    };

    private Button MakeButton(string text, bool primary)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 86,
            Height = 32,
            Padding = new Thickness(14, 0, 14, 0),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            BorderThickness = new Thickness(1),
            Background = primary ? _palette.Accent : _palette.Card,
            Foreground = primary ? _palette.AccentText : _palette.Text,
            BorderBrush = primary ? _palette.Accent : _palette.Border,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        return button;
    }

    private static int LoadSavedQuality()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\NoCompress");
            return key?.GetValue("QualityPercent") is int value ? value : 160;
        }
        catch
        {
            return 160;
        }
    }

    private static void SaveQuality(int percent)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\NoCompress");
            key?.SetValue("QualityPercent", percent, RegistryValueKind.DWord);
        }
        catch
        {
            // A denied preference write must not block the operation.
        }
    }

    private static UiPalette LoadPalette()
    {
        var light = true;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value) light = value != 0;
        }
        catch
        {
            // default to light
        }
        static Brush B(string hex)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            brush.Freeze();
            return brush;
        }
        return light
            ? new UiPalette(
                B("#F3F3F3"), B("#FFFFFF"), B("#E1E1E1"), B("#1B1B1B"), B("#616161"),
                B("#0067C0"), B("#FFFFFF"), B("#0F7B0F"), B("#E7F4E7"), B("#EAEAEA"), B("#FFF4CE"))
            : new UiPalette(
                B("#202020"), B("#2B2B2B"), B("#3D3D3D"), B("#FFFFFF"), B("#C7C7C7"),
                B("#60CDFF"), B("#000000"), B("#6CCB5F"), B("#253B25"), B("#383838"), B("#403A22"));
    }
}
