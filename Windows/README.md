# 不压缩包 Windows 版

Windows 版是独立的 .NET 8 WPF 应用，通过当前用户的 Explorer 注册表动词唤起，不使用托盘、服务或启动项。

## 右键菜单

- 任意文件：膨胀到……、膨胀到当前文件夹
- 文件夹：膨胀到……、膨胀到当前文件夹
- `.zip`：额外出现解膨到……、解膨到当前文件夹，同时保留膨胀两项

所有快捷菜单命令都指向：

```text
NoCompress.exe --action <mode> "%1"
```

没有参数启动时直接退出，不创建窗口。

## 界面与任务控制

- WPF 原生 Windows 风格任务窗口，支持系统浅色/深色主题。
- 质量只显示“最快、较快、中、高、极高、最高”，不显示百分比。
- 每次膨胀随机抽取实际压缩率：极高为 200% ±5 个百分点，最高为 1000% ±100.00 个百分点。
- 显示当前压缩率（最多 2 位小数）、剩余时间、已用时间、速度、项目和字节进度。
- 支持暂停、继续、取消；取消会清理临时文件。
- 输出文件名只替换最后一个扩展名为 `.zip`，重名使用 `(2)`、`(3)`。
- 解膨支持 Store 与 Deflate，带 CRC、路径越界检查、暂存目录和失败回滚。

## 本地构建（Windows）

```powershell
dotnet build .\src\NoCompress.App\NoCompress.App.csproj -c Release
dotnet run --project .\src\NoCompress.SelfTest\NoCompress.SelfTest.csproj -c Release -- --report .\evidence\selftest.json
powershell -File .\installer\build_installer.ps1
```

安装包输出到 `Windows\dist\NoCompress-Setup-1.0.0.exe`。

## GitHub Actions

`.github/workflows/windows.yml` 定义两台 GitHub 托管 Windows 机器：

1. `windows-2022` 测试机：构建 Core/CLI/SelfTest，运行 ZIP 兼容、随机范围、暂停取消、注册表菜单和 WPF 窗口自检。
2. `windows-latest` 构建机：发布 win-x64 自包含单文件应用，使用 Inno Setup 生成 `.exe`，再静默安装、验证六个右键菜单键并静默卸载。

最终工件名：`NoCompress-Windows-x64-Setup`。
