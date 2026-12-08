# LiberCode 技术架构与详细设计方案

> 本页是目标设计，不是产品能力清单。当前代码、平台及实际待验范围见 [当前差距总账](CURRENT_GAP_AUDIT.md)。

> **版本**: v1.0-draft  
> **参考基准**: T3 Code (`pingdotgg/t3code` / 本地 v0.1.13) 功能与交互范式；KeeDesk `.NET 10 + Avalonia 12.2 + NativeAOT` 工程与发布体系  
> **目标**: 打造一款开源、原生高性能、零 Electron 内存开销、完全对齐 T3 Code 功能与智能体编排体验、视觉遵循 macOS 15 Sequoia 原生设计语言的跨平台 AI 编程与智能体编排桌面端。

---

## 1. 项目定位与核心设计原则

1. **交互体验向 T3 Code 看齐（核心精髓）**
   - 完整复刻 T3 Code 的**三栏自适应主窗口布局**（左侧项目/线程导航栏 + 中间对话时间轴与富文本 Composer + 右侧可拖拽多标签检查器面板 + 底部可折叠终端抽屉）。
   - 对话框内的**智能体提供方（Provider）与模型（Model）双栏选择器**、推理强度（Effort / Ultrathink）、运行权限模式（Runtime Mode）、交互模式（Default / Plan）、多模型并发发送（Multi-Model Send）、中途引导（Steer）与队列（Queue）交互保持与 T3 Code 完全一致。
2. **macOS 15 Sequoia 原生设计语言 + 工作台级多标签效率**
   - 视觉体系以 **macOS 15（Sequoia）** 为最高优先级基准：透明毛玻璃侧边栏（Vibrancy / Acrylic Blur）、一体化统一标题栏与原生红黄绿交通灯融入、SF Pro / PingFang SC 字体层级、细腻的 1px 描边与系统语义色（Light / Dark 自动跟随系统）。
   - 吸收 **Postman 式多标签工作台（Tabbed Workbench）** 的高效布局理念：支持多标签页切换、分屏对比、紧凑顶部工具栏与右侧多 Surface 检查器（Diff / 文件 / 预览 / 终端 / PR / Issue / 联调线程）。
   - **设置窗口**：功能项与 T3 Code 22 个设置模块 100% 保持内容一致，但 UI 布局按 **macOS 15 系统设置（System Settings）** 风格重新设计（左侧半透明分组导航 + 实时全局搜索 + 右侧圆角分组卡片表单 + 顶部 Scope 作用域切换器）。
3. **工程架构、NativeAOT 与发布流水线与 KeeDesk 100% 对齐**
   - 采用 `.NET 10` + `Avalonia 12.2.0` + `CommunityToolkit.Mvvm 8.4.2`。
   - 全链路 **NativeAOT (`PublishAot=true`) + 全量裁剪 (`TrimMode=full`)**，零运行时反射依赖。
   - 平台支持矩阵与 GitHub Actions 发布流水线（macOS 双架构签名公证、Windows x64/arm64 + Win7 兼容、Linux glibc 2.31 基线 AppImage/deb/rpm）与 KeeDesk 完全一致。

---

## 2. 总体技术栈与解决方案结构

### 2.1 核心技术选型（对齐 KeeDesk）

