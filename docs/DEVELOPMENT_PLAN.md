# LiberCode 开发计划与进度（v3 升级版 · 基于 `LiberCode-v2.figcraft`）

> 本页保留最初里程碑，不按当前实际状态更新每条历史记录。以 [当前差距总账](CURRENT_GAP_AUDIT.md) 查看已落地、仅核心与待验项。

[查看当前 T3 Code 功能对齐与验收表](T3CODE_PARITY_PLAN.md)。

> **当前基线（2026-11-30）**：
> - **M1–M6 工程与后端底座已完成**（commit `0eb96bf`）：`.NET 10 + Avalonia 12.2 + NativeAOT` 6 项目解决方案、SQLite WAL/FTS5 编排引擎、全量 11 Provider 驱动（Claude / Codex / ACP / Cursor / OpenCode / Grok / Kiro / Fx / Pi / Muse）、Git/Worktree、TerminalSession、内置 Orchestrator MCP (`--mcp-bridge`)、4-Workflow CI/CD 与 20/20 单元测试通过。
> - **最新设计基准**：[design/LiberCode-v2.figcraft](../design/LiberCode-v2.figcraft)（8 页 / 740 帧中英双语高保真设计稿，覆盖工作区、会话与工作流、设置与工具、右侧多表面检查器）。
> - **未提交工作区进展**：已由前序会话落地静态预览骨架（`ProviderLogos/`、`UiStrings.tsv`、`InlineFileChip`、`PreviewDialog`、`IsStaticPreview` 及初步 View/ViewModel 改版，当前 Debug 构建 0 警告 0 错误，单测 20/20 通过），但仍存在与 `LiberCode-v2.figcraft` 细节偏差（悬浮卡、对话详情面板、右侧多表面、设置浮层等）以及 `App.axaml.cs` 仍停留在 `staticPreview: true` 尚未完成真实后端合龙的问题。
>
> **状态图例**：`[x]` 已完成 · `[~]` 进行中 · `[ ]` 待开始

---

## 主子代理协作原则（Claude 子代理模式）

- **主 Agent（统筹与验收）**：
  - 负责任务拆解、排期、按**覆盖面**并行分派、盯进度；
  - 多个子 Agent 结果或共享文件需求冲突时由主 Agent 裁决；
  - **测试与整合全归主 Agent**：`dotnet build` / `dotnet test` / `dotnet publish` / 完整回归与最终真机验收；
  - 及时清理子 Agent 遗留的 worktree、临时分支、临时脚本与中间产物。
- **子 Agent（Claude · 专注交付）**：
  - **严格禁止执行任何构建、测试、类型检查或运行命令**（禁止 `dotnet build` / `dotnet test` / `dotnet run` / `dotnet publish` / `mvn` / `gradle` / `npm` / `yarn` 等，哪怕用于自检）；
  - **早提交、早返回**：尽快交出可交付代码与变更清单，不长时间反复打磨；
  - **严守边界**：只修改分派到的覆盖面文件，不扩散范围；如需要新增共享 Token/Icon/ViewModel 属性，在返回报告中列出清单交由主 Agent 统一整合。

---

## 里程碑总览

```mermaid
flowchart LR
    M16["M1–M6 ✅\n工程底座、11 Provider、MCP、CI/CD"] --> M7["M7 🔄 (Wave 1 并行)\nLiberCode-v2.figcraft 四大覆盖面 UI 对齐"]
    M7 --> M7I["M7 合龙验收\n主代理解决冲突 + 构建/单测/预览核对"]
    M7I --> M8["M8 (Wave 2 并行)\n撤除静态预览 + 真实后端全量合龙"]
    M8 --> M9["M9\n全量回归、NativeAOT 发布与清理收尾"]
```

---

## M1–M6：工程底座与后端内核（已完成 ✅）

