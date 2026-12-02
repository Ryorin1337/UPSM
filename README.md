<div align="center">

# UPSM

### The Universal Phigros Save Manager

**或许是最好用的 Phigros 存档工具**

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![WinUI 3](https://img.shields.io/badge/WinUI_3-Windows_App_SDK_1.6-0078D4?style=flat-square&logo=windows&logoColor=white)](https://learn.microsoft.com/windows/apps/winui/winui3/)
[![Platform](https://img.shields.io/badge/Platform-Windows_10_/_11-0078D4?style=flat-square)](#-构建与运行)
[![License](https://img.shields.io/badge/License-GPL_v3-ffab40?style=flat-square)](LICENSE)

[![No Bundled Game Data](https://img.shields.io/badge/游戏数据-零内置-ff5252?style=flat-square)](#-关于游戏数据)
[![AES-256-CBC](https://img.shields.io/badge/加密-AES--256--CBC-00e5ff?style=flat-square)](#)
[![DPAPI](https://img.shields.io/badge/凭据保护-Windows_DPAPI-00e676?style=flat-square)](#-关于数据安全)

TapTap 扫码直连云存档 · 成绩与剧情可视化编辑 · 精确 RKS 推分分析

<img src="img/scores.png" alt="UPSM 成绩管理界面" width="880">

</div>

---

## ⚠️ 免责声明

**请在使用本工具前完整阅读本节。**

### 致游戏厂商与云服务提供方

本项目是一个**个人存档备份与管理工具**。其云端相关功能的唯一目的，是让玩家能够**备份、导出和恢复属于自己账号的存档数据**，这与各主流平台普遍承认的“用户有权导出自己的数据”原则一致。

- 本工具**仅访问使用者本人登录的账号**，不具备、也不尝试访问任何第三方账号的能力。
- 本工具**不含任何破解、绕过付费、伪造凭证或攻击服务端的行为**，登录流程使用官方 TapTap OAuth 设备码授权。
- 本工具**不内置、不分发任何游戏专有资产**（详见[关于游戏数据](#-关于游戏数据)）。
- 本工具与 Pigeon Games、TapTap 及其关联方**无任何隶属、授权或合作关系**。Phigros 是其各自权利人的商标。

若权利人认为本项目的任何部分存在不当之处，请通过 Issue 联系，我们会认真对待并及时处理。

### 致音游圈

**本工具无意扰乱任何社区秩序。** 它是一个存档管理与数据分析工具，不是炫耀的手段。

- 任何通过修改存档得到的成绩，**都不代表真实游玩水平**，请勿用于向他人展示、排名比较或任何形式的竞技场合。
- 请**不要**将修改后的数据用于查分器、社群排行、比赛报名或主播展示。这会伤害真正认真练习的玩家。
- 本项目的 RKS 分析功能，设计初衷是帮助玩家**理解自己的成绩分布、规划练习方向**——推分建议告诉你“该练哪首”，而不是“该改哪首”。
- 修改存档可能违反游戏用户协议，**一切后果由使用者自行承担**。作者不对封号、数据丢失或任何其他损失负责。

### 关于数据安全

- 所有存档解析、加解密与 RKS 分析均在**你自己的电脑上本机完成**，不向任何第三方服务器上传数据。
- 云端拉取与同步**仅与官方服务端直接通信**。
- 登录凭据使用 **Windows DPAPI**（当前用户密钥）加密后存入本机工作区数据库（`%LocalAppData%\UPSM\upsm.db`），退出登录时会清除已登录存档数据。
- 每次上传云端前均会自动保存一份历史备份，支持随时恢复或删除。

---

## ✨ 核心特性

### 🎵 成绩编辑与全曲库

- 完整支持 `EZ` / `HD` / `IN` / `AT` / `Legacy` 难度，行内输入分数或 Acc 后按下回车即时生效并失焦，支持 φ(AP) / V(FC) / 无状态一键切换与单谱面清除。
- **双视图切换**：
  - **曲目卡片** — 按曲目聚合，原生展开动画展示各难度详情，默认按曲名排序。
  - **谱面总榜** — 按单张谱面展示大号曲绘缩略图与单曲 RKS 排名，默认按单曲 RKS 排序。
- 支持关键词搜索（曲名、曲师、谱师、ID）、状态筛选（全部 / AP / FC）与多维度排序，同时提供**批量修改**与**添加未游玩曲目**工具。

### 📊 RKS 数据分析

<div align="center">
<img src="img/analysis.png" alt="UPSM RKS 数据分析界面" width="880">
</div>

总 RKS 算法严格遵循 `(φ 最高 3 首 + 其余最高 27 首) ÷ 30`，p3 与 b27 互不重叠，实时展示第 27 名门槛线：

- **推分建议**：支持**收益最高**（单谱提分幅度最大）、**最省力**（所需 Acc 增量最小）、**目标 RKS**（设定目标自动反推所需 Acc）与**未游玩谱面**四种模式，并支持筛选范围（全部候选 / 仅已入 b30 / 仅榜外冲榜）。
- **p3 / b27 明细**：直观查看当前构成 RKS 的 30 张谱面与定数门槛。
- **分布与完成度**：按定数分段统计已游玩谱面数量与平均 Acc，以及各难度整体完成进度。

> 单曲 RKS 公式：`((ACC - 55) / 45)² × 定数`，ACC 低于 70% 计 0。

### 🔓 全项目解锁与剧情进度

<div align="center">
<img src="img/story.png" alt="UPSM 剧情进度编辑界面" width="880">
</div>

- **解锁管理**：支持单曲、收藏品、曲绘、头像及 Grade 评级解锁状态浏览与一键全解锁（云存档下已解锁的非 Grade 项受协议保护不可回退）。
- **剧情进度**：按关卡顺序组织为**课题评价**、**Data 货币**（KB / MB / GB / TB / PB）、**支线与旧章节开关**（Spasmodic / Igallta / Rrhar'il / 随机版本）、**第八章**与**第九章**（含一阶段、密码/生命档位、二阶段步数与隐藏曲解锁）。
- **前向兼容保护**：对云存档 5 个分区分别版本化解析；若遇到新版游戏未知结构，自动保护性隐藏剧情编辑并原样保留原始加密字节，避免损坏存档。

### ☁️ 云存档同步与个人主页

<div align="center">
<img src="img/account.png" alt="UPSM 个人主页与同步面板" width="880">
</div>

- **TapTap 扫码登录**：使用官方设备码 OAuth 流程，手机扫码授权后自动拉取云存档。
- **个人名片与可视化选择器**：展示自定义模糊曲绘背景、头像、玩家昵称、个性签名与核心统计，支持弹窗网格搜索并更换游戏内头像与名片背景。
- **游戏设置与备份还原**：支持修改设备名称、多押/FC 指示、打击音效、亮度/音量、Note 大小与音频偏移；所有改动先对比差异确认后再同步到云端，并支持 `.save` / XML / JSON 导出、外部备份对比合并及历史备份恢复与删除。

### 🪟 原生桌面体验

- **WinUI 3 + Fluent Design**：优先启用 Windows 11 **Mica 云母材质**，不支持 Mica 的系统自动回落至亚克力材质，配备自定义标题栏、圆角模态层与原生长列表性能优化。
- **纯 C# 流式解包**：内置 `AssetsTools.NET` 与 `SkiaSharp` 资源提取引擎，无需 Python 或额外运行时环境。

---

## 📦 关于游戏数据

**本项目不内置任何游戏专有资产与曲库数据**——不包含曲目元数据、谱面定数、插画或头像资源。

首次启动时请按向导拖入或选择你自己的 Phigros 官方 `.apk` 安装包（支持直接拖放到窗口内），工具会从中提取曲库信息与资源缩略图，导入完成后即可删除原安装包。

---

## 🛠️ 构建与运行

### 环境要求

- **操作系统**：Windows 10（19041+）或 Windows 11（x64 / ARM64）
- **SDK**：[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) 与 Windows 10/11 SDK（`10.0.26100.0`）

### 构建与测试

```powershell
# 运行核心库单元测试
dotnet test tests\UPSM.Core.Tests\UPSM.Core.Tests.csproj

# 构建 Release 版本 (x64)
dotnet build src\UPSM.App\UPSM.App.csproj -p:Platform=x64 -c Release
```

构建完成后可直接运行输出目录中的可执行文件：

```powershell
src\UPSM.App\bin\x64\Release\net8.0-windows10.0.26100.0\UPSM.exe
```

---

## 📁 目录结构

```text
├── src/
│   ├── UPSM.Core/              # 纯 .NET 8 核心类库（加解密、二进制协议、APK 解包、RKS 分析、SQLite 工作区、TapTap/云同步）
│   └── UPSM.App/               # WinUI 3 桌面应用（Fluent Design 页面、弹窗控件、图片缓存与会话管理）
├── tests/
│   └── UPSM.Core.Tests/        # xUnit 单元测试（加密、二进制结构、RKS 计算、工作区差分与 TypeTree 测试）
├── img/                        # README 展示截图
├── Directory.Build.props       # 统一编译属性配置
├── UPSM.sln                    # Visual Studio 解决方案
├── .gitignore
└── LICENSE                     # GPL-3.0 许可证
```

---

## 📜 许可证

本项目采用 **[GNU General Public License v3.0](LICENSE)**。

你可以自由使用、修改和分发本项目，但基于本项目的衍生作品**必须同样以 GPL-3.0 开源**。本项目按“现状”提供，不附带任何担保。

```text
UPSM - The Universal Phigros Save Manager
Copyright (C) 2026

This program is free software: you can redistribute it and/or modify
it under the terms of the GNU General Public License as published by
the Free Software Foundation, either version 3 of the License, or
(at your option) any later version.
```

---

## 🙏 致谢

感谢以下开源项目与贡献者的技术启发与基础能力支持：

- **[wms26/Phi-GetSession-python](https://github.com/wms26/Phi-GetSession-python)** —— TapTap 设备码 OAuth 扫码登录思路参考
- **[wms26/Phi-CloudAction-python](https://github.com/wms26/Phi-CloudAction-python)** —— 云存档结构与 RKS 算法参考
- **[wms26/Phi-LocalAction-python](https://github.com/wms26/Phi-LocalAction-python)** —— 本地存档编解码参考
- **[7aGiven/Phigros_Resource](https://github.com/7aGiven/Phigros_Resource)** / **[Bad0RANG3/Phigrsaves](https://github.com/Bad0RANG3/Phigrsaves)**
- **[AssetsTools.NET](https://github.com/nesrak1/AssetsTools.NET)** / **[SkiaSharp](https://github.com/mono/SkiaSharp)** / **[QRCoder](https://github.com/codebude/QRCoder)** / **[CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)**

---

<div align="center">

**请合理使用，尊重游戏、尊重开发者、尊重其他玩家。**

</div>
