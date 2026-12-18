using System.Windows;

namespace NoCompress.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 0) return 0;
        if (args[0] == "--version") return 0;

        if (args[0] == "--ui-self-test" && args.Length >= 2)
        {
            var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            return application.Run(new TaskWindow(null, null, args[1]));
        }

        if (args[0] == "--action" && args.Length >= 3)
        {
            var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            return application.Run(new TaskWindow(args[1], args[2]));
        }
        return 0;
    }
}
