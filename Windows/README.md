# 不压缩包 Windows 版

Windows 版是独立的 .NET 8 WinUI 3 应用，通过当前用户的 Explorer 注册表动词唤起，不使用托盘、服务或启动项。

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

- WinUI 3 原生 Fluent 风格任务窗口，支持系统浅色/深色主题。
- 质量只显示“最快、快、较快、中、较好、好、很好、最好、超级、超载、极限”，不显示标准百分比。
- 每次膨胀随机抽取实际压缩率，标准与误差如下：

| 质量 | 标准压缩率 | 随机误差 |
|---|---:|---:|
| 最快 | 200.00% | ±25.00% |
| 快 | 300.00% | ±25.00% |
| 较快 | 400.00% | ±25.00% |
| 中 | 500.00% | ±25.00% |
| 较好 | 600.00% | ±25.00% |
| 好 | 700.00% | ±25.00% |
| 很好 | 800.00% | ±25.00% |
| 最好 | 900.00% | ±25.00% |
| 超级 | 1000.00% | ±25.00% |
| 超载 | 2000.00% | ±200.00% |
| 极限 | 10000.00% | ±1000.00% |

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

安装包输出到 `Windows\dist\NoCompress-Setup-1.3.0.exe`。

## GitHub Actions

`.github/workflows/windows.yml` 定义两台 GitHub 托管 Windows 机器：

1. `windows-2022` 测试机：构建 Core/CLI/SelfTest，运行 ZIP 兼容、11 档随机范围、暂停取消、注册表菜单和 WinUI 3 窗口自检。
2. `windows-latest` 构建机：发布 win-x64 自包含应用，使用 Inno Setup 生成 `.exe`，再静默安装、验证六个右键菜单键并静默卸载。

最终工件名：`NoCompress-Windows-x64-Setup`。

## Windows 11 新版右键菜单（1.3.0）

原生 C++ IExplorerCommand DLL + sparse MSIX 应用身份。新版菜单可能由系统归入“不压缩包”分组。文件和文件夹显示两个膨胀选项，ZIP 增加两个解膨选项；传统菜单保持兼容。没有新增常驻 UI 或开机启动项。

安装器以当前用户注册身份包；仅证书信任操作请求 UAC。身份包使用构建时临时生成的自签名代码签名证书，公钥加入 LocalMachine TrustedPeople，绝不加入 Root，不更改开发者模式。构建结束销毁私钥，安装器 EXE 仍无 Authenticode 签名。卸载先删除当前用户身份包，再在没有其他用户使用时移除本次证书信任。管理员取消或注册失败会明确报错，并将日志写入 `%LOCALAPPDATA%\NoCompress-shell-install.log`。

GitHub 的 Windows Server 测试覆盖原生 COM、可见性、包声明和安装卸载；它不能替代真实 Windows 11 桌面中新菜单的目视验证。

## WinUI 3（1.3.0）

任务窗口使用 Microsoft.UI.Xaml 原生控件、系统主题和 Mica 背景（系统不支持时回退）；不使用 WPF。删除输出命名说明、解膨还原百分比、额外文件计数提示和 ZIP 内项目行。功能与 ZIP 内容不变。

通过 Windows App SDK WinUI 1.8 稳定组件和 .NET 8 自包含部署，运行时随 EXE 安装包一起安装，无需用户另外安装框架。应用文件以目录部署，安装包依然是一个 EXE。

界面统一使用离线内嵌的 Noto Sans SC 精简可变字体（仅打包当前界面所需字符并改名 `NoCompress UI`），数字和拉丁字母使用系统 Segoe UI Variable；系统缺少新图标字体时使用可用的系统图标字体。精简字体在 GitHub Windows 构建机生成，原字体与 OFL 许可由固定地址及校验值核对。安装包仍为完全离线安装。