| 维度 | 选型 | 说明 |
| :--- | :--- | :--- |
| **运行时与 SDK** | `.NET 10` (`net10.0` / `net10.0-windows10.0.19041.0`)，`global.json` 对齐 KeeDesk (`11.0.100` rollForward) | Release 默认开启 `PublishAot=true`、`TrimMode=full`、`OptimizationPreference=Size`；Debug 关闭 AOT 保留热重载与 XAML 预览 |
| **UI 框架** | `Avalonia 12.2.0` + `Avalonia.Desktop` + `Avalonia.Themes.Fluent2` + `Avalonia.Fonts.Inter` | 开启 `AvaloniaUseCompiledBindingsByDefault=true`、`AvaloniaEnableILVerify=true` |
| **MVVM 框架** | `CommunityToolkit.Mvvm 8.4.2` | 源生成器驱动 `[ObservableProperty]` / `[RelayCommand]`，天然 AOT 友好 |
| **序列化** | `System.Text.Json` Source Generation (`JsonSerializerContext`) | Release 禁用反射序列化（`JsonSerializerIsReflectionEnabledByDefault=false`） |
| **本地持久化** | `Microsoft.Data.Sqlite` + `SQLitePCLRaw.bundle_e_sqlite3`（手写轻量 Repository / Dapper-AOT） | 存储事件日志（EventStore）、投影视图（ProjectionStore）、线程历史与全文索引（FTS5） |
| **嵌入式终端 (PTY)** | 平台原生 PTY 封装（macOS/Linux: `forkpty` P/Invoke；Windows: ConPTY）+ 自研/轻量 VT100 渲染控件 | 替代 T3 Code 的 `libghostty-vt` / `node-pty`，零 Node.js 依赖 |
| **代码高亮与 Diff** | `AvaloniaEdit`（或 AOT 兼容的轻量 TextMate/语法分词器）+ 自研 Unified/Split Diff 视图 | 支持行内评论（Review Comment）与一键采纳 |
| **内嵌 Web 预览** | 平台原生 WebView 桥接（macOS `WKWebView` / Windows `WebView2` / Linux `WebKitGTK`） | 替代 Electron `<webview>`，支持自动化桥接与设备尺寸预设 |
| **Git 操作** | `git` CLI 异步进程封装（统一 `ProcessRunner`） | 与 T3 Code 一致，避免 `libgit2sharp` 在 NativeAOT + 多平台交叉编译中的动态库陷阱 |
| **MCP 通信** | 自研轻量 JSON-RPC 2.0 over **HTTP/SSE + Stdio**（全 AOT 源生成） | 向子智能体暴露编排工具（Worktree、Thread、PR、Issue、Preview、Secret、HTML Render） |

### 2.2 Solution 目录结构

```text
LiberCode/
├── LiberCode.sln
├── global.json                        # 对齐 KeeDesk
├── VERSION                            # 单一版本号事实源
├── CHANGELOG.md                       # Release Notes 提取源
├── NuGet.Config
├── .github/workflows/                 # 与 KeeDesk 完全一致的 4 文件流水线
│   ├── ci.yml
│   ├── build.yml
│   ├── macos.yml
│   └── release.yml
├── build/
│   ├── resources/                     # app/App.plist, *.lproj, deb, rpm, appimage, _common
│   └── scripts/
│       ├── package.osx-app.sh
│       ├── package.win.ps1
│       └── package.linux.sh
├── docs/
│   ├── TECHNICAL_DESIGN.md
│   └── DEVELOPMENT_PLAN.md
├── src/
│   ├── LiberCode.Generators/          # Roslyn 源生成器（对齐 KeeDesk.Generators）
│   │   ├── ViewLocatorGenerator.cs    # 编译期 ViewModel -> View 映射（零反射）
│   │   ├── BuildInfoGenerator.cs      # 版本号、Git SHA、构建时间注入
│   │   └── JsonContextGenerator.cs    # 协议契约序列化辅助（如需要）
│   ├── LiberCode.Contracts/           # 领域契约、事件、命令、设置 Schema（纯 POCO + STJ 源生成）
│   ├── LiberCode.Core/                # 核心引擎（无 UI 依赖，100% AOT 兼容）
│   │   ├── Orchestration/             # 编排引擎 v2（EventStore, Projection, Thread/Run/Turn, Fork, Queue, Steer）
│   │   ├── Git/                       # Git / Worktree 生命周期与分支同步
│   │   ├── Mcp/                       # 内置 Orchestrator MCP Server (HTTP + Stdio Bridge)
│   │   ├── Automation/                # 定时任务调度器（Interval / FixedTime / Once / Webhook）
│   │   ├── Integrations/              # Source Control (GitHub/GitLab/...) & Issue Trackers (Linear/Jira)
│   │   ├── Secrets/                   # 凭据存储（macOS Keychain / Windows Credential / 1Password）与密文卡片
│   │   ├── Terminal/                  # 跨平台 PTY 管理与输出缓冲
│   │   └── Persistence/               # SQLite EventStore + ProjectionStore + FTS5 搜索索引
│   ├── LiberCode.Providers/           # 智能体提供方驱动层（与 T3 Code 同步）
│   │   ├── Core/                      # IProviderDriver, ProviderSession, CapabilityProbe, UsageLimits
│   │   ├── Acp/                       # 通用 ACP (Agent Client Protocol) 协议栈与 Registry
│   │   ├── Claude/                    # Claude Code 驱动
│   │   ├── Codex/                     # OpenAI Codex / App Server 驱动
│   │   ├── Antigravity/               # Google Antigravity ACP 驱动
│   │   ├── Cursor/                    # Cursor Agent 驱动
│   │   ├── OpenCode/                  # OpenCode 驱动
│   │   ├── Grok/                      # xAI Grok 驱动
│   │   ├── Kiro/                      # AWS Kiro 驱动
│   │   └── Others/                    # Fx / Pi / Muse / 自定义 ACP 扩展驱动
│   └── LiberCode/                     # Avalonia 12.2 桌面端宿主（WinExe）
│       ├── LiberCode.csproj           # NativeAOT + Win7Compat + macOS 资源配置
│       ├── Roots.xml                  # Trimmer Root 描述文件
│       ├── Styles/                    # macOS 15 Sequoia 设计 Token、主题、控件模板、密度预设
│       ├── Controls/                  # 自定义高阶控件（Composer, ModelPicker, DiffViewer, TerminalView, SplitPane）
│       ├── ViewModels/                # MainWindow, Sidebar, Thread, Composer, RightPanel, Settings
│       ├── Views/                     # 主窗口、聊天画布、右侧检查器、macOS 15 设置窗口
│       └── Platform/                  # macOS (Vibrancy/Menu/Keychain/Speech), Windows, Linux 原生适配
└── tests/
    ├── LiberCode.Core.Tests/          # 编排状态机、事件回放、MCP 协议单测
    └── LiberCode.Providers.Tests/     # 各 Provider 协议解析、流式事件归约单测
```

