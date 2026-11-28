# LiberCode 双轨并行开发计划（Dual-Track Roadmap & Progress）

> **开发模式**：参考 `PostDesk` 成功实践，采用 **A/B 双轨并行 + 里程碑合龙联调** 模式：
> - **Track A（Codex 子代理 · UI 专家）**：严格按已定稿的 [LiberCode.figcraft](../design/LiberCode.figcraft) 与 [TECHNICAL_DESIGN.md](TECHNICAL_DESIGN.md) 高保真实现 Avalonia 12.2 静态界面、自定义控件、样式 Token、Light/Dark 主题、macOS/Win/Linux 标题栏与 22 项设置中心视图。
> - **Track B（主代理 · 核心引擎与集成）**：负责 `.NET 10 + NativeAOT` 工程底座、全平台 CI/CD、SQLite EventStore/ProjectionStore、真实 Provider CLI/ACP 协议驱动（Claude / Codex / Antigravity / ACP Registry）、Git/Worktree、PTY 终端、内置 Orchestrator MCP Server 及 A/B 合龙联调。
>
> **状态图例**：`[x]` 已完成 · `[~]` 进行中 · `[ ]` 待开始

---

## 里程碑总览

```mermaid
flowchart LR
    M1["M1 ✅\n工程底座、CI/CD 与 NativeAOT 验证"] --> M2A["M2 · Track A (Codex)\n高保真 Avalonia 12 静态 UI 与设置中心"]
    M1 --> M2B["M2 · Track B (主代理)\nSQLite 编排引擎 + 真实 P0 Provider 驱动"]
    M2A --> M3["M3\n首次合龙联调与 NativeAOT 回归"]
    M2B --> M3
    M3 --> M4["M4\n右侧 Diff/Files/Preview + 真实 PTY 终端"]
    M4 --> M5["M5\n内置 Orchestrator MCP 与多智能体 Worktree 编排"]
    M5 --> M6["M6\n全量 Provider、DevOps 生态与 v1.0.0 发布"]
```

---

## M1：工程底座、全平台 CI/CD 与首次 NativeAOT 基线验证（当前阶段）

- [x] **M1.1 Solution 与 6 项目骨架**（`LiberCode.sln`：`Generators`、`Contracts`、`Core`、`Providers`、`LiberCode`、`Core.Tests`）
- [x] **M1.2 品牌图标资产导出**（从 `design/LiberCode.figcraft` 导出 `app_icon_macos.png`、`app_icon.png` 并生成 `app_ico.ico`）
- [x] **M1.3 全平台打包脚本与 GitHub Actions 4 文件流水线**（对齐 `KeeDesk`：`ci.yml`、`build.yml`、`macos.yml`、`release.yml`、`package.osx-app.sh`、`package.win.ps1`、`App.plist`）
- [x] **M1.4 基础领域契约、11 Provider 目录、内存编排状态机与最小主窗口壳**
- [x] **M1.5 首次 `dotnet build` + `dotnet test` + 本机 Release `NativeAOT` 发布验证**（Debug 构建 0 错误、3/3 单测通过、Release `osx-x64` NativeAOT 单文件 23 MB 零 AOT/Trim 警告）

---

## M2：A/B 双轨并行开发（核心加速期）

### Track A（Codex 子代理 — 严格负责 `src/LiberCode/Styles/`, `Controls/`, `Views/`, `ViewModels/`）
- [x] **A.1 视觉 Token 与三平台窗口壳打磨**（已完成 `Tokens.axaml`、`Controls.axaml`、`Icons.axaml`、`LinuxWindowDecorations.axaml` 与 40px 跨平台标题栏）
- [x] **A.2 左侧边栏与全部高频交互浮层**（已完成 `WorkspaceSidebar.axaml`、`WorkspaceFlyout.axaml`）
- [x] **A.3 主对话时间轴与多层级嵌套折叠控件**（已完成 `MessagesTimeline.axaml`、`MarkdownBody.cs`、三层嵌套折叠、左缘缩略导航、内联文件链接与交互卡片）
- [x] **A.4 Composer 与统一双栏模型/权限选择器**（已完成 `Composer.axaml`、`ProviderModelPicker.axaml`、横向四格权限分段条、排队与 Steer）
- [x] **A.5 右侧多标签检查器与 22 项设置中心窗口**（已完成 `RightPanelTabs.axaml`、`TerminalDrawer.axaml`、`SettingsWindow.axaml`）

