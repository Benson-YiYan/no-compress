using System.Globalization;
using NoCompress.Core;

var extract = false;
var percent = (int)InflationQuality.Medium;
double? explicitJitter = null;
string? destination = null;
var paths = new List<string>();

for (var index = 0; index < args.Length; index++)
{
    switch (args[index])
    {
        case "--extract":
            extract = true;
            break;
        case "--percent":
            if (++index >= args.Length || !int.TryParse(args[index], out percent))
            {
                Console.Error.WriteLine("--percent 后面要跟整数。");
                return 2;
            }
            break;
        case "--jitter":
            if (++index >= args.Length
                || !double.TryParse(args[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var jitter))
            {
                Console.Error.WriteLine("--jitter 后面要跟数字。");
                return 2;
            }
            explicitJitter = jitter;
            break;
        case "--to":
            if (++index >= args.Length)
            {
                Console.Error.WriteLine("--to 后面要跟目录。");
                return 2;
            }
            destination = args[index];
            break;
        case "--help":
        case "-h":
            PrintHelp();
            return 0;
        case "--version":
            Console.WriteLine("不压缩包 Windows 1.3.0");
            return 0;
        default:
            if (args[index].StartsWith('-'))
            {
                Console.Error.WriteLine($"未知选项：{args[index]}");
                return 2;
            }
            paths.Add(args[index]);
            break;
    }
}

if (paths.Count == 0)
{
    PrintHelp();
    return 2;
}

var exitCode = 0;
foreach (var path in paths)
{
    try
    {
        if (extract)
        {
            var result = ZipExtractor.Extract(path, destination);
            Console.WriteLine(
                $"解膨成功：{Path.GetFileName(result.SourcePath)} → {string.Join("、", result.OutputPaths.Select(Path.GetFileName))}");
        }
        else
        {
            var quality = InflationQualities.Matching(percent);
            var jitter = explicitJitter ?? InflationQualities.Jitter(quality);
            var result = ZipInflator.Inflate(path, destination, percent, jitter);
            Console.WriteLine(
                $"膨胀成功：{Path.GetFileName(result.SourcePath)} → {Path.GetFileName(result.OutputPath)} · "
                + $"压缩率 {ByteFormat.Ratio(result.RatioPercent)} · 新增 {result.AddedEntryCount} 项");
        }
    }
    catch (Exception error)
    {
        Console.Error.WriteLine($"{Path.GetFileName(path)}：{error.Message}");
        exitCode = 1;
    }
}
return exitCode;

static void PrintHelp()
{
    Console.WriteLine(
        """
        不压缩包 Windows 1.3.0

        NoCompress.Cli [--percent 500] [--jitter 25] [--to 目录] 文件或文件夹...
        NoCompress.Cli --extract [--to 目录] ZIP...

        质量：最快、快、较快、中、较好、好、很好、最好、超级、超载、极限
        """);
}