---

## 3. UI/UX 与界面布局设计

### 3.1 主窗口布局

主窗口采用 **三栏 + 底部抽屉** 的一体化原生窗口架构（macOS 下启用 `ExtendClientAreaToDecorationsHint="True"`，红黄绿交通灯自然嵌入左侧边栏顶部区域）：

```text
┌────────────────────────────────────────────────────────────────────────────────────────┐
│ ● ● ● [侧栏] LiberCode ← → │ 项目 / 当前会话          [会话详情] [终端] [右侧工具]   │  <- 统一标题栏 (40px)
├─────────────────────────┼───────────────────────────────────────┬──────────────────────┤
│ [搜索 ⌘K] [项目] [新建]  │                                       │ [Diff] [Files] [🌐] + │  <- 右侧多标签页栏
│ 最近会话                │   消息时间轴 (MessagesTimeline)       ├──────────────────────┤
│   ◇ LiberCode  · 7 小时 │   - 流式 Markdown / 代码块 / Mermaid  │                      │
│     检查模型选择器      │   - 折叠式 Tool Call / Shell 输出块   │  右侧检查器面板      │
│     station     Codex  │   - 计划卡片 (ProposedPlanCard)       │  (RightPanelTabs)    │
│   ◇ KeeDesk    · 3 小时 │   - 审批 / 提问 / 密文输入交互卡片    │  - 实时 Git Diff     │
│     验证 macOS 打包     │   - 内联 HTML 图表/原型渲染帧         │  - 项目文件树/预览   │
│     station     Claude │   - 时间轴左缘 Minimap，悬停预览 / 点击跳转     │  - 内嵌 Web 预览     │
│                         │                                       │  - 侧边子线程/PR评审 │
│ ─────────────────────── │ ───────────────────────────────────── │  - 拖拽排序与分屏    │
│ ▼ 运行中  2            │ ┌───────────────────────────────────┐ │                      │
│                         │ │ @文件 /命令 $技能  输入指令...     │ │                      │
│                         │ │ [📎附件] [🎤语音] [📥暂存]        │ │                      │
│ ▸ 已收尾               │ ├───────────────────────────────────┤ │                      │
│ 设置 PR Issues 任务 用量 更新 │ │ [🤖 Claude ▾ | 推理:高] [权限▾][Plan] [↗]│ │                      │
│                         │ └───────────────────────────────────┘ │                      │
│                         ├───────────────────────────────────────┤                      │
│                         │ >_ Terminal 1  [+ 新终端] [×]         │  <- 可折叠底部终端抽屉
└─────────────────────────┴───────────────────────────────────────┴──────────────────────┘
   左侧边栏 (244px 基准)           主对话画布 (自适应)                右侧面板 (可折叠/最大化)
   macOS Vibrancy 毛玻璃             纯色画布 + 细腻卡片               Postman式多Tab检查器
```