- [x] **M1 工程底座与 CI/CD**：6 项目 `LiberCode.sln`、品牌图标（macOS 安全边距 + Win/Linux 满铺）、4-Workflow GitHub Actions（`ci.yml` / `build.yml` / `macos.yml` / `release.yml`）、全平台打包脚本。
- [x] **M2–M3 核心引擎与首次合龙**：`SqliteOrchestrationEngine`（WAL + EventStore + FTS5 + Fork）、`GitWorkspaceService`、`ClaudeCliDriver` / `CodexCliDriver`。
- [x] **M4–M5 终端、ACP 与多智能体编排**：`TerminalSession`、`UnifiedDiffParser`、`AcpClientDriver`、`ProviderRouter`、`OrchestratorMcpServer`（`--mcp-bridge`）、`WorktreeManager`、`DelegationCoordinator`。
- [x] **M6 全量 11 Provider 与 DevOps 服务**：`ExtendedDrivers.cs`、`ScheduledTaskService`（HMAC-SHA256）、`GitHubSourceControlService`、`EphemeralSecretDelivery`、`UpdateService`。

---

## M7：按 `LiberCode-v2.figcraft` 四大覆盖面并行对齐 UI（Wave 1 · 已完成 ✅）

> 四个独立覆盖面并行派发给 Claude 子代理，文件归属严格隔离，零冲突并行推进：

- [x] **M7.1 覆盖面 A — 左侧工作区栏、悬停卡片与会话详情浮层**（Claude 子代理）
  - 参照设计稿 Page 1/5（工作区）与 Page 2/6（会话与工作流）
  - 补齐会话悬停卡片（项目、分支与 PR）内边距与层级、置顶/运行中/已收尾行悬停操作、多选与右键菜单（含自动收尾/暂缓/复制/归档/删除）、拖拽排序视觉反馈、左侧栏拖拽调宽与阈值收起；
  - 像素级对齐 `ThreadDetails` 对话详情悬浮面板（尺寸、内边距、设备/编辑器区、分支/提交推送、改动统计、关系菜单、之前的智能体折叠与展开）。
  - 归属文件：`Views/WorkspaceSidebar.axaml(.cs)`、`Views/WorkspaceFlyout.axaml`、`Views/ThreadDetails.axaml(.cs)`。

- [x] **M7.2 覆盖面 B — 主对话时间轴、Composer 与模型权限选择器**（Claude 子代理）
  - 参照设计稿 Page 1/5 与 Page 2/6
  - 对齐 `MessagesTimeline`（展开的工具记录、命令运行中、最终回复流式输出、回复这条回答、内联文件链接与右键菜单、Markdown 链接/PR/代码块）；
  - 对齐 `Composer`（审批/提问横幅、排队消息列表、语音状态、发送/停止、附件与计划模式按钮）与 `ProviderModelPicker`（供应商 Logo、模型列表、底部横向四格权限分段条与焦点态）。
  - 归属文件：`Views/MessagesTimeline.axaml(.cs)`、`Views/Composer.axaml(.cs)`、`Views/ProviderModelPicker.axaml(.cs)`、`Controls/MarkdownBody.cs`、`Controls/InlineFileChip.cs`。

- [x] **M7.3 覆盖面 C — 右侧多表面检查器与底部终端抽屉**（Claude 子代理）
  - 参照设计稿 Page 4/8（右侧栏：68 帧）与 Page 2/6（终端抽屉）
  - 对齐 `RightPanelTabs` 全部表面：打开工具面板选择器、浏览器（URL/参考链接/Issue/PR）、右侧终端、文件与图片预览、统一 Diff / 工具调用 Diff（360px 最小宽度）、拉取请求、已关联项、设备、侧聊；
  - 对齐 `TerminalDrawer` 底部终端抽屉及从 Markdown 命令栏一键执行入口。
  - 归属文件：`Views/RightPanelTabs.axaml(.cs)`、`Views/TerminalDrawer.axaml(.cs)`。

- [x] **M7.4 覆盖面 D — 连续滚动设置中心与全部设置浮层**（Claude 子代理 + 主代理补齐 code-behind 事件接线）
  - 参照设计稿 Page 3/7（设置与工具：10 帧）
  - 对齐 `SettingsWindow`（`900×760` 连续滚动与左侧锚点同步）及全部 9 个设置浮层：语言菜单、Theme、Settings scope、Checkout scope、Add provider、Provider instance、Add environment、Restore device defaults、Appearance reset confirmation。
  - 归属文件：`Views/SettingsWindow.axaml(.cs)`、`ViewModels/SettingsViewModel.cs`、`ViewModels/SettingsNavigationIcons.cs`。

