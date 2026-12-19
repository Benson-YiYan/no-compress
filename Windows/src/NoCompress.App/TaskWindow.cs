using System.Diagnostics;
using System.Runtime.InteropServices;
using System.IO;
using System.Text.Json;
using System.IO.Compression;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using Windows.Storage.Pickers;
using FontWeights = Microsoft.UI.Text.FontWeights;
using Microsoft.Win32;
using NoCompress.Core;

namespace NoCompress.App;

public sealed class TaskWindow : Window
{
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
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
    private bool _roundTripVerified;
    private bool _closeAfterOperation;
    private bool _loaded;
    private readonly Grid _root = new();
    private readonly Dictionary<string, string> _screenshots = new();
    private readonly List<string> _screenshotErrors = new();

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
        SystemBackdrop = new MicaBackdrop();
        var scale = Math.Max(1, GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0);
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var width = Math.Min((int)(800 * scale), area?.WorkArea.Width ?? (int)(800 * scale));
        var height = Math.Min((int)(740 * scale), area?.WorkArea.Height ?? (int)(740 * scale));
        AppWindow.Resize(new SizeInt32(width, height));
        if (area is not null)
            AppWindow.Move(new PointInt32(
                area.WorkArea.X + Math.Max(0, (area.WorkArea.Width - width) / 2),
                area.WorkArea.Y + Math.Max(0, (area.WorkArea.Height - height) / 2)));
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "NoCompress.ico");
        if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);

        _browseButton = MakeButton("浏览…", primary: false);
        _pauseButton = MakeButton("暂停", primary: true);
        _cancelButton = MakeButton("取消", primary: false);
        BuildLayout();

        _root.Loaded += OnLoaded;
        AppWindow.Closing += (_, args) =>
        {
            if (_running)
            {
                args.Cancel = true;
                _closeAfterOperation = true;
                CancelCurrent();
            }
        };
        Closed += (_, _) => _control?.Cancel();
    }

    private void BuildLayout()
    {
        _root.RequestedTheme = ElementTheme.Default;
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.Children.Add(BuildHeader());
        var content = new Grid { Margin = new Thickness(28, 8, 28, 28) };
        content.Children.Add(_prepPanel);
        content.Children.Add(_progressPanel);
        content.Children.Add(_resultPanel);
        var scroll = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        Grid.SetRow(scroll, 1);
        _root.Children.Add(scroll);
        Content = _root;
        BuildPrepPanel();
        BuildProgressPanel();
        BuildResultPanel();
        _progressPanel.Visibility = Visibility.Collapsed;
        _resultPanel.Visibility = Visibility.Collapsed;
    }

    private UIElement BuildHeader()
    {
        var grid = new Grid { Margin = new Thickness(28, 24, 28, 20), ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var symbol = new Border
        {
            Width = 48, Height = 48, CornerRadius = new CornerRadius(12),
            Background = _palette.GreenBackground,
            Child = new FontIcon { Glyph = "\uE8B7", FontSize = 26, Foreground = _palette.Accent },
        };
        grid.Children.Add(symbol);
        var titleStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        _headerTitle.FontSize = 28;
        _headerTitle.FontWeight = FontWeights.SemiBold;
        _headerSubtitle.FontSize = 13;
        _headerSubtitle.Foreground = _palette.Secondary;
        _headerSubtitle.TextTrimming = TextTrimming.CharacterEllipsis;
        titleStack.Children.Add(_headerTitle);
        titleStack.Children.Add(_headerSubtitle);
        Grid.SetColumn(titleStack, 1);
        grid.Children.Add(titleStack);
        _headerPill.Background = _palette.GreenBackground;
        _headerPill.CornerRadius = new CornerRadius(12);
        _headerPill.Padding = new Thickness(12, 5, 12, 5);
        _headerPill.VerticalAlignment = VerticalAlignment.Center;
        _headerPillText.FontWeight = FontWeights.SemiBold;
        _headerPillText.FontSize = 12;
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
        _destinationBox.MinHeight = 36;
        _destinationBox.Padding = new Thickness(9, 5, 9, 5);
        _destinationBox.TextWrapping = TextWrapping.NoWrap;

        _qualityBox.MinHeight = 36;
        _qualityBox.MinWidth = 220;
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
        _browseButton.Click += async (_, _) => await BrowseDestinationAsync();
        Grid.SetColumn(_browseButton, 2);
        destinationGrid.Children.Add(_browseButton);
        destinationGrid.Margin = new Thickness(0, 0, 0, 12);

        card.Children.Add(destinationGrid);
        card.Children.Add(_qualityRow);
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

        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 20, 0, 0) };
        _pauseButton.Click += (_, _) => TogglePause();
        _cancelButton.Click += (_, _) => CancelCurrent();
        controls.Children.Add(_pauseButton);
        controls.Children.Add(_cancelButton);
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
        if (_loaded) return;
        _loaded = true;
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
            await ShowMessageAsync("保存位置不存在", "请选择一个存在的文件夹。");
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
                await ShowMessageAsync("操作没有完成", error.Message);
                _progressPanel.Visibility = Visibility.Collapsed;
                _resultPanel.Visibility = Visibility.Collapsed;
                _prepPanel.Visibility = Visibility.Visible;
            }
            return false;
        }
        finally
        {
            _running = false;
            _control?.Dispose();
            _control = null;
            if (_closeAfterOperation) DispatcherQueue.TryEnqueue(() => Close());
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

    private async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.ComputerFolder,
            CommitButtonText = "选择文件夹",
            SettingsIdentifier = "NoCompressDestination",
        };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    private async Task ExtractLatestAsync()
    {
        if (_lastInflation is null) return;
        var destination = await PickFolderAsync();
        if (destination is null) return;
        _isInflating = false;
        _sourcePath = _lastInflation.OutputPath;
        _destination = destination;
        await StartOperationAsync();
    }

    private async Task BrowseDestinationAsync()
    {
        var destination = await PickFolderAsync();
        if (destination is not null) _destinationBox.Text = destination;
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = "确定",
            XamlRoot = _root.XamlRoot,
            RequestedTheme = _root.ActualTheme,
        };
        await dialog.ShowAsync();
    }

    private async Task RunUiSelfTestAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"NoCompressUiSelfTest-{Guid.NewGuid():N}");
        try
        {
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
            ConfigureForAction();
            await CaptureUiAsync("preparation");
            if (!await StartOperationAsync() || _lastInflation is null) return;
            await CaptureUiAsync("complete");
            var output = _lastInflation.OutputPath;
            using (var archive = ZipFile.OpenRead(output))
            {
                if (archive.Entries.Count != 1 || archive.Entries[0].FullName != Path.GetFileName(source))
                    throw new InvalidOperationException("UI self-test ZIP contains unexpected entries.");
                await using var entry = archive.Entries[0].Open();
                using var copy = new MemoryStream();
                await entry.CopyToAsync(copy);
                if (!data.AsSpan().SequenceEqual(copy.ToArray()))
                    throw new InvalidOperationException("Standard ZIP round trip differs.");
            }
            var restore = Path.Combine(directory, "restore");
            Directory.CreateDirectory(restore);
            using var control = new OperationControl();
            var extracted = await Task.Run(() => ZipExtractor.Extract(output, restore, control));
            var restoredBytes = await File.ReadAllBytesAsync(Path.Combine(restore, Path.GetFileName(source)));
            if (extracted.EntryCount != 1 || !data.AsSpan().SequenceEqual(restoredBytes))
                throw new InvalidOperationException("Extractor round trip differs.");
            _roundTripVerified = true;
            FinishSelfTest(true, null);
        }
        catch (Exception error)
        {
            FinishSelfTest(false, error.ToString());
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    private async Task CaptureUiAsync(string stage)
    {
        if (_selfTestReport is null) return;
        var originalBackground = _root.Background;
        try
        {
            // RenderTargetBitmap excludes the native Mica surface. Give the exported
            // test image an opaque theme background so its text remains readable.
            _root.Background = _palette.Background;
            await Task.Delay(150);
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(_root);
            if (bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0)
                throw new InvalidOperationException("The UI render target is empty.");
            var buffer = await bitmap.GetPixelsAsync();
            var pixels = new byte[buffer.Length];
            using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);
            var directory = Path.GetDirectoryName(Path.GetFullPath(_selfTestReport))!;
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"winui-{stage}.png");
            await File.WriteAllBytesAsync(path, []);
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
            await encoder.FlushAsync();
            _screenshots[stage] = path;
        }
        catch (Exception error)
        {
            _screenshotErrors.Add($"{stage}: {error}");
        }
        finally
        {
            _root.Background = originalBackground;
        }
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
                framework = "WinUI 3",
                windowType = typeof(Window).AssemblyQualifiedName,
                roundTripVerified = _roundTripVerified,
                qualityCount = _qualityBox.Items.Count,
                screenshots = _screenshots,
                screenshotErrors = _screenshotErrors,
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
            DispatcherQueue.TryEnqueue(() => Close());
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
            MinWidth = 96,
            MinHeight = 36,
            Padding = new Thickness(16, 6, 16, 6),
        };
        if (primary && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style))
            button.Style = (Style)style;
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
        static Brush Resource(string key, Windows.UI.Color fallback) =>
            Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
                ? brush : new SolidColorBrush(fallback);
        return new UiPalette(
            Resource("ApplicationPageBackgroundThemeBrush", Colors.Transparent),
            Resource("CardBackgroundFillColorDefaultBrush", Colors.Transparent),
            Resource("CardStrokeColorDefaultBrush", Colors.Gray),
            Resource("TextFillColorPrimaryBrush", Colors.Black),
            Resource("TextFillColorSecondaryBrush", Colors.Gray),
            Resource("AccentTextFillColorPrimaryBrush", Colors.DodgerBlue),
            Resource("TextOnAccentFillColorPrimaryBrush", Colors.White),
            Resource("SystemFillColorSuccessBrush", Colors.ForestGreen),
            Resource("SystemFillColorSuccessBackgroundBrush", Colors.Transparent),
            Resource("ControlFillColorSecondaryBrush", Colors.Transparent),
            Resource("SystemFillColorCautionBackgroundBrush", Colors.Transparent));
    }
}