侧栏顶部并排放置搜索、添加项目和新建会话。会话行左侧依次显示项目、会话标题和设备，右侧上方显示更新时间或运行状态，下方显示参与该会话的智能体图标。置顶、未读、审批和关联 PR 在对应行提示。运行中与已收尾独立折叠，底部功能栏固定。

右上角控件严格对齐 T3 Code `PanelLayoutControls.tsx`：
- **右侧面板关闭时**：顶栏右上角依次为 `SquareMenu`（会话详情面板开关）、`PanelBottom`（底部终端抽屉开关）、`PanelRight`（右侧面板开关）。
- **右侧面板打开时**：`SquareMenu`（会话详情开关）自动滑移至左侧对话栏顶栏右缘（`ThreadPanelHeaderControl`）；窗口最右上角（右侧面板顶栏右端）依次为 `Maximize2 / Minimize2`（最大化/还原右侧面板）、`PanelBottom`（底部终端抽屉）、`PanelRight`（右侧面板，高亮激活态）。
- 会话详情卡片从上到下依次为设备及文件入口、编辑器按钮和独立下拉、添加项目脚本、分支、提交、改动统计、会话关系。「之前的智能体」整行可展开和收起，展开后各行呈现智能体图标、状态点、会话标题与相对时间。点击改动统计打开 Diff。

#### 核心交互细节（与 T3 Code 源码严格对齐）
1. **对话框底部控制栏（`ComposerControlsBar`）与双栏模型选择器（`ProviderModelPicker`）**：
   - **默认态极简底栏**：左侧仅保留附件入口（`📎`），右侧为 `[Provider 图标 + 模型名 + 推理强度]` 合并触发钮、`🎤` 语音与 `↑` 发送按钮（无多余分割线与按钮噪音）。
   - **双栏模型选择器（Popover）**：左侧为窄 Provider 图标栏（收藏、Codex、Claude、Antigravity、Pi 等），中间为模型搜索与快捷键列表（`⌘1`–`⌘9`），右侧为 **Thinking Level / Reasoning Effort** 强度列。
   - **授权 / 权限模式（`ComposerPermissionsSection`，非独立按钮）**：
     - 当线程权限与默认设置一致时，**输入框底栏不显示任何权限按钮**；仅当偏离默认权限时，才在模型选择器旁显示轻提示芯片。
     - 权限入口位于模型选择器底栏右下角（幽灵样式触发器，如 `完全访问 ^` / `Auto ^`）；点击向上弹出 **`ComposerPermissionsSection` 浮层**：顶部 `Permissions` 标题 + **横向四格图标分段单选条**（`Lock` 需审批 / `PenLine` 自动接受编辑 / `ShieldCheck` 智能自动 / `ShieldOff` 完全访问）+ 下方动态显示当前悬停/选中模式的名称与说明文字。
   - **多模型并发、排队与中途引导**：支持在扩展选择器中勾选多模型并行发送；运行中支持 **Queued Runs**（排队查看/编辑/重排/取消）与 **Steer（中途纠偏）**。
2. **正文内联文件引用（`MarkdownFileLink`）**：
   - 改动或引用的文件直接内联在 Markdown 正文中，呈现为 `[文件类型图标] [青蓝色下划线文件名]`（支持带行号如 `MainWindow.axaml · L204–215`）。
   - **单击**：直接在右侧面板（Files / Diff 标签）打开对应文件并定位行号；**悬停**：在链接正上方弹出等宽字体浮层卡片，显示完整绝对路径与文件大小（如 `/Users/.../SessionHistoryStore.cs · 8.6 KB`）。
3. **macOS 15 Sequoia 视觉规范**：
   - **材质与层级**：窗口开启 `TransparencyLevelHint="AcrylicBlur"`（macOS 映射为 `NSVisualEffectView` Sidebar 材质），主内容区使用柔和系统底色，卡片采用 `CornerRadius="10"`（大卡片）/ `6`（控件），1px 半透明发丝描边。
   - **排版与密度**：macOS 默认使用 `SF Pro Text` / `PingFang SC`，等宽字体使用 `SF Mono` / `JetBrains Mono`；沿用 KeeDesk 的三档界面密度资源字典（`DensityCompact` / `DensityNormal` / `DensityComfortable`）。
   - **原生菜单栏**：通过 Avalonia `<NativeMenu.Menu>` 完整接入 macOS 顶部系统菜单栏（`LiberCode`、`File`、`Edit`、`View`、`Thread`、`Window`、`Help`），快捷键使用原生 `⌘` 符号体系。

