# THIRD-PARTY NOTICES（第三方组件声明）

本项目（ExplorerX，MIT License）包含或依赖以下第三方组件。
各组件均以允许再分发的许可证发布，相应的版权与许可声明在此保留。

---

## 内嵌源码（随本仓库一起分发）

### 1. ExplorerEx（上游项目，本仓库 fork 后更名为 ExplorerX）
- 来源：https://github.com/DearVa/ExplorerEx
- 许可证：MIT License
- 版权：Copyright (c) 2022 Dear.Va
- 说明：本仓库为上游的 fork 深度定制版；上游 LICENSE 全文保留于本仓库根目录 `LICENSE` 文件。

### 2. HandyControl（WPF 控件库，内嵌源码 `External/HandyControl`）
- 来源：https://github.com/HandyOrg/HandyControl
- 许可证：MIT License
- 版权：Copyright (c) HandyOrg
- 说明：为适配本项目做过少量修改（主题色值、菜单圆角、滚动条样式等），修改同样遵循 MIT。

### 3. DotNetProjects.SVGImage（SVG 渲染库，内嵌源码 `External/SVGImage`，程序集名 SharpSvgImage）
- 来源：https://github.com/dotnetprojects/SVGImage
- 许可证：MIT License（PackageLicenseExpression: MIT）
- 版权：Copyright 2020 DotNetProjects

---

## NuGet 依赖（运行时）

| 组件 | 版本 | 许可证 | 版权/作者 |
|---|---|---|---|
| Lib.Harmony | 2.4.3 | MIT | Andreas Pardeike |
| Microsoft.Data.Sqlite | 6.0.36 | MIT | .NET Foundation / Microsoft |
| SQLitePCLRaw.bundle_e_sqlite3 | 2.1.14 | Apache-2.0 | Eric Sink |
| └─ SQLite（lib.e_sqlite3 原生库） | 3.54.0 | Public Domain | SQLite.org |
| NLog | 5.0.4 | BSD-3-Clause | NLog 项目 |
| System.Text.Encoding.CodePages | 6.0.0 | MIT | Microsoft |

## 测试依赖（仅构建/测试用）

| 组件 | 许可证 |
|---|---|
| xunit / xunit.runner.visualstudio | Apache-2.0 |
| FsCheck.Xunit | BSD-3-Clause |
| coverlet.collector | MIT |
| Microsoft.NET.Test.Sdk | MIT |

---

以上声明满足各 MIT / Apache-2.0 / BSD 许可证对"保留版权与许可声明"的要求。
各组件的完整许可文本可通过其官方仓库或 NuGet 包内嵌的 LICENSE 文件获取。
