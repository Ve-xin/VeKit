<div align="center">
  <img src="assets/logo.png" alt="VeKit Logo" width="96" height="96" />
  <h1>VeKit</h1>
  <p>基于 .NET 10 WPF 与 MaaFramework 的三国杀桌面端自动化工具</p>
  <p>
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPLv3-blue.svg" alt="License: GPL v3" /></a>
    <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-10.0%20WPF-512BD4.svg" alt=".NET 10 WPF" /></a>
    <a href="#环境要求"><img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6.svg" alt="Platform: Windows 10/11 x64" /></a>
  </p>
</div>

<br />

VeKit 是一款面向 Windows 平台的轻量级三国杀日常任务自动化客户端，基于 **.NET 10 WPF** 与 **[MaaFramework](https://github.com/MaaXYZ/MaaFramework)** 构建，通过 ADB 连接安卓模拟器，利用图像识别管线自动完成日常任务。

---

## 功能特性

- **模拟器扫描与受控连接**
  - 自动发现本地运行中的安卓模拟器及 ADB 端口，支持显示分辨率与连接状态。
  - 采用手动连接与单活跃设备策略，避免多开场景下误连非目标实例。
- **自动化任务管线**
  - 当前内置任务：
    - **日常签到**（`DailyCheckIn`）：自动领取每日签到奖励
    - **领取月卡 / 周卡**（`MonthlyCard`，*尚未完善*）：自动检查并领取月卡与周卡每日奖励（部分识别模板仍在补全中）
    - **领取元宝树**（`YuanbaoTree`）：自动浇水并收取元宝树奖励
  - 支持自由勾选 / 全选按序执行，实时展示单任务进度、状态、耗时与批次汇总指标，并支持随时安全中止。
- **外观与托盘体验**
  - 支持 **跟随系统 / 浅色 / 深色** 三种主题，切换即生效并自动保存。
  - 支持设置最小化至任务栏或**系统托盘**，右键托盘菜单可快捷还原或退出。
- **日志与诊断导出**
  - 主页内置虚拟化实时日志控制台（支持按需开启 MAA 调试日志）。
  - 本地日志以 JSONL 格式按天与按文件大小滚动落盘（默认保留 7 天）。
  - 内置「一键打包诊断日志（zip）」，汇总应用日志、MAA 调试日志、最近错误截图及脱敏后的配置文件，便于问题排查与反馈。

> [!NOTE]
> 目前「领取月卡 / 周卡（`MonthlyCard`）」功能尚未完善（部分识别模板资源仍在补全中），现阶段建议仅勾选「日常签到」与「领取元宝树」使用。

---

## 界面预览

### 主页（设备连接、任务编排与实时日志）

<p align="center">
  <img src="assets/screenshoot_home.png" alt="VeKit 主页界面" width="100%" />
</p>

### 设置与使用帮助

| 设置页面 | 帮助页面 |
| :---: | :---: |
| ![VeKit 设置界面](assets/screenshoot_setting.png) | ![VeKit 帮助界面](assets/screenshoot_help.png) |

---

## 环境要求

- **操作系统**：Windows 10 / Windows 11（64 位）
- **运行环境**：[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)（使用自包含发布包时无需单独安装）
- **模拟器**：支持 ADB 调试的安卓模拟器，建议分辨率设置为 **1280 × 720**

---

## 使用指南

1. **启动模拟器与游戏**
   - 启动目标安卓模拟器并在模拟器设置中开启 **ADB 调试**。
   - 打开游戏并停留在**游戏主界面**（建议分辨率为 `1280 × 720`）。
2. **首次启动与协议确认**
   - 运行 `VeKit.exe`，首次启动会自动初始化本地数据与模板目录，阅读并按提示完成免责协议确认。
3. **扫描并连接设备**
   - 在「主页」点击 **重新扫描**，在设备列表中找到目标模拟器后点击对应行的 **连接**。
4. **执行任务**
   - 勾选需要执行的任务（或点击全选），确认游戏处于主界面后点击 **执行选中任务**。
   - 如需中途停止，点击 **停止执行** 即可安全中止。
5. **问题排查与日志导出**
   - 如遇识别失败或运行异常，可前往 **设置 → 日志与数据路径** 点击 **一键打包诊断日志（zip）**。导出的诊断包会自动对用户路径与敏感字段脱敏，且不会自动上传。

---

## 本地开发与构建

### 前置条件

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（或 Visual Studio 2022 / 2026，需安装 `.NET 桌面开发` 工作负载）

### 构建与运行

```bash
# 还原并编译解决方案
dotnet build VeKit.slnx

# 启动应用
dotnet run --project VeKit/VeKit.csproj

# 运行单元测试
dotnet run --project VeKit.Tests/VeKit.Tests.csproj
```

### 发布打包

项目已预置两个发布配置（位于 `VeKit/Properties/PublishProfiles/`）：

```bash
# 依赖框架发布（需目标机器安装 .NET 10 Desktop Runtime）
dotnet publish VeKit/VeKit.csproj -p:PublishProfile=FolderProfile

# 自包含发布（开箱即用，无需预装 .NET Runtime）
dotnet publish VeKit/VeKit.csproj -p:PublishProfile=SelfContainedProfile
```

---

## 项目结构

```text
VeKit/
├── assets/                      # README 图标与界面截图
│   ├── logo.png
│   ├── screenshoot_home.png
│   ├── screenshoot_setting.png
│   └── screenshoot_help.png
├── Directory.Build.props        # 解决方案级构建配置
├── LICENSE                      # GNU GPL-3.0 开源协议
├── VeKit.slnx                   # 解决方案文件
├── VeKit/                       # WPF 主应用程序
│   ├── VeKit.ico                # 应用与托盘图标（多分辨率）
│   ├── Controls/                # 自定义弹窗与附加行为
│   ├── Models/                  # 设备、任务、日志与配置数据模型
│   ├── Pages/                   # 主页、设置页、帮助页视图
│   ├── Properties/              # 发布配置文件
│   ├── Services/                # ADB 设备、MAA 会话、日志、诊断、主题与配置服务
│   ├── Themes/                  # 浅色/深色色板、控件样式与矢量图标
│   ├── ViewModels/              # MVVM 视图模型
│   └── VeKitBundle/             # MaaFramework 图像模板与 Pipeline JSON
└── VeKit.Tests/                 # 核心逻辑与资源完整性测试
```

### 本地数据目录

程序运行时会在 `%LocalAppData%\VeKit\` 下自动创建并维护以下目录：

- `Config/`：用户配置（`settings.json`）及 MAA 运行选项与调试输出
- `Logs/`：结构化运行日志（`vekit-*.jsonl`）与崩溃日志（`crash-*.log`）
- `Template/`：同步后的活动模板与 Pipeline 文件

可在应用内 **设置 → 程序缓存** 一键清理本地数据目录。

---

## 开源依赖与致谢

| 组件 | 许可证 | 用途 |
| :--- | :--- | :--- |
| [MaaFramework](https://github.com/MaaXYZ/MaaFramework) (`Maa.Framework`) | LGPL-3.0 | 模拟器发现、ADB 控制与图像识别管线执行 |
| [HandyControls](https://github.com/ghost1372/HandyControls) | MIT | WPF 控件、窗口样式与系统托盘图标 |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MIT | MVVM 源生成器与命令绑定 |
| [Microsoft.Extensions.DependencyInjection / Logging](https://github.com/dotnet/runtime) | MIT | 依赖注入容器与统一日志抽象 |
| [Serilog](https://github.com/serilog/serilog) | Apache-2.0 | 异步结构化文件日志与滚动清理 |

---

## 免责声明

- 本项目为第三方开源自动化工具，**与任何游戏官方、运营方或发行方均无关联**。
- 使用第三方辅助工具可能违反对应游戏的用户协议或运营规则，并存在账号受限、警告、封禁等风险。请自行评估并承担使用本项目所产生的一切直接或间接后果。
- 本项目仅供技术学习与交流使用，请勿将其用于任何违反法律法规或破坏公平秩序的场景。

---

## 开源协议

本项目基于 **[GNU General Public License v3.0](LICENSE)** 协议开源。