### 3.2 设置窗口设计（内容 100% 对齐 T3 Code，布局重塑为 macOS 15 系统设置）

采用独立的原生风格设置窗口（`⌘,` 呼出，支持固定宽高比或独立 Window/Sheet 模式）：
- **左侧导航栏（220px，毛玻璃底色）**：顶部带圆角搜索框（支持模糊检索所有具体设置项并高亮定位），下方按 macOS System Settings 风格使用彩色圆角图标（SF Symbols 风格矢量路径）分组展示。
- **右侧内容区**：顶部包含 **Scope 作用域切换器**（Device / Environment / Project / Checkout，与 T3 Code 的 Settings Scope 机制一致）和「恢复默认」按钮；正文采用 macOS 15 经典的 **Inset Grouped Cards（内嵌圆角分组卡片）**，每行左侧为标题与说明副标题，右侧为原生样式 `ToggleSwitch`、`ComboBox`、`SegmentedControl` 或子页跳转箭头 `>`。

#### 设置模块清单（全量对齐 T3 Code 22 个模块）

| 分组 | 设置页 | 核心配置内容 |
| :--- | :--- | :--- |
| **通用与外观** | `General`（通用） | 语言、默认编辑器（Open In）、启动行为、更新通道、通知策略 |
| | `Appearance`（外观） | 浅色/深色/跟随系统、强调色、界面密度、字体族与字号、自定义 CSS/主题导入 |
| | `Keybindings`（快捷键） | 全局与局部快捷键映射表、冲突检测与自定义绑定 |
| **智能体与对话** | `Providers`（智能体提供方） | 11+ 内置 Provider 与 ACP Registry 管理、多实例配置、CLI 路径/自动安装与更新、OAuth/API Key 认证、用量限额监控 |
| | `Chat`（对话） | 默认 Provider/Model、默认推理强度、发送快捷键（Enter / ⌘Enter）、Markdown 与代码折叠行为 |
| | `Threads`（线程） | 自动命名、自动归档/Settle 策略、空闲压缩（Idle Compaction）、后台活动档位 |
| | `Voice`（语音） | macOS Apple Speech / Whisper 本地语音听写配置、触发快捷键 |
| **代码与工作区** | `Projects`（项目） | 项目列表、图标/颜色、Tracked Folders、项目脚本（dev/test/lint/worktree setup） |
| | `Diffs`（差异视图） | Unified / Split 模式、空白字符忽略、行内评论样式 |
| | `Worktrees`（工作树） | Worktree 根目录、`startFromOrigin` 默认策略、创建后自动执行脚本、清理策略 |
| | `Source Control`（源码托管） | GitHub / GitLab / Bitbucket / Azure DevOps / Forgejo 账号接入、提交风格规范、PR 模板与 Review Guide |
| **工具与自动化** | `Browser`（内嵌预览） | 默认预览端口、浏览器 Profile 管理、设备预设 |
| | `Devices`（移动设备） | iOS Simulator / Android Emulator 宿主机探测与 `agent-device` 路径 |
| | `Scheduled Tasks`（定时任务） | Interval / Fixed Time / Once / Webhook 任务管理、HMAC 签名与过滤规则 |
| | `SnapShot`（屏幕捕获） | 窗口/区域截图与附件注入配置 |
| **连接与安全** | `Connections`（远程环境） | SSH / Tailscale / Linked Environments 远程宿主机配对与管理 |
| | `Access`（访问与权限） | 全局默认 Runtime Mode、命令执行白名单/黑名单策略、Guest Share 开关 |
| | `Secrets`（密钥管理） | 系统 Keychain、1Password 等 Secret Provider 集成 |
| **系统与维护** | `Archived`（归档） | 已归档项目与线程的检索、恢复与彻底删除 |
| | `Maintenance`（维护与诊断） | 存储占用清理、缓存清理、日志导出与 Diagnostics 面板 |
| | `Labs`（实验室） | 实验性功能开关（如 Linked Environments、HTML Render、高级编排特性） |
| | `About`（关于） | 版本号、构建 Commit、检查更新、开源许可证（Open Source Licenses） |

