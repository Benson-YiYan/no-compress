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
    private static readonly string SystemFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
    // The bundled subset keeps the same modern Chinese sans serif on every PC,
    // including test machines without an East Asian system font.
    private static readonly FontFamily TextFont = new("ms-appx:///Assets/Fonts/NoCompressUI.ttf#NoCompress UI");
    private static readonly FontFamily DisplayFont = TextFont;
    private static readonly FontFamily NumberFont = new(File.Exists(Path.Combine(SystemFonts, "SegUIVar.ttf"))
        ? "Segoe UI Variable Text" : "Segoe UI");
    private static readonly FontFamily IconFont = new(File.Exists(Path.Combine(SystemFonts, "SegFluentIcons.ttf"))
        ? "Segoe Fluent Icons" : "Segoe MDL2 Assets");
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
    private int _qualityPercent = (int)InflationQuality.Medium;
    private double _qualityJitter = 25;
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

    private readonly TextBlock _headerTitle = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly TextBlock _headerSubtitle = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly Border _headerPill = new();
    private readonly TextBlock _headerPillText = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly TextBlock _prepTitle = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly TextBlock _prepFile = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly ComboBox _qualityBox = new();
    private readonly TextBox _destinationBox = new();
    private readonly Button _browseButton;
    private readonly StackPanel _qualityRow = new();
    private readonly StackPanel _prepPanel = new();
    private readonly StackPanel _progressPanel = new();
    private readonly StackPanel _resultPanel = new();
    private readonly TextBlock _progressMessage = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly TextBlock _percentText = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly ProgressBar _progressBar = new();
    private readonly TextBlock _progressMeta = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly TextBlock _ratioValue = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly TextBlock _etaValue = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly TextBlock _elapsedValue = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly TextBlock _speedValue = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly Border _pauseBanner = new();
    private readonly TextBlock _pauseBannerText = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly Button _pauseButton;
    private readonly Button _cancelButton;
    private readonly TextBlock _resultHeadline = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly TextBlock _resultPath = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly StackPanel _resultRows = new();
    private readonly StackPanel _resultButtons = new();
    private readonly StackPanel _prepButtons = new();
    private readonly StackPanel _progressButtons = new();
    private readonly TextBlock _destinationSummary = new() { FontFamily = TextFont, FontSize = 14 };
    private readonly Border _resultPathCard = new();
    private readonly Border _resultDetailsCard = new();
    private readonly InfoBar _cancelInfo = new();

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
        var width = Math.Min((int)(640 * scale), area?.WorkArea.Width ?? (int)(640 * scale));
        var height = Math.Min((int)(460 * scale), area?.WorkArea.Height ?? (int)(460 * scale));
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

    private void ResizeForStage(int logicalHeight)
    {
        var scale = Math.Max(1, GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0);
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var height = Math.Min((int)(logicalHeight * scale), area?.WorkArea.Height ?? (int)(logicalHeight * scale));
        AppWindow.Resize(new SizeInt32(AppWindow.Size.Width, height));
        if (area is not null)
        {
            var position = AppWindow.Position;
            var y = Math.Clamp(position.Y, area.WorkArea.Y, Math.Max(area.WorkArea.Y, area.WorkArea.Y + area.WorkArea.Height - height));
            if (y != position.Y) AppWindow.Move(new PointInt32(position.X, y));
        }
    }

    private void BuildLayout()
    {
        _root.RequestedTheme = ElementTheme.Default;
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.Children.Add(BuildHeader());
        var content = new Grid { Margin = new Thickness(24, 0, 24, 24) };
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

        BuildPrepPanel();
        BuildProgressPanel();
        BuildResultPanel();
        var footerContent = new Grid();
        foreach (var buttons in new[] { _prepButtons, _progressButtons, _resultButtons })
        {
            buttons.Orientation = Orientation.Horizontal;
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            buttons.Spacing = 8;
            footerContent.Children.Add(buttons);
        }
        var footer = new Border
        {
            Background = _palette.Card,
            BorderBrush = _palette.Border,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(24, 16, 24, 16),
            Child = footerContent,
        };
        Grid.SetRow(footer, 2);
        _root.Children.Add(footer);
        _progressPanel.Visibility = Visibility.Collapsed;
        _resultPanel.Visibility = Visibility.Collapsed;
        _progressButtons.Visibility = Visibility.Collapsed;
        _resultButtons.Visibility = Visibility.Collapsed;
        Content = _root;
    }

    private UIElement BuildHeader()
    {
        var header = new StackPanel { Margin = new Thickness(24, 20, 24, 24), Spacing = 6 };
        _headerTitle.FontFamily = DisplayFont;
        _headerTitle.FontSize = 26;
        _headerTitle.FontWeight = FontWeights.SemiBold;
        _headerTitle.Foreground = _palette.Text;
        _headerSubtitle.FontSize = 14;
        _headerSubtitle.Foreground = _palette.Secondary;
        _headerSubtitle.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(_headerSubtitle, _sourcePath);
        header.Children.Add(_headerTitle);
        header.Children.Add(_headerSubtitle);
        // State is expressed in the heading; no second heading or decorative badge.
        _headerPill.Visibility = Visibility.Collapsed;
        return header;
    }

    private void BuildPrepPanel()
    {
        _prepPanel.Spacing = 12;
        _destinationBox.TextChanged += (_, _) =>
        {
            _destinationSummary.Text = _destinationBox.Text;
            ToolTipService.SetToolTip(_destinationSummary, _destinationBox.Text);
        };
        _destinationSummary.FontSize = 14;
        _destinationSummary.Foreground = _palette.Secondary;
        _destinationSummary.TextTrimming = TextTrimming.CharacterEllipsis;
        var pathText = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        pathText.Children.Add(MakeText("保存位置", 14, true, _palette.Text));
        pathText.Children.Add(_destinationSummary);
        var destinationRow = SettingsRow("\uE8B7", pathText, _browseButton);
        _browseButton.Content = "浏览";
        _browseButton.MinWidth = 72;
        _browseButton.Click += async (_, _) => await BrowseDestinationAsync();
        _prepPanel.Children.Add(MakeCard(destinationRow));

        _qualityBox.FontFamily = TextFont;
        _qualityBox.FontSize = 14;
        _qualityBox.CornerRadius = new CornerRadius(8);
        _qualityBox.Padding = new Thickness(12, 8, 12, 8);
        _qualityBox.MinHeight = 40;
        _qualityBox.MinWidth = 156;
        _qualityBox.HorizontalAlignment = HorizontalAlignment.Right;
        _qualityBox.ItemsSource = InflationQualities.All.Select(InflationQualities.Name).ToArray();
        _qualityBox.SelectedIndex = Math.Max(0, InflationQualities.All.ToList()
            .IndexOf(InflationQualities.Matching(LoadSavedQuality())));
        var qualityLabel = MakeText("膨胀质量", 14, true, _palette.Text);
        qualityLabel.VerticalAlignment = VerticalAlignment.Center;
        _qualityRow.Children.Add(MakeCard(SettingsRow("\uE9E9", qualityLabel, _qualityBox)));
        _prepPanel.Children.Add(_qualityRow);

        var cancelButton = MakeButton("取消", primary: false);
        cancelButton.Click += (_, _) => Close();
        var startButton = MakeButton("开始", primary: true);
        startButton.Click += async (_, _) => await StartFromPrepAsync();
        _prepButtons.Children.Add(cancelButton);
        _prepButtons.Children.Add(startButton);
    }

    private Grid SettingsRow(string glyph, FrameworkElement label, FrameworkElement control)
    {
        var grid = new Grid { MinHeight = 52, ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon { FontFamily = IconFont, Glyph = glyph, FontSize = 20, Foreground = _palette.Secondary, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(icon);
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);
        Grid.SetColumn(control, 2);
        if (control is FrameworkElement element) element.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(control);
        return grid;
    }

    private void BuildProgressPanel()
    {
        _progressPanel.Spacing = 12;
        var progressContents = new StackPanel();
        var top = new Grid { ColumnSpacing = 16 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _progressMessage.Foreground = _palette.Secondary;
        _progressMessage.FontSize = 14;
        _progressMessage.VerticalAlignment = VerticalAlignment.Center;
        _progressMessage.TextTrimming = TextTrimming.CharacterEllipsis;
        top.Children.Add(_progressMessage);
        _percentText.FontFamily = NumberFont;
        _percentText.FontSize = 36;
        _percentText.FontWeight = FontWeights.SemiBold;
        _percentText.Foreground = _palette.Text;
        Grid.SetColumn(_percentText, 1);
        top.Children.Add(_percentText);
        progressContents.Children.Add(top);
        _progressBar.Height = 4;
        _progressBar.Minimum = 0;
        _progressBar.Maximum = 100;
        _progressBar.Margin = new Thickness(0, 12, 0, 12);
        progressContents.Children.Add(_progressBar);
        _progressMeta.Foreground = _palette.Secondary;
        _progressMeta.FontSize = 12;
        _progressMeta.TextWrapping = TextWrapping.Wrap;
        progressContents.Children.Add(_progressMeta);
        _progressPanel.Children.Add(MakeCard(progressContents));

        var metrics = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        metrics.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metrics.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metrics.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        metrics.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var cells = new[]
        {
            MetricCard("压缩率", _ratioValue), MetricCard("剩余时间", _etaValue),
            MetricCard("处理速度", _speedValue), MetricCard("已用时间", _elapsedValue),
        };
        for (var i = 0; i < cells.Length; i++)
        {
            Grid.SetColumn(cells[i], i % 2);
            Grid.SetRow(cells[i], i / 2);
            metrics.Children.Add(cells[i]);
        }
        _ratioValue.FontFamily = NumberFont;
        _elapsedValue.FontFamily = NumberFont;
        _speedValue.FontFamily = NumberFont;
        _progressPanel.Children.Add(metrics);
        _pauseBanner.Visibility = Visibility.Collapsed;
        _pauseBanner.Child = new InfoBar
        {
            IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Informational,
            FontFamily = TextFont, FontSize = 14, CornerRadius = new CornerRadius(8),
            Message = "任务已暂停。选择“继续”恢复。",
        };
        _progressPanel.Children.Add(_pauseBanner);
        _pauseButton.Click += (_, _) => TogglePause();
        _cancelButton.Click += (_, _) => CancelCurrent();
        _progressButtons.Children.Add(_cancelButton);
        _progressButtons.Children.Add(_pauseButton);
    }

    private Border MetricCard(string label, TextBlock value)
    {
        var contents = new StackPanel { Spacing = 6 };
        contents.Children.Add(MakeText(label, 12, false, _palette.Secondary));
        value.Text = "—";
        value.FontFamily = DisplayFont;
        value.FontSize = 24;
        value.FontWeight = FontWeights.SemiBold;
        value.Foreground = _palette.Text;
        value.TextTrimming = TextTrimming.CharacterEllipsis;
        contents.Children.Add(value);
        return MakeCard(contents);
    }

    private void BuildResultPanel()
    {
        _resultPanel.Spacing = 12;
        var location = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        location.Children.Add(MakeText("保存位置", 12, false, _palette.Secondary));
        _resultPath.FontSize = 14;
        _resultPath.Foreground = _palette.Text;
        _resultPath.TextWrapping = TextWrapping.Wrap;
        _resultPath.MaxLines = 2;
        _resultPath.TextTrimming = TextTrimming.CharacterEllipsis;
        location.Children.Add(_resultPath);
        var locationGrid = new Grid { ColumnSpacing = 16 };
        locationGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        locationGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        locationGrid.Children.Add(new FontIcon { FontFamily = IconFont, Glyph = "\uE8B7", FontSize = 20, Foreground = _palette.Secondary });
        Grid.SetColumn(location, 1);
        locationGrid.Children.Add(location);
        StyleCard(_resultPathCard, locationGrid);
        _resultPanel.Children.Add(_resultPathCard);
        StyleCard(_resultDetailsCard, _resultRows);
        _resultPanel.Children.Add(_resultDetailsCard);
        _cancelInfo.FontFamily = TextFont;
        _cancelInfo.FontSize = 14;
        _cancelInfo.CornerRadius = new CornerRadius(8);
        _cancelInfo.IsOpen = true;
        _cancelInfo.IsClosable = false;
        _cancelInfo.Severity = InfoBarSeverity.Informational;
        _cancelInfo.Message = "未完成的临时文件已清理。";
        _cancelInfo.Visibility = Visibility.Collapsed;
        _resultPanel.Children.Add(_cancelInfo);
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
        ResizeForStage(_isInflating ? 460 : 360);
        _prepTitle.Text = _isInflating ? "准备膨胀" : "准备解膨";
        _prepFile.Text = _sourcePath ?? "";
        _destinationBox.Text = Path.GetDirectoryName(_sourcePath!) ?? "";
        _destinationSummary.Text = _destinationBox.Text;
        ToolTipService.SetToolTip(_destinationSummary, _destinationBox.Text);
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
        _prepButtons.Visibility = Visibility.Visible;
        _progressButtons.Visibility = Visibility.Collapsed;
        _resultButtons.Visibility = Visibility.Collapsed;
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
        if (_selfTestMode) await CaptureUiAsync("progress");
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
                var selectedDestination = _destinationBox.Text;
                ConfigureForAction();
                _destinationBox.Text = selectedDestination;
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
        ResizeForStage(600);
        _prepPanel.Visibility = Visibility.Collapsed;
        _resultPanel.Visibility = Visibility.Collapsed;
        _progressPanel.Visibility = Visibility.Visible;
        _prepButtons.Visibility = Visibility.Collapsed;
        _progressButtons.Visibility = Visibility.Visible;
        _resultButtons.Visibility = Visibility.Collapsed;
        _pauseBanner.Visibility = Visibility.Collapsed;
        _progressBar.Value = 0;
        _percentText.Text = "0%";
        _progressMessage.Text = _isInflating ? "正在准备膨胀…" : "正在准备解膨…";
        _progressMeta.Text = "正在准备文件…";
        _ratioValue.Text = "—";
        _etaValue.Text = "计算中";
        _elapsedValue.Text = "00:00";
        _speedValue.Text = "—";
        _pauseButton.Content = "暂停";
        _pauseButton.IsEnabled = true;
        _cancelButton.Content = "取消";
        _cancelButton.IsEnabled = true;
        Title = "不压缩包";
        _headerTitle.Text = _isInflating ? "正在膨胀" : "正在解膨";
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
            _headerTitle.Text = _isInflating ? "正在膨胀" : "正在解膨";
        }
        else
        {
            _control.Pause();
            _pauseButton.Content = "继续";
            _pauseBanner.Visibility = Visibility.Visible;
            _headerPillText.Text = "已暂停";
            _headerTitle.Text = "已暂停";
        }
    }

    private void CancelCurrent()
    {
        _control?.Cancel();
        _cancelButton.IsEnabled = false;
        _pauseButton.IsEnabled = false;
        _cancelButton.Content = "正在取消…";
        _headerPillText.Text = "正在取消";
        _headerTitle.Text = "正在取消";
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

        var reveal = MakeButton("显示文件", primary: true);
        reveal.Click += (_, _) => RevealInExplorer(result.OutputPath);
        var extract = MakeButton("解膨…", primary: false);
        extract.Click += async (_, _) => await ExtractLatestAsync();
        var close = MakeButton("关闭", primary: false);
        close.Click += (_, _) => Close();
        _resultButtons.Children.Add(close);
        _resultButtons.Children.Add(extract);
        _resultButtons.Children.Add(reveal);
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

        var reveal = MakeButton("显示文件", primary: true);
        reveal.Click += (_, _) => RevealInExplorer(result.OutputPaths.FirstOrDefault() ?? _destination!);
        var close = MakeButton("关闭", primary: false);
        close.Click += (_, _) => Close();
        _resultButtons.Children.Add(close);
        _resultButtons.Children.Add(reveal);
    }

    private void ShowResultShell(string title, string path)
    {
        ResizeForStage(580);
        _prepPanel.Visibility = Visibility.Collapsed;
        _progressPanel.Visibility = Visibility.Collapsed;
        _resultPanel.Visibility = Visibility.Visible;
        Title = "不压缩包";
        _headerTitle.Text = title;
        _headerSubtitle.Text = Path.GetFileName(path);
        _headerPillText.Text = "已完成";
        _headerPill.Background = _palette.GreenBackground;
        _headerPillText.Foreground = _palette.Green;
        _resultHeadline.Text = title;
        _resultPath.Text = path;
        ToolTipService.SetToolTip(_resultPath, path);
        _resultPathCard.Visibility = Visibility.Visible;
        _resultDetailsCard.Visibility = Visibility.Visible;
        _cancelInfo.Visibility = Visibility.Collapsed;
        _prepButtons.Visibility = Visibility.Collapsed;
        _progressButtons.Visibility = Visibility.Collapsed;
        _resultButtons.Visibility = Visibility.Visible;
    }

    private void ShowCancelled()
    {
        ResizeForStage(340);
        _prepPanel.Visibility = Visibility.Collapsed;
        _progressPanel.Visibility = Visibility.Collapsed;
        _resultPanel.Visibility = Visibility.Visible;
        Title = "不压缩包";
        _headerTitle.Text = "已取消";
        _headerSubtitle.Text = Path.GetFileName(_sourcePath) ?? "";
        _headerPillText.Text = "已清理";
        _headerPill.Background = _palette.WarningBackground;
        _headerPillText.Foreground = _palette.Text;
        _resultHeadline.Text = "已取消，临时文件已经清理";
        _resultPath.Text = "原文件没有被改动。";
        _resultRows.Children.Clear();
        _resultButtons.Children.Clear();
        _resultPathCard.Visibility = Visibility.Collapsed;
        _resultDetailsCard.Visibility = Visibility.Collapsed;
        _cancelInfo.Visibility = Visibility.Visible;
        _prepButtons.Visibility = Visibility.Collapsed;
        _progressButtons.Visibility = Visibility.Collapsed;
        _resultButtons.Visibility = Visibility.Visible;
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
        if (destination is not null)
        {
            _destinationBox.Text = destination;
            _destinationSummary.Text = destination;
            ToolTipService.SetToolTip(_destinationSummary, destination);
        }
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
            FontFamily = TextFont,
            FontSize = 14,
            CornerRadius = new CornerRadius(12),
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
            _qualityPercent = (int)InflationQuality.Medium;
            _qualityJitter = InflationQualities.Jitter(InflationQuality.Medium);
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

    private Border MakeCard(UIElement child)
    {
        var card = new Border();
        StyleCard(card, child);
        return card;
    }

    private void StyleCard(Border card, UIElement child)
    {
        card.Background = _palette.Card;
        card.BorderBrush = _palette.Border;
        card.BorderThickness = new Thickness(1);
        card.CornerRadius = new CornerRadius(12);
        card.Padding = new Thickness(20);
        card.Child = child;
    }

    private Grid MakeDetailRow(string label, TextBlock value)
    {
        var grid = new Grid { MinHeight = 38, ColumnSpacing = 16 };
        grid.VerticalAlignment = VerticalAlignment.Center;
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = MakeText(label, 14, false, _palette.Secondary);
        left.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(left);
        value.FontSize = 14;
        value.FontWeight = FontWeights.SemiBold;
        value.Foreground ??= _palette.Text;
        value.HorizontalAlignment = HorizontalAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);
        return grid;
    }

    private void AddResultRow(string label, string value, Brush valueBrush)
    {
        var valueText = MakeText(value, 14, true, valueBrush);
        valueText.HorizontalAlignment = HorizontalAlignment.Right;
        valueText.TextAlignment = TextAlignment.Right;
        valueText.Margin = new Thickness(18, 0, 0, 0);
        if (_resultRows.Children.Count > 0) _resultRows.Children.Add(MakeSeparator());
        _resultRows.Children.Add(MakeDetailRow(label, valueText));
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
        FontFamily = TextFont,
        FontSize = size,
        FontWeight = semibold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = brush,
        TextWrapping = TextWrapping.Wrap,
    };

    private Button MakeButton(string text, bool primary)
    {
        var button = new Button();
        var styleKey = primary ? "AccentButtonStyle" : "DefaultButtonStyle";
        if (Application.Current.Resources.TryGetValue(styleKey, out var style) && style is Style nativeStyle)
            button.Style = nativeStyle;
        // Local typography and radii refine the native WinUI template. Its theme
        // brushes, focus visuals, pointer-over and pressed states remain intact.
        button.Content = text;
        button.FontFamily = TextFont;
        button.FontSize = 14;
        button.FontWeight = FontWeights.Medium;
        button.CornerRadius = new CornerRadius(8);
        button.MinWidth = 96;
        button.MinHeight = 40;
        button.Padding = new Thickness(18, 8, 18, 8);
        return button;
    }

    private static int LoadSavedQuality()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\NoCompress");
            if (key?.GetValue("QualityPercent") is int value
                && InflationQualities.All.Any(quality => InflationQualities.Percent(quality) == value))
                return value;
        }
        catch
        {
            // Treat unreadable or legacy preferences as Medium below.
        }
        return (int)InflationQuality.Medium;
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
        var dark = Application.Current.RequestedTheme == ApplicationTheme.Dark;
        static Windows.UI.Color C(byte a, byte r, byte g, byte b) => new() { A = a, R = r, G = g, B = b };
        static Brush Resource(string key, Windows.UI.Color fallback) =>
            Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
                ? brush : new SolidColorBrush(fallback);
        return new UiPalette(
            Resource("ApplicationPageBackgroundThemeBrush", dark ? C(255, 32, 32, 32) : C(255, 243, 243, 243)),
            Resource("CardBackgroundFillColorDefaultBrush", dark ? C(12, 255, 255, 255) : C(180, 255, 255, 255)),
            Resource("CardStrokeColorDefaultBrush", dark ? C(24, 255, 255, 255) : C(15, 0, 0, 0)),
            Resource("TextFillColorPrimaryBrush", dark ? Colors.White : C(255, 27, 27, 27)),
            Resource("TextFillColorSecondaryBrush", dark ? C(255, 199, 199, 199) : C(255, 92, 92, 92)),
            Resource("AccentTextFillColorPrimaryBrush", dark ? C(255, 96, 205, 255) : C(255, 0, 103, 192)),
            Resource("TextOnAccentFillColorPrimaryBrush", dark ? Colors.Black : Colors.White),
            Resource("SystemFillColorSuccessBrush", Colors.ForestGreen),
            Resource("SystemFillColorSuccessBackgroundBrush", Colors.Transparent),
            Resource("ControlFillColorSecondaryBrush", Colors.Transparent),
            Resource("SystemFillColorCautionBackgroundBrush", Colors.Transparent));
    }
}