- [x] **M7.5 Wave 1 主代理整合与验收**（主 Agent 独占）
  - 合入共享 Token（`Tokens.axaml`），修复 `InlineFileChip.cs` 与 `SettingsWindow.axaml.cs` 编译接线；
  - `dotnet build LiberCode.sln` **0 警告 0 错误**，`dotnet test` **20 / 20 通过**。

---

## M8：撤除静态预览与真实后端全量合龙（Wave 2 · 已完成 ✅）

- [x] **M8.1 覆盖面 A — 应用入口、SQLite 持久化、会话元数据与设置持久化**（Codex `gpt-6.2-sol`）
  - `App.axaml.cs` / `Program.cs` 默认切换回 `SqliteOrchestrationEngine`（`~/.libercode/libercode.db`），保留 `--preview` 命令行参数用于静态演示；
  - 持久化置顶、暂缓、归档、自动收尾策略、手动排序、Worktree 路径与应用设置（语言/主题）。
- [x] **M8.2 覆盖面 B — 真实 Provider 流式会话、队列、Steer、中断与审批闭环**（Codex `gpt-6.2-sol`）
  - `ComposerViewModel` 接入 `ProviderRouter` 真实 CLI/ACP 流式事件、排队发送、Steer、取消中断、审批横幅闭环与后台 `ProviderProbeService` 探测。
- [x] **M8.3 覆盖面 C — 右侧多表面检查器与终端真实数据合龙**（Codex `gpt-6.2-sol` + 主代理绑定 `RightPanelTabs.axaml`）
  - `Files` / `Diff` 接入 `GitWorkspaceService` & `UnifiedDiffParser`；
  - `Pull Request` / `Linked Items` 接入 `GitHubSourceControlService`（异步非阻塞、无 `gh`/无远端时优雅降级）；
  - `TerminalDrawer` 与右侧 `Terminal` 接入真实 `TerminalSession` 并补齐 `TerminalTab.IsSelected`。

---

## M9：主代理最终验收与清理收尾（待开始）

- [ ] **M9.1 全量构建与单元测试回归**（`dotnet build` 0 警告 0 错误 + 补齐新逻辑单测并全绿）
- [ ] **M9.2 Release NativeAOT (`TrimMode=full`) 零警告构建与 `--mcp-bridge` 冒烟验证**
- [ ] **M9.3 清理所有临时文件、worktree 与分支，准备提交推送**

## M10：提供方与 T3 Code 对齐清单

对照 T3 Code 提交 `73c1866fc8ff6106457c73ac6e3c21d659e33304`。每项以实际授权、检测和运行行为验收。[上游源码](https://github.com/pingdotgg/t3code/tree/73c1866fc8ff6106457c73ac6e3c21d659e33304)

1. **ACP Registry**
   - [x] 在提供方配置窗口搜索官方目录，按主机架构选择预编译二进制、npm 或 uv 分发。
   - [x] 安装明确版本，校验目录声明的 SHA-256，重启后复用安装，保留本地命令入口。
   - [x] 安装后检测 ACP 会话、模型和智能体声明的登录方式。
   - [ ] 验收各平台分发实例和提供方专有认证交互。
2. **Cursor SDK**
   - [x] 安装固定版本的官方 SDK，通过浏览器授权或实例 API 密钥连接。
   - [x] 按实例校验凭据和过期时间，读取 Cursor 模型目录，使用 SDK 启动和继续会话。
   - [ ] 用 Cursor 账号验收真实授权、退出后重连、模型选项和多轮交互。
3. **远程设备**
   - [x] 添加和验证已有 OpenSSH 设备，按设备展示和持久化实例。
   - [x] 在 SSH 设备上检测 CLI、登录并运行会话，使用设备上的凭据和工作目录。
   - [ ] 对齐 T3 Code 的远程服务部署、设备配对、重连和远程 SDK、Registry 管理。需要已连接的远程测试设备进行验收。
4. **托管登录**
   - [x] 使用 Codex App Server 发起 ChatGPT 浏览器授权，验证对应登录完成事件，并为每个 LiberCode 实例保留独立的 Codex 账号目录。
   - [x] 从实例账号目录检测状态、读取模型并运行 Codex，支持退出账号。
   - [ ] 对齐 T3 Code 直接 OAuth 客户端与托管环境策略。独立客户端注册和托管服务为这一阶段的前置条件。