---

## 4. 智能体提供方（Provider）同步与抽象架构

### 4.1 统一 Provider 驱动模型

为了与 T3 Code 支持的所有智能体提供方保持同步，同时保证在 `.NET 10 NativeAOT` 下稳定、低延迟运行，设计统一的 `IProviderDriver` 抽象层：

```csharp
public interface IProviderDriver
{
    ProviderDriverKind Kind { get; }
    ProviderCapabilities Capabilities { get; }

    Task<ProviderSnapshot> ProbeAsync(ProviderInstanceConfig config, CancellationToken ct);
    Task<IProviderSession> StartSessionAsync(ProviderSessionRequest request, CancellationToken ct);
    Task<ProviderUsageLimits?> ReadUsageLimitsAsync(ProviderInstanceConfig config, CancellationToken ct);
    Task<ProviderAuthResult> AuthenticateAsync(ProviderAuthRequest request, CancellationToken ct);
}
```

### 4.2 支持的智能体提供方矩阵（与 T3 Code `BUILT_IN_DRIVERS` 100% 同步）

T3 Code 的核心优势在于**直接复用各家官方 CLI / App Server / ACP 协议**，避免重复造轮子且能第一时间获得官方最新模型与工具能力。LiberCode 采用相同策略，通过 .NET 异步进程管道（Stdio JSON-RPC / NDJSON / HTTP SSE）桥接：

| 优先级 | Provider 驱动 | 底层通信协议 | 核心特性支持 |
| :---: | :--- | :--- | :--- |
| **P0 (MVP)** | **Claude (`ClaudeDriver`)** | Claude Code CLI (NDJSON Stream + Control Protocol) | 全量工具调用、Plan Mode、Effort/Ultrathink、Subagent、MCP 注入、Token/Usage 限额 |
| **P0 (MVP)** | **Codex (`CodexDriver`)** | OpenAI Codex App Server / CLI (JSON-RPC) | ChatGPT OAuth / API Key、Reasoning Effort、MCP Elicitation、Thread Revert、Usage 限额 |
| **P0 (MVP)** | **Antigravity (`AntigravityDriver`)** | Google Antigravity ACP (Agent Client Protocol) | ACP 标准事件流、模型列表探测、OAuth 回调、MCP 桥接 |
| **P0 (MVP)** | **ACP Registry (`AcpRegistryDriver`)** | 标准 ACP (JSON-RPC over Stdio/HTTP) | 通用协议适配器，支持生态中任意兼容 ACP 的新智能体即插即用 |
| **P1** | **Cursor (`CursorDriver`)** | Cursor Agent CLI / Protocol | Cursor 模型路由、Usage 统计 |
| **P1** | **OpenCode (`OpenCodeDriver`)** | OpenCode Server HTTP/SSE API | 多模型路由、OpenCode 事件流归约 |
| **P1** | **Grok (`GrokDriver`)** | xAI Grok CLI / API | Grok 模型族、Usage 读取 |
| **P2** | **Kiro (`KiroDriver`)** | AWS Kiro Protocol | Kiro 会话与工具流 |
| **P2** | **Fx / Pi / Muse** | 各自 CLI / ACP 协议 | 按 T3 Code `model-manifest.json` 同步模型元数据 |

### 4.3 模型目录与同步机制
- 引入版本化的 **`model-manifest.json`**（内嵌为 AvaloniaResource，并支持在线增量拉取更新），统一维护各 Provider 的默认模型、上下文窗口、支持的 Effort 档位、图标与弃用标记。
- 通过 `ProviderStatusCache` 与后台非阻塞 `Probe` 机制，在启动后异步探测本机已安装的 CLI、版本兼容性（`ProviderCompatibility`）与登录态，不阻塞主窗口秒开。

---

## 5. 智能体编排引擎（Orchestration v2）核心设计

完全对标 T3 Code 的 `orchestration-v2` 架构，采用 **事件溯源（Event Sourcing）+ SQLite 读模型投影（Projection）+ 命令回执（Command Receipt）** 模式，保证多线程并发、崩溃恢复、跨 Provider 切换与子智能体协作的强一致性：

