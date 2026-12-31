<div align="center">

# ExplorerX

**像浏览器一样管理你的文件**

多标签页 · 双栏分屏 · 疾速预览 · 超级收藏夹 · Windows 11 Fluent 界面

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4)](https://dotnet.microsoft.com/download/dotnet/8.0)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D4)](../../releases)
[![Tests](https://img.shields.io/badge/tests-401%20passing-brightgreen)](ExplorerX.Tests)

</div>

---

## 为什么再造一个“资源管理器”？

Windows 自带的资源管理器什么都有，唯独少了效率：打开大目录要转圈、没有标签页、不能分屏、复制大文件时界面卡住……一天在七八个文件夹之间来回切换，它总差那么一口气。

**ExplorerX** 是一个用 **C# / WPF / .NET 8** 打造的多标签文件管理器。它保留了 Windows 资源管理器的全部肌肉记忆——右键菜单、拖放、地址栏、详细信息视图……同时把你真正想要的那些东西补齐了。

> 本项目 fork 自 [**DearVa/ExplorerEx**](https://github.com/DearVa/ExplorerEx)（MIT License，300+ Star）。
> 原作者曾自述：写它时“还不懂依赖注入与 MVVM”，代码组织日渐难维护，于是项目归档停工。本仓库在其 1.3.9 源码基础上完成了一轮**深度重构与加固**（75 项代码审计修复），并换上一套全新的 **Win11 Fluent** 界面。

<p align="center"><i>（此处放截图：主窗口浅色 / 深色主题）</i></p>

---

## 你会喜欢它的理由

| | 特性 | 说明 |
|---|---|---|
| 🗂️ | **多标签页** | 像浏览器一样开标签。拖拽、右键固定，不常用的固定标签**自动休眠**释放内存 |
| 🪟 | **双栏分屏** | 把标签拖出来就是分屏，像 VS Code 一样。整理归档、对照拷贝效率翻倍 |
| ⚡ | **疾速预览** | 图片、文本、音乐、视频选中即看（空格悬停预览 / 预览窗格），翻图如流水 |
| ⭐ | **超级收藏夹** | 文件夹甚至单个文件都能收藏，支持备注、分类、嵌套——比“快捷访问”强一整个量级 |
| 🎨 | **Win11 Fluent 颜值** | 浅/深双主题 + **全局 Accent 强调色系统** + 圆角规范与微动效 |
| 🛠️ | **全能文件操作** | 完整的 Windows Shell 右键菜单、批量重命名、zip 压缩/解压、7 种视图、排序与分组 |
| 🔌 | **用着顺手** | 每个文件夹记住自己的视图与排序；`F5` 刷新；新建文件夹自动进入重命名，打字即改名 |
| 🧩 | **折腾友好** | 可选的窗口背景图、强调色随时切换、侧栏抽屉一键收起，专注沉浸 |

---

## 站在前人肩膀上：我们重构/优化了什么

### 🩺 稳定性：一轮 75 项全量代码审计

对核心状态机、Shell 互操作、并发与渲染路径逐行审计并修复 75 项缺陷，代表性几处：

- **COM 引用计数泄漏** —— 每次右键菜单不再漏 `IContextMenu`/`IShellFolder` 引用，长开不累
- **分屏 / 多窗口命令错窗格** —— 统一“焦点窗格优先”语义：打开、新建标签、粘贴、重命名、压缩都作用到正确的窗格
- **崩溃与越界** —— Shift 点击陈旧索引越界、多显示器负坐标溢出、Ctrl+I 反选与虚拟化脱节、异常逃逸导致整进程退出等
- **文件监视器（Watcher）风暴** —— 写入路径 O(1) 化 + 积压队列合并，批量拷入上千文件时 UI 不再被按住

### ⚡ 性能与响应速度

- 图标 / 缩略图管线：缓存策略、SVG 后台解析并冻结、高质量缩放、懒加载，切换视图秒开
- 目录加载：代次防竞态、实时排序修复、名称列宽自适应提速
- 日志系统：从“每行同步写盘”改为后台队列批量异步写入
- 预览切换与框选：不再阻塞 UI 线程，长列表滚动/框选更跟手

### ✍️ 文字渲染：把 ClearType 找回来

排查发现整窗文字被 WPF 静默降级成了灰度抗锯齿——两处根因（窗口玻璃合成、圆角 `OpacityMask` 离屏渲染）。修复后**全界面恢复 ClearType 子像素渲染**，笔画更锐利、观感对齐系统原生窗口，护眼一整天。

### 🎨 界面现代化

- **Win11 Fluent 配色**：浅色冷灰蓝底 + 纯白卡片；深色三层灰蓝 + 霓虹青蓝强调色
- **Accent 强调色系统**：新建按钮渐变、选中指示条、悬停淡底、地址栏焦点边——全局随配色一键联动
- 圆角规范（卡片 8px / 控件 4px）、Win11 风格标题栏按钮、窗口顶缘 accent 光带、hover 微动效
- **侧栏抽屉按钮**：一键把左侧磁盘面板收起到 50px 图标条，再点图标拉回原宽度（记住状态）

### 🔧 体验修复

- **F5 刷新**当前焦点窗格（此前全项目从未绑定过这个键）
- **新建文件夹后自动进入重命名**：直接打字即可改名，Enter 确认 / Esc 保留默认名（完全对齐资源管理器）
- 修复标签右键命令（复制标签页 / 移动到新窗口 / 分屏）静默失效、固定与取消固定菜单同时显示等
- 分屏双栏的图标、缩略图、预览全面联通；标签可拖到分屏窗格

### 📦 工程化

- 升级 **.NET 8**（`net8.0-windows`，`rollForward: Major` 兼容 .NET 9/10 运行时）
- 依赖安全更新：Microsoft.Data.Sqlite 6.0.36 + SQLitePCLRaw 2.1.14（内含 SQLite 3.54）、Lib.Harmony 2.4.3
- **401 条 xUnit 单元测试**全绿，核心逻辑可回归；.NET 9+ 下拖放自动走内置降级路径

---

## 功能一览

| 类别 | 能力 |
|---|---|
| 浏览 | 多标签 / 分屏 / 地址栏面包屑 / 前进后退向上 / 侧栏磁盘树（可收起） / 7 种视图（大·中·小图标、列表、详细信息、平铺、内容）/ 排序与分组 / 列宽记忆 |
| 预览 | 图片、文本、音频、视频快速预览；文本编码识别（UTF-8/16/32、ANSI/GBK）；空格悬停预览 |
| 文件操作 | 复制 / 剪切 / 粘贴 / 删除（回收站）/ 内联重命名 / 新建（文件夹·文本文档·ShellNew 类型）/ 批量重命名 / 拖放复制移动 / zip 压缩解压 / 属性 |
| 系统集成 | 完整 Shell 右键菜单 / 系统图标与缩略图 / 单实例转发与多开（`-m`）/ 系统托盘 |
| 个性化 | 浅/深主题 / 任意强调色 / 窗口材质设置 / 背景图 / 视图与窗口状态持久化 |
| 快捷键 | `F5` 刷新 · `F2` 重命名 · `Enter` 打开 · `Delete` 删除 · `Ctrl+W` 关闭标签 · `Ctrl+A/C/X/V` 全选/复制/剪切/粘贴 · `Ctrl+I` 反选 · `Alt+←/→/↑` 后退/前进/上级 |

## 快速开始

### 下载即用（推荐）

到 [**Releases**](../../releases) 下载 `ExplorerX_v0.4.0-win-x64.zip`，解压后运行 `ExplorerX_v0.4.exe`，绿色免安装。

- **系统要求**：Windows 10 (1903+) / Windows 11，x64
- **运行时**：.NET Desktop Runtime 8.0；机器上只有 .NET 9 / 10 也能自动向上兼容

### 从源码构建

```powershell
git clone https://github.com/skykuler/ExplorerX.git
cd ExplorerX

dotnet build ExplorerX.sln -c Release
# 生成发布产物（输出到 ExplorerX\bin\Release\net8.0-windows\win-x64\publish\）
dotnet publish ExplorerX\ExplorerX.csproj -c Release -r win-x64 --self-contained false

# 跑单元测试（401 例）
dotnet test ExplorerX.sln
```

> 需要 [.NET SDK 8.0+](https://dotnet.microsoft.com/download)。也可直接双击根目录的 `Build.cmd`。

## 项目结构

```
ExplorerX/            主程序
  Views/              窗口与自绘控件（文件列表、标签栏、分屏、预览、设置、批量重命名…）
  ViewModels/         标签页状态机（FileTabViewModel）
  Models/             文件/文件夹/压缩包条目、视图排序分组模型
  Shell32/ Win32/     P/Invoke 与 COM 互操作（Shell 图标、右键菜单、缩略图、拖放、剪贴板…）
  Utils/ Database/    工具类、SQLite 视图持久化、异步日志
ExplorerX.Tests/      xUnit 单元测试（401 例）
External/HandyControl 内嵌 UI 控件库（MIT）
External/SVGImage     内嵌 SVG 渲染库（MIT）
docs/                 文档与上游原作 README 存档
```

源码注释以中文为主，关键修复标注了版本号与问题编号（如 `v1.4.7（PF-031）`），方便追溯来龙去脉。

## 参与贡献

欢迎 Issue 和 PR：

1. 提交 Issue 请附复现步骤与截图（有 `Data\app.log` 更好）；
2. 原则上一个 PR 解决一件事，改完请跑 `dotnet test`；
3. 提交信息建议 `[模块] 一句话说明`，例如 `[FileListView] 修复框选越界`。

## 常见问题

- **内存占用为什么比原生程序高？** 程序跑在 .NET + WPF 上，框架自身有约 200MB 的渲染/运行时基线（空 WPF 窗口就占 57MB）。已在图标缓存、缩略图、日志等应用层做过优化。
- **上游原作者还维护吗？** [DearVa/ExplorerEx](https://github.com/DearVa/ExplorerEx) 已于 2023 年底归档（只读）。本仓库在其基础上独立演进。
- **需要装 .NET 8 吗？** 装有 .NET 9 / 10 运行时的机器可以直接运行，不用另装。

## 许可证与致谢

本项目基于 **MIT License** 发布（继承自上游 [DearVa/ExplorerEx](https://github.com/DearVa/ExplorerEx)）。第三方组件声明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

- [DearVa/ExplorerEx](https://github.com/DearVa/ExplorerEx) —— 上游项目（MIT，已归档）
- [HandyControl](https://github.com/HandyOrg/HandyControl) —— WPF 控件库
- [DotNetProjects.SVGImage](https://github.com/dotnetprojects/SVGImage) —— SVG 渲染
- Windows 11 Fluent Design —— 界面设计参考

---

## English

**ExplorerX** is a fast, multi-tabbed file manager for Windows 10/11, built with C# / WPF / .NET 8.
It is a deeply refactored fork of [DearVa/ExplorerEx](https://github.com/DearVa/ExplorerEx) (MIT, archived) with 75 audit fixes, restored ClearType text rendering, a Fluent-style modern UI, and 401 passing unit tests.

Features: multi-tabbed browsing, split view, quick preview (images/text/audio/video), super bookmarks, batch rename, zip support, full Windows Shell context menu integration, and a customizable Fluent theme with accent colors.
