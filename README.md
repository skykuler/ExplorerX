# ExplorerX

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-8.0-blueviolet)](https://dotnet.microsoft.com/download/dotnet/8.0)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-blue)](README.md)

> 一款快速、多标签、现代化的 Windows 文件管理器。
> 本项目 fork 自 [DearVa/ExplorerEx](https://github.com/DearVa/ExplorerEx)（MIT License），在其基础上进行了大规模的性能修复、渲染优化与界面现代化改造。

<p align="center"><i>（此处放一张你自己的截图：主窗口浅色 / 深色主题）</i></p>

---

## 这是什么

ExplorerX 是一个用 **C# / WPF / .NET 8** 编写的 Windows 桌面文件管理器，主打**多标签页**与**分屏浏览**：

- **多标签页**：像浏览器一样在一个窗口里打开任意多个文件夹，标签可拖拽、可固定、可休眠省内存
- **分屏**：把标签拖出来即可分成左右两栏，双栏可同步浏览
- **快速预览**：选中图片 / 文本 / 音频 / 视频 / Office / PDF，即可在侧边预览，无需打开外部程序
- **书签收藏**：把常用文件夹（甚至文件）钉到侧栏，支持分组
- **批量重命名 / 压缩解压 / 拖拽落点提示 / 右键 Shell 完整菜单**
- **深浅双主题 + 强调色自定义**（跟随系统强调色或手动选色）

## 本 fork 相对上游的增强

> 上游 [DearVa/ExplorerEx](https://github.com/DearVa/ExplorerEx) 已归档（MIT）；本仓库在其 1.3.9 源码基础上持续迭代（v1.2.x → v1.4.x），并推出界面现代化改版（v0.1 → v0.4）。

### 稳定性与性能（一轮 75 项的全量代码审计修复）
- COM 生命周期修复：右键菜单不再慢性泄漏 Shell COM 引用计数
- 修复分屏/多窗口下命令作用到错误窗格的问题；统一"焦点窗格优先"
- 修复 Shift+点击越界崩溃、列表选中与虚拟化的同步、多屏窗口命中
- 文件监视器（watcher）写入路径 O(1) 化 + 风暴合并，大批量文件操作不再卡 UI
- 图标/缩略图管线优化（缓存、高质量缩放、SVG 后台解析）
- 异步日志、目录加载代次防竞态、UI 异常全面隔离（不再因个别异常整个退出）

### 文字与渲染（ClearType 全面恢复）
- 定位并移除了让整窗文字退化为灰度抗锯齿的两处根因（窗口玻璃合成、圆角 OpacityMask 离屏渲染）
- 文字恢复 ClearType 子像素渲染，观感对齐系统资源管理器

### 界面现代化
- Win11 Fluent 配色（浅色冷灰蓝 / 深色三层次）+ **Accent 强调色系统**（新建按钮、选中态指示条、悬停淡底随强调色全局联动）
- 圆角规范（卡片 8px / 控件 4px）、标题栏按钮 Win11 化、侧栏抽屉按钮（一键收起磁盘面板）
- 全局字体栈 `Segoe UI Variable Text / Microsoft YaHei UI`

### 工程与依赖
- .NET 6 → **.NET 8**（TFM `net8.0-windows`，`rollForward: Major` 兼容 .NET 9/10 运行时）
- 依赖安全更新：Microsoft.Data.Sqlite 6.0.36 + SQLitePCLRaw 2.1.14（内含 SQLite 3.54）、Lib.Harmony 2.4.3
- 单元测试 401 例全绿；`Harmony` 拖放补丁在 .NET 9+ 提供内置降级路径

## 系统要求

- Windows 10 (1903+) 或 Windows 11
- [.NET Desktop Runtime 8.0](https://dotnet.microsoft.com/download/dotnet/8.0)（若机器只有 .NET 9/10 运行时也能运行，程序会自动向上滚动版本）

## 快速开始

### 方式一：下载编译好的版本
前往 [Releases](../../releases) 页面下载最新版压缩包，解压后直接运行 `ExplorerX.exe`（绿色免安装）。

### 方式二：从源码构建

```powershell
# 需要 .NET SDK 8.0 或更高版本（https://dotnet.microsoft.com/download）
git clone https://github.com/skykuler/ExplorerX.git
cd ExplorerX

# 还原 + 编译
dotnet build ExplorerX.sln -c Release

# 生成发布产物（输出在 ExplorerX\bin\Release\net8.0-windows\win-x64\publish\）
dotnet publish ExplorerX\ExplorerX.csproj -c Release -r win-x64 --self-contained false

# 运行单元测试（401 例）
dotnet test ExplorerX.sln
```

也可以直接双击根目录的 `Build.cmd`（内部执行 publish 命令）。

## 项目结构

```
ExplorerX/            主程序（Views 界面层、ViewModels 状态、Models 数据、
                      Shell32 Win32/Shell 互操作、Utils 工具、Database 视图持久化）
ExplorerX.Tests/      xUnit 单元测试
External/HandyControl 内嵌 UI 控件库源码（MIT）
External/SVGImage     内嵌 SVG 渲染库源码（MIT，本仓库内改名 SharpSvgImage）
Assets/               图标与默认配置
```

> 源码内注释以中文为主，关键修复均标注了版本号与问题编号（如 `v1.4.7（PF-031）`），便于追溯。

## 参与开发

欢迎 Issue 与 PR：
1. 提交 Issue 请附上复现步骤与截图（如有日志 `Data\app.log` 更好）
2. 改动请保持最小化原则，并同步运行 `dotnet test`
3. 提交信息建议格式：`[模块] 一句话说明`，例如 `[FileListView] 修复框选越界`

## 许可证

本项目基于 **MIT License** 发布（继承自上游 [DearVa/ExplorerEx](https://github.com/DearVa/ExplorerEx)）。
使用到的第三方组件及其许可证见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

## 致谢

- [DearVa/ExplorerEx](https://github.com/DearVa/ExplorerEx) —— 上游项目（MIT，已归档）
- [HandyControl](https://github.com/HandyOrg/HandyControl) —— WPF 控件库
- [DotNetProjects.SVGImage](https://github.com/dotnetprojects/SVGImage) —— SVG 渲染
- Windows 11 Fluent Design —— 界面设计参考
