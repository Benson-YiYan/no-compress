using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using NoCompress.Core;

var reportPath = args.Length >= 2 && args[0] == "--report" ? Path.GetFullPath(args[1]) : null;
var root = Path.Combine(Path.GetTempPath(), $"NoCompressSelfTest-{Guid.NewGuid():N}");
Directory.CreateDirectory(root);
Directory.CreateDirectory(Path.Combine(root, "src"));
Directory.CreateDirectory(Path.Combine(root, "out"));

var tests = new List<TestRecord>();
void Run(string name, Action test)
{
    try
    {
        test();
        tests.Add(new TestRecord(name, true, null));
        Console.WriteLine($"[PASS] {name}");
    }
    catch (Exception error)
    {
        tests.Add(new TestRecord(name, false, error.ToString()));
        Console.WriteLine($"[FAIL] {name}: {error.Message}");
    }
}

void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

string NewDirectory(string name)
{
    var path = Path.Combine(root, name);
    Directory.CreateDirectory(path);
    return path;
}

string WriteFile(string directory, string name, byte[] bytes)
{
    var path = Path.Combine(directory, name);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path, bytes);
    return path;
}

byte[] RandomBytes(int length)
{
    var data = new byte[length];
    new Random(20261218 + length).NextBytes(data);
    return data;
}

void AssertTreesEqual(string expectedRoot, string actualRoot)
{
    var expectedFiles = Directory.EnumerateFiles(expectedRoot, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(expectedRoot, path))
        .OrderBy(value => value, StringComparer.Ordinal)
        .ToList();
    var actualFiles = Directory.EnumerateFiles(actualRoot, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(actualRoot, path))
        .OrderBy(value => value, StringComparer.Ordinal)
        .ToList();
    Assert(expectedFiles.SequenceEqual(actualFiles), "文件列表不一致。");
    foreach (var relative in expectedFiles)
    {
        var expected = File.ReadAllBytes(Path.Combine(expectedRoot, relative));
        var actual = File.ReadAllBytes(Path.Combine(actualRoot, relative));
        Assert(expected.AsSpan().SequenceEqual(actual), $"文件内容不一致：{relative}");
    }
    var expectedDirs = Directory.EnumerateDirectories(expectedRoot, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(expectedRoot, path))
        .OrderBy(value => value, StringComparer.Ordinal)
        .ToList();
    var actualDirs = Directory.EnumerateDirectories(actualRoot, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(actualRoot, path))
        .OrderBy(value => value, StringComparer.Ordinal)
        .ToList();
    Assert(expectedDirs.SequenceEqual(actualDirs), "文件夹结构不一致。");
}

