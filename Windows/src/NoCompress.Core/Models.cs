using System.Diagnostics;
using System.Globalization;

namespace NoCompress.Core;

public enum InflationQuality
{
    Fastest = 200,
    Fast = 300,
    Faster = 400,
    Medium = 500,
    FairlyGood = 600,
    Good = 700,
    VeryGood = 800,
    Best = 900,
    Super = 1000,
    Overloaded = 2000,
    Extreme = 10000,
}

public static class InflationQualities
{
    public static IReadOnlyList<InflationQuality> All { get; } =
    [
        InflationQuality.Fastest,
        InflationQuality.Fast,
        InflationQuality.Faster,
        InflationQuality.Medium,
        InflationQuality.FairlyGood,
        InflationQuality.Good,
        InflationQuality.VeryGood,
        InflationQuality.Best,
        InflationQuality.Super,
        InflationQuality.Overloaded,
        InflationQuality.Extreme,
    ];

    public static int Percent(InflationQuality quality) => (int)quality;

    public static double Jitter(InflationQuality quality) => quality switch
    {
        InflationQuality.Overloaded => 200.0,
        InflationQuality.Extreme => 1000.0,
        _ => 25.0,
    };

    public static string Name(InflationQuality quality) => quality switch
    {
        InflationQuality.Fastest => "最快",
        InflationQuality.Fast => "快",
        InflationQuality.Faster => "较快",
        InflationQuality.Medium => "中",
        InflationQuality.FairlyGood => "较好",
        InflationQuality.Good => "好",
        InflationQuality.VeryGood => "很好",
        InflationQuality.Best => "最好",
        InflationQuality.Super => "超级",
        InflationQuality.Overloaded => "超载",
        InflationQuality.Extreme => "极限",
        _ => throw new ArgumentOutOfRangeException(nameof(quality)),
    };

    public static InflationQuality Matching(int percent) =>
        All.OrderBy(q => Math.Abs((int)q - percent)).First();
}

public enum OperationKind
{
    Inflate,
    Extract,
}

public sealed record OperationProgress(
    double Fraction,
    string Message,
    ulong CompletedBytes,
    ulong TotalBytes,
    int CompletedItems,
    int TotalItems,
    double? RatioPercent,
    double? SpeedBytesPerSecond,
    TimeSpan? Remaining,
    TimeSpan Elapsed);

public sealed record InflationResult(
    string SourcePath,
    string OutputPath,
    ulong SourceBytes,
    ulong OutputBytes,
    int EntryCount,
    int AddedEntryCount,
    TimeSpan Elapsed)
{
    public double? RatioPercent => SourceBytes == 0
        ? null
        : (double)OutputBytes / SourceBytes * 100.0;
}

public sealed record ExtractionResult(
    string SourcePath,
    IReadOnlyList<string> OutputPaths,
    ulong ArchiveBytes,
    ulong ExtractedBytes,
    int EntryCount,
    TimeSpan Elapsed)
{
    public double? RatioPercent => ExtractedBytes == 0
        ? null
        : (double)ArchiveBytes / ExtractedBytes * 100.0;
}

public sealed class NoCompressException : Exception
{
    public NoCompressException(string message) : base(message) { }
    public NoCompressException(string message, Exception inner) : base(message, inner) { }
}

public static class ByteFormat
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    public static string Bytes(ulong bytes)
    {
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0
            ? $"{bytes} B"
            : $"{value.ToString(value >= 100 ? "0" : "0.##", CultureInfo.InvariantCulture)} {Units[unit]}";
    }

    public static string Ratio(double? percent)
    {
        if (percent is null) return "∞";
        var rounded = Math.Round(percent.Value * 100.0, MidpointRounding.AwayFromZero) / 100.0;
        return rounded.ToString("0.##", CultureInfo.InvariantCulture) + "%";
    }
}

public static class TimeText
{
    public static string Remaining(TimeSpan? remaining)
    {
        if (remaining is null) return "计算中";
        if (remaining.Value.TotalSeconds <= 0.5) return "马上";
        var total = (int)Math.Ceiling(remaining.Value.TotalSeconds);
        var hours = total / 3600;
        var minutes = total % 3600 / 60;
        var seconds = total % 60;
        return hours > 0
            ? $"{hours}:{minutes:00}:{seconds:00}"
            : $"{minutes:00}:{seconds:00}";
    }

    public static string Elapsed(TimeSpan elapsed)
    {
        var total = Math.Max(0, (int)elapsed.TotalSeconds);
        return $"{total / 60:00}:{total % 60:00}";
    }

    public static string Speed(double? bytesPerSecond)
    {
        if (bytesPerSecond is null || !double.IsFinite(bytesPerSecond.Value) || bytesPerSecond <= 0)
            return "—";
        return ByteFormat.Bytes((ulong)bytesPerSecond.Value) + "/秒";
    }
}

public sealed class ProgressMeter
{
    private readonly Stopwatch _watch = Stopwatch.StartNew();

    public OperationProgress Snapshot(
        ulong completed,
        ulong total,
        string message,
        int completedItems,
        int totalItems,
        double? ratioPercent,
        double? fractionOverride = null)
    {
        var elapsed = _watch.Elapsed;
        double fraction;
        if (fractionOverride is not null)
            fraction = fractionOverride.Value;
        else if (total > 0)
            fraction = Math.Clamp((double)completed / total, 0, 1);
        else if (totalItems > 0)
            fraction = Math.Clamp((double)completedItems / totalItems, 0, 1);
        else
            fraction = 0;

        var seconds = Math.Max(elapsed.TotalSeconds, 0.001);
        var speed = completed / seconds;
        TimeSpan? remaining = null;
        if (total > completed && speed > 0)
            remaining = TimeSpan.FromSeconds((total - completed) / speed);
        else if (total > 0 && completed >= total)
            remaining = TimeSpan.Zero;

        return new OperationProgress(
            fraction,
            message,
            completed,
            total,
            completedItems,
            totalItems,
            ratioPercent,
            completed > 0 ? speed : null,
            remaining,
            elapsed);
    }
}