### Track B（主代理 — 严格负责 `src/LiberCode.Contracts/`, `LiberCode.Core/`, `LiberCode.Providers/`, `tests/`）
- [x] **B.1 SQLite 持久化内核（EventStore + ProjectionStore + FTS5）**（已完成 `SqliteOrchestrationEngine`，WAL + FTS5 全文检索 + Fork + 零反射 AOT 序列化）
- [x] **B.2 真实 P0 智能体协议驱动（进程管道流式归约）**（已完成 `ProviderProbeService`、`ClaudeCliDriver` NDJSON、`CodexCliDriver` JSONL；待 M3 后扩展 ACP 双向长连接）
- [x] **B.3 编排状态机增强与工作区服务**（已完成 `GitWorkspaceService`：分支/numstat/diff/worktree/行范围读取）
- [x] **B.4 核心引擎与协议回归单元测试**（6/6 覆盖 SQLite 持久化重开、FTS5 搜索、Claude/Codex 流式解析、Git 行读取）

---

## M3：首次合龙联调与 NativeAOT 回归 ✅

- [x] **M3.1 ViewModel 接线**：已完成 `App.axaml.cs`、`WorkspaceViewModel.cs`、`InspectorViewModel.cs` 与 `SqliteOrchestrationEngine`（`~/.libercode/libercode.db` WAL + FTS5 全文检索）及本地文件实时读取的合龙联调。
- [x] **M3.2 端到端构建与单元测试**：全解决方案 `dotnet build` **0 警告 0 错误**，`dotnet test` **6/6 通过**（379 ms）。
- [x] **M3.3 Release NativeAOT 全量零警告验证**：`osx-x64` Release NativeAOT + `TrimMode=full` 发布成功（单文件原生可执行程序 **25 MB**，0 AOT/Trim 警告）。

---

## M4：右侧高阶检查器、真实 ACP/CLI 路由与持久化终端 ✅

- [x] **M4.1 跨平台持久化终端引擎**：实现 `TerminalSession`（macOS/Linux `zsh`/`sh` + Windows `cmd.exe`）并接入 `TerminalDrawer` 多标签实时命令执行与流式输出。
- [x] **M4.2 真实 Git Unified Diff 解析与右侧检查器联动**：实现 `UnifiedDiffParser` 与 `InspectorViewModel` 实时 `git diff HEAD` 加载。
- [x] **M4.3 标准 ACP 客户端驱动与 ProviderRouter**：实现 `AcpClientDriver`（JSON-RPC 2.0 over stdio：`initialize` / `session/new` / `session/prompt` / `session/update` 零反射解析）与 `ProviderRouter`，接入 `ComposerViewModel`（可通过 `LIBERCODE_LIVE_CLI=1` 开启实机 CLI/ACP 流式调用）。

---

## M5：内置 Orchestrator MCP Server 与多智能体 Worktree 编排 ✅

- [x] **M5.1 零反射 MCP Server 与 `--mcp-bridge` Stdio 桥接**：实现 `OrchestratorMcpServer`（`orchestrator_capabilities`、`delegate_task`、`task_status`、`task_cancel`、`lc_thread_list`/`read` 及 `t3_thread_*` 兼容别名），并接入 `LiberCode --mcp-bridge` 原生无头入口。
- [x] **M5.2 子智能体委托与 Git Worktree 隔离**：实现 `WorktreeManager`（真实 `git worktree add/list/remove`）与 `DelegationCoordinator`（父子线程生命周期追踪、取消与 `TaskSettled` Reactive Wakeup）。

---

## M6：全量 11 Provider、DevOps 生态与跨平台打包回归 ✅

- [x] **M6.1 补齐全量 11 Provider 驱动路由**：在 `ExtendedDrivers.cs` 与 `ProviderRouter` 中完整注册 `Claude`、`Codex`、`Antigravity`、`ACP Registry`、`Cursor`、`OpenCode`、`Grok`、`Kiro`、`Fx`、`Pi`、`Muse` 全部 11 项驱动。
- [x] **M6.2 自动化、DevOps 与密钥基础服务**：实现 `ScheduledTaskService`（含恒定时间 HMAC-SHA256 Webhook 验签）、`GitHubSourceControlService`（零反射 PR/Issues JSON 解析）与 `EphemeralSecretDelivery`（0600 一次性密文文件投递与擦除）。
- [x] **M6.3 Linux 全套打包脚本与资源补齐**：落盘 `package.linux.sh`、`LiberCode.desktop`、`LiberCode.appdata.xml`、`DEBIAN/control` 与 `rpm/SPECS/build.spec`，与 KeeDesk CI 矩阵 100% 闭环。
- [x] **M6.4 最终全量回归测试与 Release NativeAOT 验证**：16 / 16 单元测试通过，0 警告 0 错误，macOS Release NativeAOT 单文件构建通过。