try
{
    Run("十一档质量名称、标准与误差范围", () =>
    {
        var expected = new (string Name, int Percent, double Jitter)[]
        {
            ("最快", 200, 25), ("快", 300, 25), ("较快", 400, 25), ("中", 500, 25),
            ("较好", 600, 25), ("好", 700, 25), ("很好", 800, 25), ("最好", 900, 25),
            ("超级", 1000, 25), ("超载", 2000, 200), ("极限", 10000, 1000),
        };
        Assert(InflationQualities.All.Count == expected.Length, "质量档位数量不正确。");
        for (var index = 0; index < expected.Length; index++)
        {
            var quality = InflationQualities.All[index];
            Assert(InflationQualities.Name(quality) == expected[index].Name, "质量名称不正确。");
            Assert(InflationQualities.Percent(quality) == expected[index].Percent, "质量标准不正确。");
            Assert(InflationQualities.Jitter(quality) == expected[index].Jitter, "质量误差不正确。");
            Assert(InflationQualities.Matching(expected[index].Percent) == quality, "质量反向匹配不正确。");
        }
    });

    Run("压缩率显示最多两位小数", () =>
    {
        Assert(ByteFormat.Ratio(157.126) == "157.13%", ByteFormat.Ratio(157.126));
        Assert(ByteFormat.Ratio(160) == "160%", ByteFormat.Ratio(160));
        Assert(ByteFormat.Ratio(1000.129) == "1000.13%", ByteFormat.Ratio(1000.129));
        Assert(ByteFormat.Ratio(null) == "∞", "空压缩率显示错误。");
    });

    Run("输出名替换后缀且不出现膨胀包三个字", () =>
    {
        var src = NewDirectory("names-src");
        var output = NewDirectory("names-out");
        var text = WriteFile(src, "小.txt", "hello"u8.ToArray());
        var archive = WriteFile(src, "a.tar.gz", "nested"u8.ToArray());
        var hidden = WriteFile(src, ".hidden", "dot"u8.ToArray());
        var folder = Path.Combine(src, "资料夹");
        Directory.CreateDirectory(folder);
        WriteFile(folder, "内容.txt", "folder"u8.ToArray());
        File.WriteAllBytes(Path.Combine(output, "小.zip"), [1, 2, 3]);

        var r1 = ZipInflator.Inflate(text, output, 500, 25);
        var r2 = ZipInflator.Inflate(archive, output, 500, 25);
        var r3 = ZipInflator.Inflate(hidden, output, 500, 25);
        var r4 = ZipInflator.Inflate(folder, output, 500, 25);
        Assert(Path.GetFileName(r1.OutputPath) == "小 (2).zip", Path.GetFileName(r1.OutputPath));
        Assert(Path.GetFileName(r2.OutputPath) == "a.tar.zip", Path.GetFileName(r2.OutputPath));
        Assert(Path.GetFileName(r3.OutputPath) == ".hidden.zip", Path.GetFileName(r3.OutputPath));
        Assert(Path.GetFileName(r4.OutputPath) == "资料夹.zip", Path.GetFileName(r4.OutputPath));
        Assert(!Directory.EnumerateFiles(output).Any(path => path.Contains("膨胀包")), "输出名出现了膨胀包。");
    });

    Run("膨胀包可被 .NET 标准 ZIP 与自带解膨原样打开", () =>
    {
        var src = NewDirectory("standard-src");
        var content = RandomBytes(256 * 1024 + 17);
        var file = WriteFile(src, "plain.txt", content);
        var outDir = NewDirectory("standard-out");
        var result = ZipInflator.Inflate(file, outDir, 500, 0);
        using (var archive = ZipFile.OpenRead(result.OutputPath))
        {
            Assert(archive.Entries.Count == 1, "ZIP 条目数不是 1。");
            Assert(archive.Entries[0].FullName == "plain.txt", "ZIP 内文件名变了。");
            using var stream = archive.Entries[0].Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            Assert(copy.ToArray().AsSpan().SequenceEqual(content), "ZIP 内内容不一致。");
        }
        var standardExtract = NewDirectory("standard-extract");
        ZipFile.ExtractToDirectory(result.OutputPath, standardExtract);
        Assert(File.ReadAllBytes(Path.Combine(standardExtract, "plain.txt")).AsSpan().SequenceEqual(content),
            ".NET 标准解压内容不一致。");
        var ownExtract = NewDirectory("standard-own-extract");
        var extracted = ZipExtractor.Extract(result.OutputPath, ownExtract);
        Assert(extracted.EntryCount == 1 && extracted.OutputPaths.Count == 1, "自带解膨结果异常。");
        Assert(File.ReadAllBytes(extracted.OutputPaths[0]).AsSpan().SequenceEqual(content), "自带解膨内容不一致。");
        Assert(result.AddedEntryCount == 0, "膨胀包不应新增条目。");
    });

    Run("文件夹往返与 Deflate 普通 ZIP 解膨", () =>
    {
        var folder = Path.Combine(NewDirectory("folder-src"), "资料夹");
        Directory.CreateDirectory(Path.Combine(folder, "子目录", "空目录"));
        WriteFile(folder, "中文 文件名.txt", RandomBytes(32_000));
        WriteFile(folder, ".hidden", "隐藏"u8.ToArray());
        WriteFile(folder, Path.Combine("子目录", "data.bin"), RandomBytes(50_000));
        var inflated = ZipInflator.Inflate(folder, NewDirectory("folder-inflated"), 600, 0);
        var restoreDir = NewDirectory("folder-restore");
        var restored = ZipExtractor.Extract(inflated.OutputPath, restoreDir);
        Assert(restored.OutputPaths.Count == 1, "自带解膨输出数量错误。");
        AssertTreesEqual(folder, restored.OutputPaths[0]);

        var deflatedZip = Path.Combine(root, "deflated.zip");
        ZipFile.CreateFromDirectory(folder, deflatedZip, CompressionLevel.Optimal, includeBaseDirectory: true);
        var deflatedOut = NewDirectory("deflated-out");
        var deflatedResult = ZipExtractor.Extract(deflatedZip, deflatedOut);
        Assert(deflatedResult.OutputPaths.Count == 1, "Deflate 解膨输出数量错误。");
        AssertTreesEqual(folder, deflatedResult.OutputPaths[0]);
    });

    Run("暂停、继续、取消与临时文件清理", () =>
    {
        using (var control = new OperationControl())
        {
            control.Pause();
            var pausedTask = Task.Run(() => control.Checkpoint());
            Thread.Sleep(120);
            Assert(!pausedTask.IsCompleted, "暂停后仍然继续执行。");
            control.Resume();
            Assert(pausedTask.Wait(2000), "继续后没有恢复。");
            control.Pause();
            var cancelTask = Task.Run(() =>
            {
                try
                {
                    control.Checkpoint();
                    return false;
                }
                catch (OperationCanceledException)
                {
                    return true;
                }
            });
            Thread.Sleep(50);
            control.Cancel();
            Assert(cancelTask.Wait(2000) && cancelTask.Result, "暂停时取消没有生效。");
        }

        var bigBytes = RandomBytes(8 * 1024 * 1024);
        var bigFile = WriteFile(NewDirectory("pause-src"), "big.bin", bigBytes);
        var pauseOut = NewDirectory("pause-out");
        using (var pausedControl = new OperationControl())
        {
            pausedControl.Pause();
            var inflateTask = Task.Run(() => ZipInflator.Inflate(bigFile, pauseOut, 200, 0, pausedControl));
            Thread.Sleep(150);
            Assert(!inflateTask.IsCompleted, "膨胀任务在暂停状态完成了。");
            pausedControl.Resume();
            Assert(inflateTask.Wait(15_000), "继续后膨胀任务未完成。");
            Assert(File.Exists(inflateTask.Result.OutputPath), "继续后没有输出。");
        }

        var cancelOut = NewDirectory("cancel-out");
        using (var cancelledControl = new OperationControl())
        {
            cancelledControl.Cancel();
            var threw = false;
            try { ZipInflator.Inflate(bigFile, cancelOut, 200, 0, cancelledControl); }
            catch (OperationCanceledException) { threw = true; }
            Assert(threw, "取消没有抛出 OperationCanceledException。");
            Assert(!Directory.EnumerateFileSystemEntries(cancelOut).Any(), "取消后残留了输出或临时文件。");
        }
    });

    Run("十一档随机误差范围", () =>
    {
        var source = WriteFile(NewDirectory("random-src"), "random.bin", RandomBytes(4200));
        foreach (var quality in InflationQualities.All)
        {
            const int count = 8;
            var jitter = InflationQualities.Jitter(quality);
            var output = NewDirectory($"random-out-{(int)quality}");
            var values = new List<double>();
            for (var index = 0; index < count; index++)
            {
                var result = ZipInflator.Inflate(
                    source,
                    output,
                    InflationQualities.Percent(quality),
                    jitter);
                values.Add(result.RatioPercent!.Value);
            }
            var standard = InflationQualities.Percent(quality);
            Assert(values.All(value => value >= standard - jitter - 0.01 && value <= standard + jitter + 0.01),
                $"{InflationQualities.Name(quality)}超出范围：{values.Min():0.##}..{values.Max():0.##}");
            Assert(values.Distinct().Count() > 1, $"{InflationQualities.Name(quality)}没有随机变化。");
        }
    });

    Run("Windows 右键菜单注册表安装与清理", () =>
    {
        var fakeExe = Path.Combine(root, "NoCompress.exe");
        ContextMenuInstaller.Install(fakeExe);
        try
        {
            foreach (var relative in ContextMenuInstaller.VerbKeys)
            {
                using var key = Registry.CurrentUser.OpenSubKey($@"{ContextMenuInstaller.Root}\{relative}");
                Assert(key is not null, $"缺少注册表键：{relative}");
                Assert(key!.GetValue("MUIVerb") is string label && label.Length > 0, $"菜单文字缺失：{relative}");
                using var command = key.OpenSubKey("command");
                var value = command?.GetValue("") as string;
                Assert(value?.Contains(fakeExe, StringComparison.OrdinalIgnoreCase) == true,
                    $"命令路径缺失：{relative}");
                Assert(value?.Contains("%1", StringComparison.Ordinal) == true, $"命令缺少 %1：{relative}");
            }
            var zipTo = Registry.CurrentUser.OpenSubKey(
                $@"{ContextMenuInstaller.Root}\SystemFileAssociations\.zip\shell\NoCompressExtractTo");
            Assert(zipTo?.GetValue("MUIVerb") as string == "解膨到……", "ZIP 解膨到菜单文字错误。");
            var zipHere = Registry.CurrentUser.OpenSubKey(
                $@"{ContextMenuInstaller.Root}\SystemFileAssociations\.zip\shell\NoCompressExtractHere");
            Assert(zipHere?.GetValue("MUIVerb") as string == "解膨到当前文件夹", "ZIP 解膨到当前文件夹文字错误。");
        }
        finally
        {
            ContextMenuInstaller.Uninstall();
        }
        Assert(ContextMenuInstaller.VerbKeys.All(relative =>
            Registry.CurrentUser.OpenSubKey($@"{ContextMenuInstaller.Root}\{relative}") is null),
            "卸载后仍残留菜单注册表键。");
    });
}
finally
{
    try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    catch { /* best effort */ }
}

var ok = tests.All(test => test.Ok);
var report = new
{
    ok,
    passed = tests.Count(test => test.Ok),
    failed = tests.Count(test => !test.Ok),
    timestampUtc = DateTimeOffset.UtcNow,
    tests,
};
if (reportPath is not null)
{
    Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
    File.WriteAllText(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
}
Console.WriteLine($"SELFTEST {(ok ? "PASS" : "FAIL")}: {report.passed} passed, {report.failed} failed");
return ok ? 0 : 1;

sealed record TestRecord(string Name, bool Ok, string? Error);
