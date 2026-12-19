using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;

namespace NoCompress.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] == "--version") return 0;
        var selfTest = args[0] == "--ui-self-test" && args.Length >= 2;
        if (!selfTest && !(args[0] == "--action" && args.Length >= 3)) return 0;
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(initialization =>
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                _ = new TaskApplication(args, selfTest);
            });
            return Environment.ExitCode;
        }
        catch (Exception error)
        {
            WriteFailure(selfTest ? args[1] : null, error);
            return 1;
        }
    }

    internal static void WriteFailure(string? report, Exception error)
    {
        var path = report ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NoCompress-ui-error.json");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(new { ok = false, framework = "WinUI 3", error = error.ToString() }));
    }
}

internal sealed class TaskApplication : Application, IXamlMetadataProvider
{
    private TaskWindow? _window;
    private XamlControlsXamlMetaDataProvider? _metadata;
    private XamlControlsXamlMetaDataProvider Metadata => _metadata ??= new();
    public IXamlType GetXamlType(Type type) => Metadata.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => Metadata.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => Metadata.GetXmlnsDefinitions();
    private readonly string[] _args;
    private readonly bool _selfTest;

    public TaskApplication(string[] args, bool selfTest)
    {
        _args = args;
        _selfTest = selfTest;
        UnhandledException += (_, e) =>
        {
            Program.WriteFailure(selfTest ? args[1] : null, e.Exception);
            Environment.ExitCode = 1;
            e.Handled = true;
            Exit();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            XamlControlsXamlMetaDataProvider.Initialize();
            Resources.MergedDictionaries.Add(new XamlControlsResources());
            _window = _selfTest ? new TaskWindow(null, null, _args[1]) : new TaskWindow(_args[1], _args[2]);
            _window.Closed += (_, _) => { _window = null; Exit(); };
            _window.Activate();
        }
        catch (Exception error)
        {
            Program.WriteFailure(_selfTest ? _args[1] : null, error);
            Environment.ExitCode = 1;
            Exit();
        }
    }
}