```mermaid
flowchart LR
    UI["Avalonia UI / ViewModels"] -->|"Command (SendTurn / Steer / Fork)"| Orch["Orchestrator Engine"]
    MCP["Built-in Orchestrator MCP Server"] -->|"delegate_task / thread_launch / worktree"| Orch
    Sched["Scheduled Task Engine"] -->|"Interval / Cron / Webhook"| Orch

    Orch --> ES["SQLite EventStore (Append-Only)"]
    ES --> Proj["ProjectionStore (Threads / Runs / Items / FTS5)"]
    Proj -->|"Reactive Live Stream"| UI

    Orch --> PSM["ProviderSessionManager"]
    PSM --> Drivers["Provider Drivers (Claude / Codex / Antigravity / ACP...)"]
    Drivers -->|"Normalized Provider Events"| Ingest["ProviderEventIngestor"]
    Ingest --> ES

    Orch --> WT["WorktreeService (git worktree)"]
```

### 5.1 核心编排子系统
1. **Thread & Run 状态机（`RunExecutionService` / `ProviderTurnControlService`）**：
   - 线程状态：`idle` -> `preparing` -> `queued` -> `starting` -> `running` -> `waiting`（等待审批/用户提问/子任务完成）-> `completed` / `interrupted` / `failed` / `cancelled`。
   - **消息队列（`QueuedRunOrder`）与中途引导（`Steer`）**：线程忙碌时，新消息可自动排队、随时编辑/重排/取消，或一键 `promote_to_steer` 注入当前正在执行的 Turn。
   - **跨 Provider / 跨模型热切换（`ProviderSwitchService` + `ContextHandoffService`）**：在同一线程中切换智能体或模型时，自动按目标模型的 `ContextBudget` 打包上下文交接摘要，实现无缝续写。
2. **多智能体委托与 Worktree 隔离（`Delegation` & `WorktreeService`）**：
   - 支持 `shared`（共享当前工作区）与 `worktree`（自动执行 `git worktree add` 创建独立分支与隔离目录，可选 `startFromOrigin` 并自动运行项目 `runOnWorktreeCreate` 脚本）。
   - 子任务完成、失败或需要人工确认时，通过 `DelegatedCompletionDelivery` 自动唤醒父线程（Reactive Wakeup），支持结构化 `outputSchema` 校验返回。
   - 支持 **Thread Fork**（从历史会话轮次分叉出新线程）与 **Merge Back**（将子线程上下文合并回父线程）。
3. **内置 Orchestrator MCP Server（`LiberCode.Core.Mcp`）**：
   - 应用启动时在本地随机回环端口启动轻量 HTTP/SSE MCP 服务（并提供 Stdio Bridge 可执行参数 `libercode --mcp-bridge` 供不支持 HTTP MCP 的 CLI 调用）。
   - 自动向启动的每个智能体会话注入编排工具集：`orchestrator_capabilities`、`delegate_task`、`task_status`、`task_cancel`、`t3_thread_*`（对应 `lc_thread_*` 并兼容别名）、`worktree_*`、`link_pull_request`、`watch_pull_request`、`schedule_task`、`request_secret`、`preview_*`、`html_render`。

### 5.2 对话时间轴

- 点击「工作了…」整行可收起或重新展开该轮活动，完成回复始终显示。活动汇总、命令、读取与搜索、思考摘要和同一文件的多次编辑各自保留展开状态。命令输出有独立开关，文件编辑可定位到差异检查器中的对应改动。
- 每条活动的标题行依次显示展开箭头、类型图标和具体内容，右侧显示时间及文件增删统计。用放大镜、终端、气泡和铅笔分别表示读取与搜索、执行命令、思考摘要和文件编辑，类型名称供辅助技术读取。
- 悬停 Markdown 正文中的文件链接时，在链接旁显示完整路径及可用的文件大小。移出链接后隐藏提示，点击仍可打开相应的文件或差异。
- 展开活动时，后续消息随内容重排，输入框固定在滚动区下方。时间轴左缘标记悬停预览对应轮次的用户消息和回复摘要，点击滚动到该轮。
- 当用户离开会话底部时，在输入框上方居中显示「滚动到底部」。点击后滚到当前会话的最后一条消息，回到底部即隐藏；手动滚回底部也隐藏。任务流式更新时，已在底部的视图跟随新内容，正在阅读历史的视图保留当前位置。终端展开后，按钮跟随输入框上移。
- Markdown 正文支持有序列表、无序列表、混合嵌套和 GFM 表格。子项逐级缩进，长条目的换行与该项正文起始位置对齐，嵌套子列表结束后继续父级编号。表头与数据列对齐，单元格可换行并可包含行内代码。

