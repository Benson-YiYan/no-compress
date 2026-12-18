using Microsoft.Win32;

namespace NoCompress.Core;

public static class ContextMenuInstaller
{
    public const string Root = @"Software\Classes";

    public static IReadOnlyList<string> VerbKeys { get; } =
    [
        @"*\shell\NoCompressInflateTo",
        @"*\shell\NoCompressInflateHere",
        @"Directory\shell\NoCompressInflateTo",
        @"Directory\shell\NoCompressInflateHere",
        @"SystemFileAssociations\.zip\shell\NoCompressExtractTo",
        @"SystemFileAssociations\.zip\shell\NoCompressExtractHere",
    ];

    public static void Install(string executablePath)
    {
        var exe = Path.GetFullPath(executablePath);
        AddVerb(
            VerbKeys[0],
            "膨胀到……",
            $"\"{exe}\" --action inflate-to \"%1\"",
            exe);
        AddVerb(
            VerbKeys[1],
            "膨胀到当前文件夹",
            $"\"{exe}\" --action inflate-here \"%1\"",
            exe);
        AddVerb(
            VerbKeys[2],
            "膨胀到……",
            $"\"{exe}\" --action inflate-to \"%1\"",
            exe);
        AddVerb(
            VerbKeys[3],
            "膨胀到当前文件夹",
            $"\"{exe}\" --action inflate-here \"%1\"",
            exe);
        AddVerb(
            VerbKeys[4],
            "解膨到……",
            $"\"{exe}\" --action extract-to \"%1\"",
            exe);
        AddVerb(
            VerbKeys[5],
            "解膨到当前文件夹",
            $"\"{exe}\" --action extract-here \"%1\"",
            exe);
    }

    public static void Uninstall()
    {
        foreach (var relativeKey in VerbKeys)
        {
            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(Root, writable: true);
                root?.DeleteSubKeyTree(relativeKey, throwOnMissingSubKey: false);
            }
            catch
            {
                // Uninstall is idempotent.
            }
        }
    }

    private static void AddVerb(string relativeKey, string label, string command, string iconPath)
    {
        using var root = Registry.CurrentUser.CreateSubKey(Root, writable: true)
            ?? throw new InvalidOperationException(@"无法打开 HKCU\Software\Classes");
        using var key = root.CreateSubKey(relativeKey, writable: true)
            ?? throw new InvalidOperationException($"无法创建注册表键：{relativeKey}");
        key.SetValue("MUIVerb", label, RegistryValueKind.String);
        key.SetValue("Icon", $"\"{iconPath}\",0", RegistryValueKind.String);
        key.SetValue("Position", "Top", RegistryValueKind.String);
        using var commandKey = key.CreateSubKey("command", writable: true)
            ?? throw new InvalidOperationException($"无法创建注册表命令键：{relativeKey}\\command");
        commandKey.SetValue("", command, RegistryValueKind.String);
    }
}
