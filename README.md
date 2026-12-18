# 不压缩包

一个给 macOS 用的反方向 ZIP 工具：只膨胀，不添菜。

## 它做什么

- Finder 右键任意文件或文件夹，会出现两个独立菜单项：
  - **膨胀到……**：选择保存文件夹，并选择膨胀质量。
  - **膨胀到当前文件夹**：选择膨胀质量后，直接在原物旁边生成膨胀包。
- 右键 `.zip` 时，还会出现：
  - **解膨到……**
  - **解膨到当前文件夹**
- 膨胀包是一个真正的 `.zip`，可以继续膨胀膨胀包，也可以交给 Archive Utility、`unzip`、`ditto`、`bsdtar` 等标准工具解压。
- 输出文件只把原文件名最后一个扩展名替换为 `.zip`，不添加“膨胀包”三个字。例如 `小.txt → 小.zip`、`a.tar.gz → a.tar.zip`、文件夹 `资料夹 → 资料夹.zip`；若目标已存在则使用 `小 (2).zip`、`小 (3).zip`。
- 应用是 `LSUIElement` 触发器，不常驻 Dock，也不在启动时开窗口。只有点击右键菜单里的动作，才会显示“正在膨胀”或“正在解膨”任务窗口。

## 膨胀质量和随机误差

任务窗口里的质量选择只显示六个名字：**最快、较快、中、高、极高、最高**，不显示内部百分比。

每个质量档位在代码里有一个标准压缩率；原 200% 档现名为“极高”，随机误差 ±5 个百分点。新增“最高”档标准为 1000%，随机误差 ±100.00 个百分点。界面只展示这一次实际抽到的压缩率，且最多保留 2 位小数。

> 极小文件有一个物理下限：ZIP 的本文件头、中央目录和 ZIP64 尾记录本身就要占几百字节。若文件小到连最小合法 ZIP 都已经超过该档位的标准上限，就无法再把它缩回误差范围内，只能输出最小合法膨胀包；约 1 KB 及以上的普通文件会落在对应档位的误差范围内。

## 为什么 ZIP 还能正常解压

工具以 Store（不压缩）方式写入原始文件和文件夹，并把额外体积放进 ZIP64 End of Central Directory 的 extensible data sector。标准 ZIP 读取器会忽略这个扇区，所以：

- ZIP 中央目录里的条目数、文件名和内容都只来自你选的原物。
- 解压后不会多出占位文件。
- 目标大小是在保持文件数据原样的前提下，用合法的 ZIP64 扩展区补出来的。
- 为了兼容会顺序扫描记录的 macOS `ditto`，膨胀区前部带有一组符合 ZIP64 规范的引导尾记录；规范读取器会按记录长度跳过整块膨胀区，并读取文件末尾真正的 ZIP64 尾记录。

膨胀与解膨都支持。

- 实时进度条、百分比
- 当前压缩率（最多 2 位小数）
- 剩余时间、已用时间、处理速度
- 已完成字节数、项目计数
- 暂停 / 继续
- 取消并清理未完成的临时文件

## 本地构建与安装

```bash
bash Scripts/build.sh
```

产物是 `build/不压缩包.app`，包含通用二进制（arm64 + x86_64）和 Finder Sync 扩展。

当前电脑已安装到 `/Applications/不压缩包.app`，并启用扩展 `com.benson.nocompress.finder`。

## 生成安装包

```bash
bash Scripts/package.sh
```

产物在 `dist/不压缩包-1.0.0.pkg`。安装包会把应用放进 `/Applications`，并在安装后脚本里为当前登录用户注册、启用 Finder 扩展。

> 本安装包使用本地临时签名，没有 Apple Developer ID，也没有经过 Apple 公证。发送给别人后，首次安装或运行可能会被 Gatekeeper 拦一次，需要在“系统设置 → 隐私与安全性”中允许。这是系统安全机制，不应当也不会被绕过。

## 卸载

1. 退出正在运行的“不压缩包”任务窗口。
2. 在“系统设置 → 通用 → 登录项与扩展 → Finder 扩展”里关闭“不压缩包 Finder 菜单”。
3. 删除 `/Applications/不压缩包.app`。

## 源码结构

- `Sources/ZIPWriter.swift`：Store ZIP / ZIP64 写入器、膨胀区、暂停/取消检查点。
- `Sources/Extractor.swift`：ZIP 解析与解膨（Store + Deflate）、CRC 校验、安全路径检查、临时目录原子回滚。
- `Sources/TaskControl.swift`：任务控制、进度与 ETA 计算。
- `Sources/AppModel.swift`：质量档位、Finder 请求、任务队列和原生选择面板。
- `Sources/ContentView.swift`：macOS 原生任务窗口。
- `FinderExtension/FinderExtension.swift`：Finder Sync 右键菜单。
- `Scripts/build.sh`、`Scripts/package.sh`：构建和安装包脚本。
- `Resources/Installer/`：安装器欢迎页和 Distribution 配置。