---

## 6. NativeAOT 兼容与跨平台工程规范（对齐 KeeDesk）

### 6.1 NativeAOT 零反射铁律
完全沿用 `KeeDesk.csproj` 的 Release 编译配置：
- `PublishAot=true`、`TrimMode=full`、`IlcOptimizationPreference=Size`、`IlcFoldIdenticalMethodBodies=true`、`StripSymbols=true`、`JsonSerializerIsReflectionEnabledByDefault=false`。
- **所有 JSON 契约**：统一注册在 `[JsonSerializable]` 标记的 `LiberCodeJsonContext` 中（覆盖 RPC 消息、Provider NDJSON 事件、MCP Tool Schema、本地设置文件）。
- **所有 Avalonia 视图绑定**：强制开启 `AvaloniaUseCompiledBindingsByDefault=true`，所有 AXAML 声明 `x:DataType`。
- **ViewLocator 零反射**：复用 `KeeDesk.Generators` 中的 `ViewLocatorGenerator`，在编译期静态生成 `switch (viewModel)` 映射。
- **Trimmer 保护**：维护 `Roots.xml` 及 `<TrimmerRootAssembly Include="Avalonia.Themes.Fluent2" />`。

### 6.2 平台支持矩阵与 GitHub Actions 发布流水线（对齐 KeeDesk）

| 平台 | Runtime Identifier | 构建环境 | 打包产物 | 特殊配置 |
| :--- | :--- | :--- | :--- | :--- |
| **macOS** | `osx-arm64`, `osx-x64` | `macos-latest` (Apple Silicon 单机双架构编译) | `.dmg`, `.zip` | `codesign` 签名 + `xcrun notarytool` 公证 + `stapler` 装订；`App.plist` + `zh-Hans.lproj` / `en.lproj` |
| **Windows** | `win-x64`, `win-arm64` | `windows-2022` | `.zip` | `net10.0-windows10.0.19041.0` |
| **Windows 7 兼容** | `win7-x64` | `windows-2022` | `.zip` | `-p:Win7Compat=true`（`YY-Thunks 1.2.3` + `VC-LTL 5.3.1`） |
| **Linux** | `linux-x64`, `linux-arm64` | `ubuntu:20.04` 容器（glibc 2.31 基线） | `.AppImage`, `.deb`, `.rpm` | `clang` + `lld` NativeAOT 链接 |

GitHub Actions 4 文件结构与 KeeDesk 保持一致：
- `.github/workflows/ci.yml`：主分支 push / PR 触发，并发取消旧构建，从 `VERSION` 读取版本并调用 `build.yml` + `macos.yml`。
- `.github/workflows/build.yml`：可复用工作流，负责 Windows（含 `win7-x64`）与 Linux（`ubuntu:20.04` 容器）发布与打包。
- `.github/workflows/macos.yml`：可复用工作流，负责 macOS 双架构发布、P12 证书导入、签名、打包 `.dmg/.zip`、公证与装订。
- `.github/workflows/release.yml`：`v*` Tag 触发，从 `CHANGELOG.md` 提取 Release Notes，汇总所有平台产物发布 GitHub Release。

---

## 7. 待确认需求点（Open Questions）

在进入 Phase 0 编码前，有 1 个需求细节建议确认：
1. **关于「基本的发送请求功能」与「界面布局跟 Postman 对齐」**：
   - 方案中已按您强调的 **「T3 Code 主窗口布局是交互精髓，保持一致」** 作为主体框架，并融合了 Postman 的多标签页检查器工作台体验。
   - 请确认：您是否还希望在 LiberCode 中内置一个轻量级 **HTTP/API 请求调试标签页（类似 Postman 的发请求面板）**，还是该句仅为描述通用请求发送（即向 AI Agent 发送对话请求）？
2. **关于远程云端功能（T3 Connect / Clerk / Relay）**：
   - LiberCode 作为去中心化的开源替代品，默认**完全本地运行、零账号绑定、零遥测**；远程环境优先通过 **SSH / Tailscale 直连** 实现。是否符合您的预期？
