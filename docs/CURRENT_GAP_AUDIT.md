# 当前差距总账：LiberCode v0.1.35

2026-12-08。审计基线为 `origin/main` 的 [`1949da1`](https://github.com/pengpercy/LiberCode/tree/1949da1)，即 [v0.1.35](https://github.com/pengpercy/LiberCode/releases/tag/v0.1.35)。另核对了当时对齐分支独有的 [`4743f0b`](https://github.com/pengpercy/LiberCode/commit/4743f0b76fa408d16c2add4aa2427ee9d17fd302)：共享 Markdown 自动换行按钮不再悬停高亮，**不属于 v0.1.35 的已发布能力**。本账核对项目原有 16 个 docs 文件、42 项总表及各专项，而不是重新穷举最新版 T3 的所有功能。上游依据沿用各专项标注的固定提交，不混用为同一个 T3 版本。

**看状态，不看批次完成率。** 已实现：固定范围已有可消费入口，未发现明确的同范围实现缺口；待验：该行主要缺运行证据，不应直接排成重写；部分：至少一个明确的实现缺口，可能同时待实机；仅底座：有类型/算法/测试，但主功能没有生产入口。F 组是单独的产品范围；「仅底座」不是建议现在上云，更不是降低安全限制。未定位到入口是对当前版本的结论，不是对未公开分支的断言。

42 项主状态互斥：**24 部分实现、7 只有底座、9 主要待验、2 已实现**。前两类合计 31 项还有代码或产品入口差距，其中 F01–F05 是单独范围；不同专项可能指向同一个 ID，不重复计数。

## 应先处理什么

1. **P0：Git 的明确发布入口。** 当前「提交并推送」调用 `git add -A`、固定提交描述和无显式目标的 `git push`，没有消费已实现的发布预检、选择性暂存和失败续接。先加准确的目标/变更确认和可重试状态，再接 PR 或多仓；不能把一个替身传输的通过计为完成（D03/D04）。
2. **P0：长会话与真实 Mac 回归。** 先锁定长工具组滚动锚点、首开更新卡、Codex 同线程缓存与权限、Pi 自动找 CLI。把可复现失败与「尚无实机」分开归档（A02/A08/C02/E04/E05）。用户已在 0.1.34 用显式路径看到了 Pi 模型；这不是 0.1.35 自动搜索的实机验收。
3. **P1：桌面闭环。** 在现有布局内补 Claude/Antigravity 的同轮引导、真实语音或隐藏预览式入口、Mac/Windows PTY、工作流 UI；每项先验证生产入口，不再只增加纯核心夹具。
4. **另立项：远程控制面。** 远程 SDK、配对、中继、公开 Webhook、Web/手机客户端、访客与外部 Secret Provider 不和桌面修复混算，先确定产品和授权边界。

## 42 项逐项复核

| ID | 状态 | 当前代码证据 → 实际剩余 |
|---|---|---|
| A01 偏好 | 已实现 | [设置与存储入口](../src/LiberCode/ViewModels/SettingsViewModel.cs)：聊天偏好已有持久化和回退；其他设备/项目选项归 A04，不重复计。 |
| A02 引导 | 部分 | [引导协议与界面](T3CODE_NATIVE_STEER.md)：只有握手确认的本机 Codex 原生同轮纯文本引导；Claude、Antigravity、SSH 的同轮引导及附件/引用能力未接，真实 Codex 待验。显式排队不是引导。 |
| A03 发送键 | 已实现 | [Composer 实际输入](../src/LiberCode/Views/Composer.axaml.cs)：三种策略已接线；Mac IME、系统修饰键属于验收。 |
| A04 设置作用域 | 部分 | [设置](../src/LiberCode/ViewModels/SettingsViewModel.cs)、[工作树选择](../src/LiberCode/ViewModels/WorktreeDraftOptions.cs)：新会话默认工作区已有设备/项目和 SSH 检出覆盖；不能从页面标记推定所有设置都按同层级读写，须逐字段建立作用域与优先级；真实 SSH 另验。 |
| A05 编辑器 | 部分 | [草稿撤销](../src/LiberCode/Views/Composer.DraftUndo.cs)：原生文本、Markdown 围栏与撤销已有。结构化富文本编辑和同等操作粒度未完成；不是要求换成浏览器编辑器。 |
| A06 草稿/暂存 | 部分 | [暂存](../src/LiberCode/ViewModels/ComposerStash.cs)、[新会话草稿](../src/LiberCode/ViewModels/NewThreadDraft.cs)、[旧消息操作](../src/LiberCode/ViewModels/MessageActions.cs)：同会话富内容、本项目跨会话纯文字、文件草稿及编辑分叉都有；跨会话/跨项目富内容、原会话原生检查点回退再执行未接。新会话浮层高级模型字段需要逐项验证重开及不兼容回退，不以已有模型 ID 恢复当作全部通过。 |
| A07 附件 | 部分 | [Composer 附件](../src/LiberCode/ViewModels/ComposerAttachment.cs)、[落盘](../src/LiberCode.Core/Persistence/SentAttachmentStore.cs)：本机校验、图片与草稿已有；跨设备附件同步/下载、完整大文件准备与取消生命周期未闭环。 |
| A08 搜索/历史 | 待验 | [会话查找](../src/LiberCode/ViewModels/ThreadFindViewModel.cs)、[侧栏搜索](../src/LiberCode/ViewModels/SidebarSearch.cs)、[缩略轨](../src/LiberCode/Controls/TimelineMinimapRail.cs) 有真实入口；长历史的搜索到达位置、锚点、分页和实际性能待把合成回归落实到真机。 |
| A09 计划/审批/问答 | 部分 | [计划入口](../src/LiberCode/ViewModels/ComposerProviderPlans.cs)、[控件专项](T3CODE_CHAT_CONTROL_STATES.md)：单题单选、自填/收起、一次性审批已有；同题多选、提问附件与更细的提供方权限能力未闭环。敏感输入和持续权限不能默认加入。 |
| A10 键位与无障碍 | 部分 | [现有键位设置](../src/LiberCode/ViewModels/PickerShortcutSettings.cs)、[导入核心](../src/LiberCode.Core/Orchestration/PickerShortcutProfileImport.cs)：模型键位已可重绑，文件导入没有生产入口；全局命令面板不等于局部选择器，VoiceOver、非美式键盘与触控要真机验。 |
| A11 分享/目标/标签 | 部分 | [提示链接](../src/LiberCode.Core/Composer/PromptSharePreview.cs)、[标签](../src/LiberCode/ViewModels/MainWindowViewModel.ThreadTags.cs)：本机标签、目标和离线推荐已有；标签筛选、提供方目标自动续跑、上下文驱动的推荐及跨端分享未接。 |
| B01 队列与恢复 | 待验 | [SQLite 队列](../src/LiberCode.Core/Persistence/SqliteComposerQueue.cs) 有真实本机路径与已确认回执；Mac 双实例、崩溃和真实提供方时序待验。跨端队列见 F 组，不承诺外部 API exactly-once。 |
| B02 收尾与保存 | 待验 | [结算写入](../src/LiberCode.Core/Orchestration/TurnSettlementWrite.cs)：已有提供方完成/本地收尾和重复回执防重；仍需平台写锁、退出边界实测。历史检查点回滚另归 B04。 |
| B03 上下文交接 | 待验 | [交接](../src/LiberCode.Core/Orchestration/ConversationContextHandoff.cs)、[续接范围](../src/LiberCode.Core/Orchestration/ProviderContinuationScope.cs)：有真实路由与可见历史降级；真实 Codex↔Claude、账户边界、预算和实际保留内容未取得实测证据。 |
| B04 检查点回滚 | 仅底座 | [Git 只读预检](../src/LiberCode.Core/Git/GitRollbackPreflight.cs) 与独立的 [会话分叉](../src/LiberCode.Core/Orchestration/ThreadFork.cs) 不是联动回滚；未接 Git 检查点捕获/持久映射、提供方恢复、变更前确认和失败保护。 |
| B05 会话状态 | 待验 | [侧栏入口](../src/LiberCode/Views/WorkspaceSidebar.axaml)、[SQLite](../src/LiberCode.Core/Persistence/SqliteOrchestrationEngine.cs)：完成/归档、稍后、置顶和排序已有本机路径；旧数据库跨版本、恢复与多窗实测待签收。 |
| B06 导入 | 待验 | [原生历史解析](../src/LiberCode.Providers/NativeSessionImport.cs)：Codex、Claude、Pi 已有本机导入路径和脱敏用例；各新版 CLI 实际历史、复杂路径迁移、导入后可续实例和跨设备不作已验承诺。 |
| B07 委派 | 待验 | [桌面编排](../src/LiberCode/ViewModels/AgentOrchestration.cs)：本地调度、状态、问答和取消已有；真实宿主管道、父子授权和界面结算在 Mac/其他平台未签收。 |
| C01 驱动/模型发现 | 部分 | [检测路由](../src/LiberCode.Providers/ProviderDetectionService.cs)：主要驱动已接。Pi、OpenCode、Antigravity、Fx、Kiro、ACP 等仍有具体差距，见下表；不能按驱动数量判全对齐。 |
| C02 Codex / Claude | 部分 | [启动和续聊记录](PROVIDER_STARTUP_PARITY.md#跨轮连续性与上下文重放边界)：兼容本机 Codex 已加载原生线程的复用已发布；没有真实缓存计量。Claude 仍以 CLI 为主，试验长驻有条件，不是完整 T3 SDK、动态权限/审批和同轮引导。 |
| C03 Cursor / ACP | 部分 | [Cursor SDK](../src/LiberCode.Providers/CursorSdkProvider.cs)、[ACP v2](../src/LiberCode.Providers/AcpPreviewTurn.cs)：本机安装/目录与 ACP v1 有入口；v2 为有边界的可选预览，Cursor 复用 worker 而非完整 Agent 生命周期；真实认证、各平台分发、远端安装待验或未接。 |
| C04 用量/收藏 | 部分 | [会话内用量](../src/LiberCode.Core/Persistence/SqliteLocalUsage.cs)、[额度恢复](../src/LiberCode/ViewModels/ConversationUsageLimit.cs)：模型收藏、本机用量、有限续跑已有；缺统一账户额度总览、全部提供方实时窗口及跨端偏好。 |
| C05 SSH / OAuth | 部分 | [执行作用域](../src/LiberCode/ViewModels/ProviderExecutionScope.cs)、[启动配置](../src/LiberCode.Providers/ProviderSetup.cs)：SSH CLI 路由和本机 Codex 账号隔离已有；远程服务部署/SDK/Registry 管理和独立托管 OAuth 客户端/政策未接。 |
| D01 项目 | 待验 | [项目作用域](../src/LiberCode.Core/Projects/SidebarProjectScope.cs)、[侧栏](../src/LiberCode/Views/WorkspaceSidebar.axaml)：现有项目/归档/排序经本机接线；主侧栏复杂多选、同名设备和真实 SSH 隔离待验，不先打成缺功能。 |
| D02 多仓 / 工作树 | 部分 | [工作树](../src/LiberCode.Core/Projects/ManagedProjectWorktrees.cs)、[管理](../src/LiberCode.Core/Git/WorktreeManager.cs)：本机工作树及嵌套/未提交变更保护有实现；缺跨仓完整生命周期和操作/回退的一致入口；复杂 submodule/sparse 与真实 SSH 待验。 |
| D03 Git 发布 | 部分 | [按钮真实处理器](../src/LiberCode/ViewModels/ThreadDetailsViewModel.cs) 与 [核心状态机](../src/LiberCode.Core/Git/GitPublicationWorkflow.cs) 未连接；缺生产 PR 创建/目标确认、部分成功恢复、只续 PR 和多仓编排。 |
| D04 Diff / 审查 | 部分 | [检查器](../src/LiberCode/ViewModels/InspectorPreview.cs)、[选择性暂存](../src/LiberCode.Core/Git/GitSelectiveStage.cs)、[行锚点](../src/LiberCode.Core/Git/GitReviewAnchor.cs)：真实 Diff 可读；核心测试不能替代界面，未见与桌面 Diff 相连的 hunk 选暂存、行内评论提交和审查闭环。 |
| D05 终端 | 部分 | [普通终端](../src/LiberCode.Core/Terminal/TerminalSession.cs)、[Linux PTY 真实入口](../src/LiberCode/ViewModels/LocalPtyTerminal.cs)：默认流式终端和显式本机 Linux PTY 都存在。缺 Mac PTY、Windows ConPTY、SSH PTY/resize 及跨平台真实交互验证；不按全无 PTY 重做。 |
| D06 浏览与预览 | 部分 | [预览地址](../src/LiberCode.Core/Preview/PreviewAddressPolicy.cs)、[PDF](../src/LiberCode/ViewModels/InspectorPdfPreview.cs)、[图像](../src/LiberCode/ViewModels/InspectorRasterPreview.cs)：本机有界 PDF/栅格图和 URL 状态已有；未见完整原生 WebView、端口发现/转发、页面退出/设备模拟闭环。 |
| D07 仓库 / 工单 | 部分 | [GitHub 集成](../src/LiberCode.Core/Integrations/GitHubSourceControlService.cs)：识别 GitLab/Azure/Bitbucket 的 URL 不等于集成；缺非 GitHub 的生产适配、Jira/Linear 与共享鉴权。 |
| D08 项目动作 | 部分 | [按范围路由](../src/LiberCode/ViewModels/ScopedProjectAction.cs)、[动作目标验证](../src/LiberCode.Core/Projects/ProjectActionRoute.cs)：手动动作和受控导入已有；T3 项目级启动/生命周期脚本的触发时机及跨机语义不等价。导入默认不自动执行应保留。 |
| D09 语音/快照/HTML | 部分 | [语音按钮](../src/LiberCode/Views/Composer.axaml) 仅联到 [状态切换](../src/LiberCode/ViewModels/ComposerViewModel.cs)；[媒体预检](../src/LiberCode.Core/Preview/LocalMediaPreviewPolicy.cs) 不是网页截图。缺真实录音、权限/转写、内联音频、网页快照与隔离 HTML 渲染。 |
| E01 后台宿主 | 部分 | [Mac 注册](../src/LiberCode/Helpers/ScheduledWorkerRegistration.cs)、[后端入口](../src/LiberCode/Helpers/ScheduledWorkerBootstrap.cs)：显式授权的 Mac 定时运行已接；不能迁移既有前台运行，也非通用常驻后台，Win/Linux 等价宿主未见。 |
| E02 定时任务 | 部分 | [设置](../src/LiberCode/Views/ScheduledTasksSettingsView.axaml)、[运行](../src/LiberCode/ViewModels/MainWindowViewModel.ScheduledTasks.cs)、[Webhook 监听](../src/LiberCode/Helpers/ScheduledWebhookListener.cs)：本地耐久调度、已登记 SSH、工作树、受限 Mac 后台、回环 Webhook 都已接。尚未覆盖本地 Codex 以外的后台目标、退出后接收、公开入口/中继；当前 XAML 仍有独立高级展开区，内含后台及 Webhook；对齐 T3 的触发方式入口时，只迁移任务本身的选择与配置，系统后台开关仍保持全局。 |
| E03 工作流 / triage | 仅底座 | [手动 runner](../src/LiberCode.Core/Automation/WorkflowManualRunner.cs)、[结果日志](../src/LiberCode.Core/Persistence/SqliteWorkflowTerminalJournal.cs)：有仅 Core 的依赖编排、取消、超时及投影，未见桌面管理/编辑入口、真实步骤执行器/恢复及 triage 服务。 |
| E04 更新与诊断 | 部分 | [更新器](../src/LiberCode.Core/Updates/MacAppUpdateInstaller.cs)、[本机诊断](../src/LiberCode.Core/Diagnostics/LocalDiagnosticLog.cs)：Mac 原位替换、缓存和失败回滚路径已接；脚本在系统 `open` 返回成功后清理备份，没有新进程业务就绪确认。Win/Linux 尚无同等原位流程；真实不重复下载、重启版本、回滚/备份清理和偶发退出原因待验。 |
| E05 性能 | 待验 | [可重复基线](LOCAL_PERFORMANCE_BASELINES.md) 已有 Linux 合成时间/分配量；发布版 NativeAOT 冷启动、真实 Mac 长会话滚动/内存、统一 p50/p95 和门槛未签收。 |
| F01 多端同步 | 仅底座 | [投影](../src/LiberCode.Core/Sync/ReadOnlyProjection.cs)、[版本协商](../src/LiberCode.Contracts/ReadOnlySyncVersionNegotiation.cs)：有快照/增量重放；无向客户端提供该协议的服务、认证连接和多端编辑。 |
| F02 连接 / 中继 | 仅底座 | [SSH 运行边界](../src/LiberCode/ViewModels/ProviderExecutionScope.cs) 不是 T3 Connect；无 Tailscale 集成、设备配对、桌面远程主机部署、Relay 和重连控制面。 |
| F03 访客共享 | 仅底座 | [离线访客判定](../src/LiberCode.Core/Sync/ReadOnlyGuestPolicy.cs)：无邀请/令牌签发、访客路由、组织策略生效和用户界面。 |
| F04 移动端 | 仅底座 | [只读投影](../src/LiberCode.Core/Sync/ReadOnlyProjection.cs)：离线本机快照不是手机应用；无移动客户端、通知、移动端审批/队列。 |
| F05 外部密钥 | 仅底座 | [临时凭据交付](../src/LiberCode.Core/Secrets/EphemeralSecretDelivery.cs)、[引用策略](../src/LiberCode.Core/Secrets/CredentialReferencePolicy.cs)：本机凭据和受限短期引用有实现；未接第三方 vault/1Password、环境管理策略和远程撤销分发。 |

## 专项中仍需保留的差距

### 提供方：哪些已有，哪些不是等价实现

| 提供方 | 还缺什么；哪些不能算缺 |
|---|---|
| Codex | 本机兼容实例保持已加载 thread，授权逐轮隔离；旧 CLI、自定义参数、SSH 仍走兼容路线。真实三轮、空闲回收、换账号/MCP 及 `cached_input_tokens` 必须单验。运行重试的真实 503 与配额续跑待验，不主动制造配额耗尽。 |
| Claude | 本机原生初始化与 CLI resume 已有；显式试验长驻限特定配置。缺 SDK 等价的常驻查询、同轮引导确认、更完整动态 MCP/审批和网关分层配置；订阅、API Key、自定义网关需分开验。 |
| Antigravity | 安装轻探测和人工 ACP 刷新已分开；缺 T3 托管安装、兼容公告、浏览器辅助、多候选优先策略及原生同轮引导；真正 Google 登录/代理待验。 |
| Pi | [桌面修复](../src/LiberCode.Providers/PiProviderDetection.cs) 与 [失效链接跳过](../src/LiberCode.Providers/ProviderSetup.cs) 已进 v0.1.35；仍缺 T3 的实例环境覆盖/桌面登录 shell PATH 对齐、版本建议、独立无扩展文本生成探针、扩展服务等级、实际 `/compact` 路径。不将自定义目录失败等同于模型选择器过滤。 |
| OpenCode | 外部 HTTP 健康/目录和本地 CLI 都有；缺 T3 所管理的本机 HTTP 进程和 OpenCode v2，原生恢复及真实登录不能由目录推定。 |
| Cursor SDK / Grok Build | 现有 Cursor SDK worker 可复用，Agent/权限不等价于长驻复用；目录缓存、重试/版本策略仍不同。xAI Grok CLI 与 T3 Grok Build 不是同一个驱动，不可按名合并。 |
| ACP Registry | v1 安装、探测、认证提示已有；v2 仍是可选预览，缺通用附件、实时推理、完整协议/后台/SSH 与默认迁移；部分实时文本、受限图片和当轮审批**已经有**，旧文档的文本限定是历史阶段。 |
| Kiro / Fx / Muse | Kiro 未接 Agent 切换及推理预设；Fx 远端自定义后端目录、跨后端目录合并/缓存、权限控制未移植；Muse 的可读模型不能证明已登录，真实认证、会话恢复、兼容版本及端到端运行仍需验。 |

### 早期设计稿额外列出的承诺

这些不另加到 42 项分母；它们是各项目下应继续核对的可见入口。

- [设置通用行](../src/LiberCode/ViewModels/SettingsViewModel.cs) 有保存机制，但设置值可重开不等于消费者已接通。当前 `Devices` 有 iOS Simulator、Android Emulator、`agent-device` 字段，未见对应探测/执行适配；`Voice` 并未调用 Apple Speech/Whisper；`SnapShot` 的窗口/区域选项未见对应系统捕获（D09）。
- 稳定/预览版设置选项不能证明支持预发布：现行 [产品更新说明](APPLICATION_UPDATES.md) 和更新服务走稳定版。界面字号/字体、自定义 CSS、Idle Compaction、日志级别/导出、预览设备尺寸等旧稿项目只在接线和行为都有证据后签收（A04/D06/E04）。
- 设置页的 [PR/Issue 示例条目](../src/LiberCode/ViewModels/SettingsViewModel.cs) 是固定文字，不能当作实际仓库状态；真正的读取入口在 [右栏](../src/LiberCode/ViewModels/InspectorPreview.cs)。多模型发送则有 [真实发送路径](../src/LiberCode/ViewModels/ComposerViewModel.cs)，并非占位；进行多模型时不会把能力不明的消息当作已原生引导（A02/C01/D07）。

### 对话与实机签收

- G1–G4：实时工作计时、待交接分隔线、命令展开/高亮、用户及支持路径的助手图片、通用代码块、HTTP 外开、触控揭示均有生产入口。缺所有提供方的实时事件映射、跨设备/远端附件呈现、内联音频；HTML/Mermaid 不当作桌面缺陷自动启用。洞察嵌套有深度和语法边界。
- G5–G8：实际剩余合并到 A02/A05–A11/B01–B04/B07/C02。旧消息编辑分叉≠同线程 rewind，独立工作树≠已自动回退；提问多选与附件、会话级持续审批没有用假按钮补齐。日期、消息动作、原生剪贴板、滚动跟尾、放大图和模型交接按 [M01–M16](T3CODE_CHAT_ACCEPTANCE.md#macos-15-原生-ab待验) 验。不要用「8/8 云端批次」替代 Mac 通过。
- 定时任务：用真实仓库/受权 SSH 检查目标稳定性，再在安装版 Mac 验 LaunchAgent、重启、睡眠和撤销，回环 Webhook 单独验；不能把「退出后定时新轮」写成「现有对话继续跑」。
- 用量限制：只有经确认原会话和可信重置时间的适配器才排续跑；Cursor SDK/Vibe 仅提示，OpenCode/Muse 不自动续跑。真实账户窗口、同会话只恢复一次、重启/取消留痕单独验。
- 更新和诊断：Mac 用同一个升级过程核对下载复用、About、原位置重启和 Pi 配置保留；退出故障用脱敏时间/PID/阶段证据确认，不把历史 SIGHUP 线索当已修复根因。Win/Linux 适配、原生菜单、IME、VoiceOver 与实际多屏 DPI/装包验证另列。
- 产品决策：技术设计仍问是否需要 Postman 式 HTTP 调试页、托管/Relay。没有批准结论前，不把构想当产品承诺，也不把 T3 受管服务当当前桌面阻塞。

## 本次复测

- 在云电脑跑固定基线的 Core Release，严格编译；1,998 通过，5 个可选性能测试跳过。另 1 个宿主命名管道用例因已知云沙箱限制未列入运行。没有用本次结果替代真实账号、macOS 图形、系统签名、应用替换或 SSH。
- 在同一 SHA 重新跑 `--only work`：浅色和深色均在 [可见工作组标题定位](../tests/LiberCode.ChatUi.Smoke/ChatControlChecks.cs#L171-L189) 报 `Sequence contains no matching element`，是既有无头回归，尚未定位为应用缺陷还是夹具滚动时序。单独的 `progressive-work` 大组展开、`scheduled-settings` 与 `update-dialog-first-open` 通过，不能掩盖滚动失败。

## 原有 16 份文档怎么用

| 文档 | 本次定位 / 发现 |
|---|---|
| [开发计划](DEVELOPMENT_PLAN.md) | 里程碑历史。静态预览阻塞、20 项测试和 M9「待开始」不是当前状态；托管测试/公开发布已有，原生 AOT 矩阵与 IPC 实机单列。 |
| [技术架构设计](TECHNICAL_DESIGN.md) | 设计意图，不是实现证明。22 设置模块和驱动「100%」、跨平台 PTY、WebView、HTTP/SSE、签名公证不能照抄为现状。 |
| [42 项总表](T3CODE_PARITY_PLAN.md) | 保留原 ID、证据和批次历史；以本账纠正 D05/E01/E02；B38–B75 不再作为剩余需求数。 |
| [启动专项](PROVIDER_STARTUP_PARITY.md) | 早批的「不共享 Codex / ACP 文本限定」已被后批推进；后批仍未完成所有 SDK、协议和平台。Pi 和真机边界见上。 |
| [对话计划](T3CODE_CHAT_PARITY_PLAN.md) | G1–G8 与两组复审保留为实施历史；后续工作和验收分别归表，不把旧差异重复建单。 |
| [对话验收](T3CODE_CHAT_ACCEPTANCE.md) | M01–M16 与真实账号矩阵是验收清单，不是测试通过记录。 |
| [对话控件](T3CODE_CHAT_CONTROL_STATES.md) | 状态重放证据；保留多选、审批、媒体等刻意边界。 |
| [原生引导](T3CODE_NATIVE_STEER.md) | Codex 路径和其他驱动未实现边界，不能将排队算成引导。 |
| [额度限制](T3CODE_USAGE_LIMIT_PARITY.md) | 查看每个驱动有无提示、休眠/续跑资格及取消，不误作账户额度总览。历史长工作组失败要单独复测。 |
| [定时任务](T3CODE_SCHEDULED_TASKS.md) | 现行界面与本机能力；替代总表早期「只读预览」表述。 |
| [定时任务进阶](T3CODE_SCHEDULED_ADVANCED_PLAN.md) | 三批交付与范围；明确本机监听、用户授权、真实远端/后台待验。设置界面是否仍有独立区块以当前 XAML 为准。 |
| [应用更新](APPLICATION_UPDATES.md) | 实际产品行为；Mac 更新有边界，Windows/Linux 不等价，菜单文字应取当前源码。 |
| [诊断](DIAGNOSTICS.md) | 脱敏观测与运维步骤，不是偶发退出根因已解决。 |
| [性能基线](LOCAL_PERFORMANCE_BASELINES.md) | 云端指标和命令；不当作 Mac / NativeAOT / 网络性能。 |
| [跨平台备忘](CROSS_PLATFORM_NOTES.md) | 从其他项目同步的参考；跨平台自替换及各平台视觉建议不是 LiberCode 已交付证明。 |
| [Pi 上游许可](T3CODE_PI_PROBE_LICENSE.txt) | 原样保留，属于许可文件，不计入差距或测试。 |

**维护规则**：历史表仍保存原始勘验上下文；新结果只更新本账的 ID、源码入口、证据类别和剩余范围。未做真实运行不写「已验」，仅有 UI 标签不写「可用」，已留存分支未发布不写「已上线」。
