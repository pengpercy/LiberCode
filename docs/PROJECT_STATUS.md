# LiberCode 项目现状与待办

2026-12-08。审计基线为 `origin/main` 的 [`1949da1`](https://github.com/pengpercy/LiberCode/tree/1949da1)，即 [v0.1.35](https://github.com/pengpercy/LiberCode/releases/tag/v0.1.35)。另核对了当时对齐分支独有的 [`4743f0b`](https://github.com/pengpercy/LiberCode/commit/4743f0b76fa408d16c2add4aa2427ee9d17fd302)：共享 Markdown 自动换行按钮不再悬停高亮，**不属于 v0.1.35 的已发布能力**。本页是 docs 唯一的现行说明，合并原有 15 篇 Markdown 的有效内容，保留 42 项的编号。原始计划、各轮执行记录及性能样本仍可在 [v0.1.35 文档快照](https://github.com/pengpercy/LiberCode/tree/1949da1a091e71e5873dca1627c400ad6ba8285c/docs) 查阅；其实施进度以本页为准。上游对照使用固定的 [总表 82eacef](https://github.com/pingdotgg/t3code/tree/82eacef94bbaeb8a6b223e29efa1be3209025984)、[提供方 f0a9d81](https://github.com/pingdotgg/t3code/tree/f0a9d81650bbb327e05e58dee3c57ef8efab2cae) 和 [Pi 9e6c499](https://github.com/pingdotgg/t3code/tree/9e6c4996610c8df359b47cdd8a6ff7fa797bf348) 等专项版本，不视为重新穷举最新 T3。

**看状态，不看批次完成率。** 已实现：固定范围已有可消费入口，未发现明确的同范围实现缺口；待验：该行主要缺运行证据，不应直接排成重写；部分：至少一个明确的实现缺口，可能同时待实机；仅底座：有类型/算法/测试，但主功能没有生产入口。F 组是单独的产品范围；「仅底座」不是建议现在上云，更不是降低安全限制。未定位到入口是对当前版本的结论，不是对未公开分支的断言。

v0.1.35 审计基线的 42 项主状态互斥：**24 部分实现、7 只有底座、9 主要待验、2 已实现**。前两类基线合计 31 项有实现差距；F01–F05 是单独范围。当前分支以逐项状态和各组变更为准；不同专项可能指向同一个 ID，不重复计数。

完成九组实施后，按同一口径复核对齐分支：**30 部分、1 只有底座、9 主要待验、2 已实现**。原先 7 个只有底座的项目中，6 个已有具体入口，但不因此改标「全部对齐」。组数衡量本次实施批次，42 项编号衡量功能差距，二者不混计。

## 项目和发布边界

现有桌面应用使用 .NET 10、Avalonia 12.2、SQLite，应用发布目标配置了 NativeAOT 全裁剪。桌面主路径不依赖 Electron；某些官方提供方仍需要自身运行时。主窗口、两栏设置、模型选择器和右侧检查器沿用当前布局。对齐目标是行为，不是复制上游框架、托管服务或权限默认值。

[应用构建配置](../src/LiberCode/LiberCode.csproj) 和 [发布工作流](../.github/workflows/release.yml) 是打包事实源；[v0.1.35 公开资产](https://github.com/pengpercy/LiberCode/releases/expanded_assets/v0.1.35) 有 Intel、Apple Silicon、Windows 和 Linux 的相应构建。产物存在不证明签名、公证、运行或升级均已在各架构签收。日常验证在本地运行，不编辑或手动触发 GitHub Actions。

## 应先处理什么

1. **P0：Git 的明确发布入口。** v0.1.35 的「提交并推送」会 `git add -A` 并向隐式目标推送。第 1–5 组已在对齐分支提供精确确认、续推送、同仓 PR 和文本片段暂存；跨仓发布及完整检查点回滚仍未完成（B04/D02–D04）。
2. **P0：长会话与真实 Mac 回归。** 先锁定长工具组滚动锚点、首开更新卡、Codex 同线程缓存与权限、Pi 自动找 CLI。把可复现失败与「尚无实机」分开归档（A02/A08/C02/E04/E05）。用户已在 0.1.34 用显式路径看到了 Pi 模型；这不是 0.1.35 自动搜索的实机验收。
3. **P1：桌面闭环。** 验证 Claude/Antigravity 的实际同会话回执，并在现有布局内补真实语音、网页预览、Mac/Windows PTY 和工作流 UI；每项先验证生产入口，不再只增加纯核心夹具。
4. **另立项：远程控制面。** 远程 SDK、配对、中继、公开 Webhook、Web/手机客户端、访客与外部 Secret Provider 不和桌面修复混算，先确定产品和授权边界。

## 42 项逐项复核

| ID | 状态 | 当前代码证据 → 实际剩余 |
|---|---|---|
| A01 偏好 | 已实现 | [设置与存储入口](../src/LiberCode/ViewModels/SettingsViewModel.cs)：聊天偏好已有持久化和回退；其他设备/项目选项归 A04，不重复计。 |
| A02 引导 | 部分 | [引导协议与界面](#native-steer)：本机 Codex 有可验证原生同轮引导；支持的本机 Claude 与 Antigravity 在活动会话接收纯文本跟进，只有正向回执才入历史。原生协议未证明同轮时显示会话跟进，不当作排队或同轮；SSH、附件和引用仍未接，真实 CLI 待验。 |
| A03 发送键 | 已实现 | [Composer 实际输入](../src/LiberCode/Views/Composer.axaml.cs)：三种策略已接线；Mac IME、系统修饰键属于验收。 |
| A04 设置作用域 | 部分 | [设置](../src/LiberCode/ViewModels/SettingsViewModel.cs) 只显示实际消费的选项；设备默认权限持久化，现有项目默认权限和工作区优先级保留。未联动的旧示例项不可编辑；复杂真实 SSH 和设备间差异另验。 |
| A05 编辑器 | 部分 | [草稿撤销](../src/LiberCode/Views/Composer.DraftUndo.cs)：原生文本、Markdown 围栏与撤销已有。结构化富文本编辑和同等操作粒度未完成；不是要求换成浏览器编辑器。 |
| A06 草稿/暂存 | 部分 | [暂存](../src/LiberCode/ViewModels/ComposerStash.cs)、[手动草稿交换](../src/LiberCode/Views/Composer.DraftExchange.cs)：同项目暂存可带本机附件；手动文件只填同项目同会话的空草稿，不自动发送。在线跨端写入、跨项目富内容与原会话回退仍未接。 |
| A07 附件 | 部分 | [Composer 附件](../src/LiberCode/ViewModels/ComposerAttachment.cs)、[落盘](../src/LiberCode.Core/Persistence/SentAttachmentStore.cs)：本机可准备、核验和取消图片/文件，手动草稿文件可验证附件快照；在线跨设备附件同步和下载仍未接。 |
| A08 搜索/历史 | 待验 | [会话查找](../src/LiberCode/ViewModels/ThreadFindViewModel.cs)、[侧栏搜索](../src/LiberCode/ViewModels/SidebarSearch.cs)、[缩略轨](../src/LiberCode/Controls/TimelineMinimapRail.cs) 有真实入口；长历史的搜索到达位置、锚点、分页和实际性能待把合成回归落实到真机。 |
| A09 计划/审批/问答 | 部分 | [计划入口](../src/LiberCode/ViewModels/ComposerProviderPlans.cs)、[问答入口](../src/LiberCode/ViewModels/ComposerProviderQuestions.cs)：单选、自填、收起、一次性审批，以及 OpenCode 本机多选与受管问答附件已有；未验证外部共享存储、任意受限或凭据表单，其他提供方不据此开放附件。 |
| A10 键位与无障碍 | 部分 | [命令面板](../src/LiberCode/Views/WorkspaceCommandPalette.cs) 新增全局搜索/执行、键盘/焦点及控件名称，保留原会话搜索快捷键。模型键位的文件导入、预览、撤销已接；真机 VoiceOver、非美式键盘和触控仍待验。 |
| A11 分享/目标/标签 | 部分 | [提示链接](../src/LiberCode.Core/Composer/PromptSharePreview.cs)、[标签](../src/LiberCode/ViewModels/MainWindowViewModel.ThreadTags.cs)：本机标签与相交筛选、目标和仅填空白草稿的离线建议已有；提供方目标自动续跑、上下文推荐、在线跨端共享未接。 |
| B01 队列与恢复 | 待验 | [SQLite 队列](../src/LiberCode.Core/Persistence/SqliteComposerQueue.cs) 有真实本机路径与已确认回执；Mac 双实例、崩溃和真实提供方时序待验。跨端队列见 F 组，不承诺外部 API exactly-once。 |
| B02 收尾与保存 | 待验 | [结算写入](../src/LiberCode.Core/Orchestration/TurnSettlementWrite.cs)：已有提供方完成/本地收尾和重复回执防重；仍需平台写锁、退出边界实测。历史检查点回滚另归 B04。 |
| B03 上下文交接 | 待验 | [交接](../src/LiberCode.Core/Orchestration/ConversationContextHandoff.cs)、[续接范围](../src/LiberCode.Core/Orchestration/ProviderContinuationScope.cs)：有真实路由与可见历史降级；真实 Codex↔Claude、账户边界、预算和实际保留内容未取得实测证据。 |
| B04 检查点回滚 | 部分 | [Codex 检查点](../src/LiberCode.Core/Git/ConversationCheckpoint.cs) 随同线程已确认的原生轮次落盘，可只读核验同一账户、会话、检出与分支；仅单工作区干净提交。不做 Git 写入或原生 rewind；独占预留、回滚前暂存与跨 Git/提供方/SQLite 的失败补偿仍缺。 |
| B05 会话状态 | 待验 | [侧栏入口](../src/LiberCode/Views/WorkspaceSidebar.axaml)、[SQLite](../src/LiberCode.Core/Persistence/SqliteOrchestrationEngine.cs)：完成/归档、稍后、置顶和排序已有本机路径；旧数据库跨版本、恢复与多窗实测待签收。 |
| B06 导入 | 待验 | [原生历史解析](../src/LiberCode.Providers/NativeSessionImport.cs)：Codex、Claude、Pi 已有本机导入路径和脱敏用例；各新版 CLI 实际历史、复杂路径迁移、导入后可续实例和跨设备不作已验承诺。 |
| B07 委派 | 待验 | [桌面编排](../src/LiberCode/ViewModels/AgentOrchestration.cs)：本地调度、状态、问答和取消已有；真实宿主管道、父子授权和界面结算在 Mac/其他平台未签收。 |
| C01 驱动/模型发现 | 部分 | [检测路由](../src/LiberCode.Providers/ProviderDetectionService.cs)：主要驱动已接。Pi、OpenCode、Antigravity、Fx、Kiro、ACP 等仍有具体差距，见下表；不能按驱动数量判全对齐。 |
| C02 Codex / Claude | 部分 | [启动和续聊记录](#provider-runtime)：兼容本机 Codex 已加载原生线程的复用已发布；没有真实缓存计量。Claude 的 CLI 已有 UUID 确认的活动会话引导；完整 T3 SDK、动态权限/审批、真实 CLI 原生段边界仍待复核。 |
| C03 Cursor / ACP | 部分 | [Cursor SDK](../src/LiberCode.Providers/CursorSdkProvider.cs)、[ACP v2](../src/LiberCode.Providers/AcpPreviewTurn.cs)：本机安装/目录与 ACP v1 有入口；v2 为有边界的可选预览，Cursor 复用 worker 而非完整 Agent 生命周期；真实认证、各平台分发、远端安装待验或未接。 |
| C04 用量/收藏 | 部分 | [本地用量](../src/LiberCode.Core/Persistence/SqliteLocalUsage.cs) 与 [账户窗口](../src/LiberCode/ViewModels/SettingsAccountUsage.cs)：显式刷新可读取可核验的本机 ChatGPT Codex 账户额度；缺失与真实零分开显示，不推算账单。续跑不采用面板估算，只接受能核验原账户及会话的限制事件。其他提供方与 SSH 暂未接账户读数。 |
| C05 SSH / OAuth | 部分 | [执行作用域](../src/LiberCode/ViewModels/ProviderExecutionScope.cs) 与 [注册远端 ACP v2](../src/LiberCode.Providers/RegisteredRemoteAcp.cs) 核验已登记设备及实际远端工作目录。只接已安装 ACP 的手动文本，不复制本机秘密、附件或 MCP；远端 SDK、平台部署和托管 OAuth 未接。 |
| D01 项目 | 待验 | [项目作用域](../src/LiberCode.Core/Projects/SidebarProjectScope.cs)、[侧栏](../src/LiberCode/Views/WorkspaceSidebar.axaml)：现有项目/归档/排序经本机接线；主侧栏复杂多选、同名设备和真实 SSH 隔离待验，不先打成缺功能。 |
| D02 多仓 / 工作树 | 部分 | [多仓工作树](../src/LiberCode.Core/Projects/ManagedProjectWorktrees.cs) 避免重复检出身份和嵌套路径撞到文件、符号链接或 gitlink；创建/恢复先核验各目标，不强删未确认归属或已变更的检出。复杂 submodule/sparse、真实 SSH 和所有仓库统一回滚仍待补验。 |
| D03 Git 发布 | 部分 | [会话详情](../src/LiberCode/ViewModels/ThreadDetailsViewModel.cs) 可仅续推送；实际目标、分支、提交和检查点均复核，不重复提交。可查看或确认创建同仓 github.com PR；发出后结果不明则只核验已有 PR。跨 fork、Enterprise 和多仓依次发布未接。 |
| D04 Diff / 审查 | 部分 | [检查器](../src/LiberCode/ViewModels/InspectorDiffHunks.cs) 可查看「索引 → 工作区」的普通文本片段、选择性暂存；确认时复核完整索引、HEAD、文件和差异。片段备注只加到当前对话草稿，不发送；行级审查闭环与超大、二进制、路径或模式变更仍缺。 |
| D05 终端 | 部分 | [交互入口](../src/LiberCode.Core/Terminal/InteractivePtySession.cs) 区分 macOS native PTY、Windows ConPTY、已核验 SSH PTY、原有 Linux PTY 与普通重定向。Mac/Win 和真实 SSH 服务须单独实测，不能把 Linux 替身当作三端签收。 |
| D06 浏览与预览 | 部分 | [本机网页预览](../src/LiberCode/ViewModels/InspectorLocalWeb.cs) 在 Linux 只发现当前终端所属且已验证的回环端口，加载静态文本、HTML 或栅格图。拒绝重定向与网络 PDF；本地 PDF 仍需明确打开。完整 WebView、端口转发、设备模拟和其他平台发现未接。 |
| D07 仓库 / 工单 | 部分 | GitHub 保持既有范围；GitLab.com 已接当前仓库的显式只读议题与合并请求检查，可信归属后才读取。不会保存临时令牌或自动发工单/评论；自建 GitLab、Azure/Bitbucket、Jira/Linear 与组织授权仍缺。 |
| D08 项目动作 | 部分 | [本机自动动作](../src/LiberCode.Core/Projects/ProjectLifecycleConsent.cs) 须对当前项目、精确命令与工作树事件单独授权；旧配置与导入不自动运行。Linux 已验证有界输出和进程组回收；macOS 待真机验，Windows/SSH 仅手动。 |
| D09 语音/快照/HTML | 部分 | [输入区媒体](../src/LiberCode/ViewModels/ComposerMediaInput.cs) 接 Linux 本机录音和离线转写，明确操作后只写当前草稿；屏幕区域选取走可用的本机工具并走附件入口。不是网页截图、在线转写或内嵌音频；实机麦克风与平台权限待验。 |
| E01 后台宿主 | 部分 | [Mac](../src/LiberCode/Helpers/ScheduledWorkerRegistration.cs) 与 [Linux 用户 systemd](../src/LiberCode/Helpers/LinuxScheduledWorkerRegistration.cs) 都要求单独授权。Linux 支持明确安装的 .deb，不开启 linger、不补跑登出漏掉的时段；Windows 便携 ZIP、AppImage 与无用户 systemd 的系统不启用。 |
| E02 定时任务 | 部分 | [设置与触发方式](../src/LiberCode/Views/ScheduledTasksSettingsView.axaml) 支持本机耐久调度、已登记 SSH、工作树与回环 Webhook。后台须明确授权本机 Codex 在项目原目录新建会话；Linux 不继承 Mac 授权，应用退出后不托管现有前台任务、不继续接收 Webhook。公网与中继另列。 |
| E03 工作流 / triage | 部分 | [桌面入口](../src/LiberCode/Views/LocalWorkflowWindow.cs) 可编辑本机定义、预览、确认后执行内置步骤，并保存执行历史；失败依赖不运行，应用重开将旧运行标中断而非重发。任意命令、Agent、远程步骤与外部 triage 未接。 |
| E04 更新与诊断 | 部分 | [下载验证](../src/LiberCode.Core/Updates/UpdatePackage.cs) 绑定官方平台发布包、SHA 与类型，未验证文件不提交给安装/手动入口。Mac 原有就绪确认和原位替换不变；Win/Linux 下载后交给用户手动更新，不执行、提权或改权限。真实安装、签名实例和跨平台回滚仍待验。 |
| E05 性能 | 待验 | [本机基线](#local-validation) 已测 Headless 首帧、真实子进程长输出与 550 轮虚拟列表。复现并修了展开后虚拟列表回收刚点击的标题；对比 p50/p95 仅同环境。真实桌面输出、macOS NativeAOT 冷启动与长期内存仍待验。 |
| F01 多端同步 | 部分 | [回环读取](../src/LiberCode.Core/Sync/LoopbackReadOnlySyncServer.cs) 使用固定 TLS 身份、版本协商、获准的显示范围、快照/增量。UI 只发布用户明确审阅的摘录，默认不监听。不提供远程数据库或跨端写入。 |
| F02 连接 / 中继 | 部分 | [本机配对](../src/LiberCode/ViewModels/SettingsDevicePairing.cs) 支持一次性请求、严格原范围重新认证、撤销与清理；只在本机回环验证。无 Tailscale、跨网连接或 Relay，未部署远程主机。 |
| F03 访客共享 | 部分 | 本机配对受逐项目独立开关、审批、范围、过期、撤销与只读限制。关闭后撤销在途/重连权限，重新打开不恢复旧凭据；没有组织身份、多租户、公开邀请或真实外部访客。 |
| F04 移动端 / 离线网页 | 部分 | [离线副本](../src/LiberCode.Core/Sync/ReadOnlyOfflinePage.cs) 用浏览器展示明确批准的静态文本，支持窄屏，不运行 JavaScript、没有远端请求。不是实时 Web/手机客户端，不可编辑或远程撤回已保存文件。 |
| F05 外部密钥 | 仅底座 | [内存交付](../src/LiberCode.Core/Secrets/ExternalCredentialLookup.cs) 提供默认关闭的一次性、精确环境/项目/实例/账户密钥读取，读取后复核撤销；临时值交付后清零。假 Vault 已接测试，不等于安装真实 1Password 或已接生产 UI。 |

## 专项中仍需保留的差距

<a id="provider-runtime"></a>

### 提供方：哪些已有，哪些不是等价实现

| 提供方 | 还缺什么；哪些不能算缺 |
|---|---|
| Codex | 本机兼容实例保持已加载 thread，授权逐轮隔离；旧 CLI、自定义参数、SSH 仍走兼容路线。真实三轮、空闲回收、换账号/MCP 及 `cached_input_tokens` 必须单验。运行重试的真实 503 与配额续跑待验，不主动制造配额耗尽。 |
| Claude | 本机 CLI resume、受限试验长驻、通过 UUID 回执的 priority:next 纯文本会话引导已有。未移植完整 SDK、动态 MCP、认证/网关分层或 SSH 引导；实际跨原生结果边界不标成同轮。 |
| Antigravity | 托管本机 1.5+ 在原请求仍由本轮持有时可发同会话第二个 ACP prompt；只按成功回执记录。T3 原生传输本身没有 CAS 式原轮回执。托管安装、浏览器辅助、实际 Google 登录/代理格外待验。 |
| Pi | v0.1.35 已跳过失效路径。对齐分支的受管本机 Pi 保存已验证的原生会话标识，`/compact` 在确切的持久会话中走原生 RPC，支持空闲调用，也支持持久会话继续生成时的调用；首轮刚启动、尚无可核验记录时不开放。配置或工作区改变时不继承权限或回放。实例环境覆盖、登录 shell、扩展探针及真实 CLI 待验。 |
| OpenCode | 受管本机 v1 有认证回环、原生恢复和问答附件；已验证 v2 启动身份时通过私有 ACP 表单回答。外部 HTTP/SSH 不读本机私有附件，v2 不等同于全面移植 T3 原生 HTTP 客户端，真实已登录实例待验。 |
| Cursor SDK / Grok Build | 现有 Cursor SDK worker 可复用，Agent/权限不等价于长驻复用；目录缓存、重试/版本策略仍不同。xAI Grok CLI 与 T3 Grok Build 不是同一个驱动，不可按名合并。 |
| ACP Registry | v1 安装、探测、认证提示已有；v2 仍是可选预览，缺通用附件、实时推理、完整协议/后台/SSH 与默认迁移；部分实时文本、受限图片和当轮审批**已经有**，旧文档的文本限定是历史阶段。 |
| Kiro / Fx / Muse | Kiro Agent 选择、Fx 后端目录与缓存仍缺；Muse 现可续接经确认的本机 MSP 原生会话。仅严格证明确切账户/工作区且返回明确 sessionNotFound 才接续交接；真实认证、旧版本和 SSH 不算通过。 |

### 早期设计稿额外列出的承诺

这些不另加到 42 项分母；它们是各项目下应继续核对的可见入口。

- [设置通用行](../src/LiberCode/ViewModels/SettingsViewModel.cs) 有保存机制，但设置值可重开不等于消费者已接通。当前 `Devices` 有 iOS Simulator、Android Emulator、`agent-device` 字段，未见对应探测/执行适配；`Voice` 并未调用 Apple Speech/Whisper；`SnapShot` 的窗口/区域选项未见对应系统捕获（D09）。
- 稳定/预览版设置选项不能证明支持预发布：现行 [产品更新说明](#updater) 和更新服务走稳定版。界面字号/字体、自定义 CSS、Idle Compaction、日志级别/导出、预览设备尺寸等旧稿项目只在接线和行为都有证据后签收（A04/D06/E04）。
- 设置页的 [PR/Issue 示例条目](../src/LiberCode/ViewModels/SettingsViewModel.cs) 是固定文字，不能当作实际仓库状态；真正的读取入口在 [右栏](../src/LiberCode/ViewModels/InspectorPreview.cs)。多模型发送则有 [真实发送路径](../src/LiberCode/ViewModels/ComposerViewModel.cs)，并非占位；进行多模型时不会把能力不明的消息当作已原生引导（A02/C01/D07）。

<a id="chat-acceptance"></a>

### 对话与实机签收

- G1–G4：实时工作计时、待交接分隔线、命令展开/高亮、用户及支持路径的助手图片、通用代码块、HTTP 外开、触控揭示均有生产入口。缺所有提供方的实时事件映射、跨设备/远端附件呈现、内联音频；HTML/Mermaid 不当作桌面缺陷自动启用。洞察嵌套有深度和语法边界。
- G5–G8：实际剩余合并到 A02/A05–A11/B01–B04/B07/C02。旧消息编辑分叉≠同线程 rewind，独立工作树≠已自动回退；提问多选与附件、会话级持续审批没有用假按钮补齐。日期、消息动作、原生剪贴板、滚动跟尾、放大图和模型交接按 [M01–M16](#chat-acceptance) 验。不要用「8/8 云端批次」替代 Mac 通过。
- 定时任务：用真实仓库/受权 SSH 检查目标稳定性，再在安装版 Mac 验 LaunchAgent、重启、睡眠和撤销，回环 Webhook 单独验；不能把「退出后定时新轮」写成「现有对话继续跑」。
- 用量限制：只有经确认原会话和可信重置时间的适配器才排续跑；Cursor SDK/Vibe 仅提示，OpenCode/Muse 不自动续跑。真实账户窗口、同会话只恢复一次、重启/取消留痕单独验。
- 更新和诊断：Mac 用同一个升级过程核对下载复用、About、原位置重启和 Pi 配置保留；退出故障用脱敏时间/PID/阶段证据确认，不把历史 SIGHUP 线索当已修复根因。Win/Linux 适配、原生菜单、IME、VoiceOver 与实际多屏 DPI/装包验证另列。
- 产品决策：技术设计仍问是否需要 Postman 式 HTTP 调试页、托管/Relay。没有批准结论前，不把构想当产品承诺，也不把 T3 受管服务当当前桌面阻塞。

<a id="local-validation"></a>

## 本次复测

- 在云电脑跑固定基线的 Core Release，严格编译；1,998 通过，5 个可选性能测试跳过。另 1 个宿主命名管道用例因已知云沙箱限制未列入运行。没有用本次结果替代真实账号、macOS 图形、系统签名、应用替换或 SSH。
- 在同一 SHA 重新跑 `--only work`：浅色和深色均在 [可见工作组标题定位](../tests/LiberCode.ChatUi.Smoke/ChatControlChecks.cs#L171-L189) 报 `Sequence contains no matching element`，是既有无头回归，尚未定位为应用缺陷还是夹具滚动时序。单独的 `progressive-work` 大组展开、`scheduled-settings` 与 `update-dialog-first-open` 通过，不能掩盖滚动失败。同步 main 后保留旧对齐分支的 Markdown 样式，合并树的 Release 编译零警告，`markdown-code-fence` 通过。

### 本地复现入口

从仓库根目录用已配置的 .NET SDK 执行。本地用 [Avalonia 官方选项](https://github.com/AvaloniaUI/Avalonia.BuildServices#opting-out)关闭编译遥测，不改 GitHub Actions。沙箱不能连命名管道时，只在注明原因的运行里排除该用例，不把排除记作通过。

```bash
export AVALONIA_TELEMETRY_OPTOUT=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
dotnet test tests/LiberCode.Core.Tests/LiberCode.Core.Tests.csproj -c Release -m:1 -warnaserror
bash build/scripts/test-chat-controls.sh --only work
bash build/scripts/test-chat-controls.sh --only progressive-work --dark
bash build/scripts/test-chat-controls.sh --only markdown-code-fence
bash build/scripts/test-chat-controls.sh --only scheduled-settings
bash build/scripts/test-chat-controls.sh --only update-dialog-first-open
```

可选性能测试设置 `LIBERCODE_PERF_BASELINE=1`，同机同构建串行测试搜索、Markdown、预览地址和历史解析。记录夹具规模、p50/p95、RSS 或累计分配的口径；不和不同平台、不同版本或并行负载做无条件对比。Mac 原生视觉、缓存命中和真实 SSH 不由本表云端数据推断。

## 使用、诊断和验收

<a id="native-steer"></a>

### 运行中引导、上下文与额度

- 本机 Codex 用 `turn/steer` 核对原线程/原轮；本机 Claude 用 `priority: next` 和当前会话中的消息 UUID，托管 Antigravity 用同一 ACP 会话中相关联的第二个 `session/prompt`。已发出、未被确认的消息只显示临时「等待读取」，不入历史；确认后更新标识，未证明同一原生轮次时标「会话跟进」。失败保留稿件，不排队或重发。权限/实例切换、附件、回复引用、有命令含义的文本不按该路径发送。明确选择排队仍可从发送菜单操作。
- 首条和续聊分开验。点击发送就开始本地计时，真实运行事件才改变状态；切换跨提供方模型但不发送只展示待交接，发送后一条正式交接；切回时撤销预览。
- 自动续跑和自动休眠各默认关闭，可按会话覆盖。需能确认原实例、模型、工作区、会话以及可信重置时间；先认领再提交固定继续消息，未知结果不重发。已关闭应用不会因额度重置单独启动进程。真实测试沿用自然出现的失败，不主动耗尽账号额度。
- 真机最低清单：分别录下冷启动/热续聊/跨实例切换；记录同一线程三轮及空闲恢复的使用量；测试一次允许、拒绝与问题收起；用 500 轮历史验证搜索、滚动锚点与多会话切换；在浅/深主题试菜单、键盘/IME、触摸、代码、外链；分别发用户图片和接收 Codex 图片，重开历史验证保留。标注通过、失败、未触发、未测试，不合并四种状态。

### 定时任务

- 在「设置 → 定时任务 → 新建任务」保存定义；新建未启用或尚未配置有效目标的任务不会自动派发。「立即运行」不提前消费下次计划。计划按已保存的时区和时段原子认领，已有会话维持绑定的工作区和模型，不替换断开的 SSH 目标。
- 安装版 Mac 的「高级设置 → macOS 后台调度」由使用者显式启用并逐任务授权。只运行本机 Codex、新会话、项目原检出的定时任务；不会替用户批准工具，也不会接手正在前台运行的任务。已认领但未确认的时段不盲目重放。
- 回环 Webhook 默认关闭且随应用退出，只可为明确选中的、已启用的本机 Codex 新会话任务配置；记录脱敏投递状态，正文不会进入提示词。首次验收依次检查新建/暂停、改定义后失效、真正的 Git 工作树和 SSH 目标验证、后台撤销与重复投递。公网、跨设备和退出后接收均不算已支持。

<a id="updater"></a>

### 应用更新

- 点原生菜单或应用内「检查更新」；后台默认只检查正式版本，不自动下载，用户可选择后台下载。可取消并保留原安装；匹配官方 SHA-256 的有效包应复用，而不是确认重启后再下载。
- Mac 从可写的系统或个人 Applications 目录启动时，可「安装并重启」匹配的已校验 DMG。应用正常退出后原位置交换并尝试重开；失败可恢复旧包，无法恢复时保留备份。ad-hoc 正式包可更新，不要求 Apple Developer ID；Developer ID 安装只接收同团队签名版本。不会提权或关闭 Gatekeeper。Win/Linux 与不满足条件的包走打开安装包/发布页的路径。
- 实机用一次更新验证：确认原包已缓存 → 点击安装 → 不重复下载 → 从原位置新进程打开 → 「关于」确认版本 → 核对 Pi 配置和数据保留 → 检查成功后的备份清理。首开卡片变形要单独对比三处入口和「减少动态效果」。

### 日志与提供方排障

- 先在「设置 → 诊断」确认正在运行的版本并查看日志目录。macOS 为 `~/Library/Logs/LiberCode/`，Windows 为 `%LOCALAPPDATA%\LiberCode\logs\`，Linux 为 `~/.libercode/logs/`。复现后记时间和实际 PID，保留同名 `.log` / `.older.log`；不要凭最后一行或缺关闭日志判定崩溃。
- [本机诊断](../src/LiberCode.Core/Diagnostics/LocalDiagnosticLog.cs) 记录阶段、版本、异常类型及退出证据，不上传原始日志。直接启动的 Git 可在日志按 PID 对照；Codex 派生的 Git 不在这个范围。Codex 本机 App Server 有单独的 POSIX 会话，某次 SIGHUP 原因仍要按系统报告确认，不能从进程同名推断。
- Codex 对实际 `CODEX_HOME/.env` 的代理字面值显式传参，不执行文件内容；提供方的实例代理只作用于本机相应子进程或已支持的 HTTP 查询，不复制给 SSH，也不改变更新器代理。
- Pi 默认读 `~/.pi/agent/models.json`。需要覆盖时 `--agent-dir` 传**目录**而非文件。0.1.35 的自动搜索会跳过失效链接；本机要验证回退时先保存能用的显式路径，确认旧链接仍失效，清空路径和启动参数后重新检测，失败可恢复原设置。不同实例的环境变量和 API Key 来源不能用空目录或模型列表反推为已经登录。

## 维护

每个进度变更记录实际界面/服务入口、持久化消费和复现证据；核心通过、无头通过、Mac 真机通过、已发布是不同事实。旧文件从现行树删除，只能按固定提交查看历史；第三方 [MIT 许可](T3CODE_PI_PROBE_LICENSE.txt) 原样保留。

## 九组五线实施顺序

2026-12-08 起执行。以下是 45 条可验收开发线，不是 45 个独立缺陷，也不替代上面 42 项的审核。每组 5 条可以独立开发；只有组内集成、Linux 本地验收及证据回填之后才开下一组。Linux 是验收环境，Mac/Windows 专属实现用可运行的协议/进程替身、跨平台编译和清晰的剩余限制，不冒称对应系统已实测。按组提交 `feat/t3code-parity`，不直接合并 main，不手动触发 GitHub Actions。

| 组/线 | 对应差距及交付 | 验收 |
|---|---|---|
| 1.1 | A08/E05：修复点开展开时长时间线的虚拟化锚点 | WorkDisclosure 明暗主题、大小组、打开/关闭及滚动位置 |
| 1.2 | D03：在真实 Git 提交推送入口确认改动范围与明确目标 | 临时库验证取消、过期配置、显式目标与未选更改保护 |
| 1.3 | A10：模型快捷键从本机文件预览、确认导入、撤回 | 设置真实控件，非法配置和取消零改动，重开与撤回 |
| 1.4 | E02：在任务编辑器显示任务专属 Webhook，系统级开关分离 | 真实设置窗口生命周期，跨任务隔离，不自动启动监听 |
| 1.5 | E04：Mac 新进程就绪后再清理备份，失败保留安全恢复路径 | Linux 替身验证假启动、失败、超时、确认和清理 |
| 2.1 | A05：现有编辑区的结构化粘贴、引用、代码围栏和撤销 | 选区、输入法、换行与单次撤销，不改变发送键 |
| 2.2 | A06：同项目跨会话富内容暂存及明确迁移，模型选项回填 | 双实例和草稿冲突不覆盖，不把失效附件送达其他会话 |
| 2.3 | A07：本机大附件准备、进度、取消与副本生命周期 | 慢磁盘/损坏输入/取消，下次重开仍正确回收 |
| 2.4 | A09：协议显式支持时的同题多选与附件 | 单选兼容、过期答案拒绝、无能力不显示 |
| 2.5 | A11/B05：标签筛选、目标及推荐的本机入口 | 持久化、归档恢复、不把建议当作已提交 |
| 3.1 | A02/B01–B03/C02：Codex 原线程续聊和真实报告的用量投影 | 重启、失效、原线程确认、MCP 租约及已见缓存字段 |
| 3.2 | C02/B07：Claude 常驻查询和逐轮权限生命周期 | 多轮、取消、乱序旧事件、不同身份互不影响 |
| 3.3 | A02/A09：Claude 有确认的原轮引导 | 回执拒绝/迟到不转排队或重发，原轮保持运行 |
| 3.4 | A02/C01：支持版本 Antigravity 引导及真实回执 | 多 prompt 时序、未知能力不显示、失败保留草稿 |
| 3.5 | A04/C02/C05：实例环境及账号、目录、代理继承和撤销 | 冲突环境/不同账户不串；敏感值不进日志、不复制到 SSH |
| 4.1 | C01：Pi 的目录/环境、版本建议、可用模型和安全的压缩入口 | 真实或替身 RPC 使用准确目录；不执行未知扩展指令 |
| 4.2 | C01/C04：OpenCode 受管本机 HTTP 与原生会话/额度 | 只绑定可用回环，版本握手、目录失败与进程回收 |
| 4.3 | C03：Cursor 原生会话生命周期和跨轮清理 | 退出后恢复、换账户停止复用、不跨轮复用旧授权 |
| 4.4 | C03：ACP v2 可协商附件、推理与会话功能 | v1 不受影响，不支持的能力明确禁用 |
| 4.5 | C01：Kiro/Fx/Muse 的目录、运行选项与恢复差异 | CLI/协议夹具覆盖明确可用、未知认证和失败 |
| 5.1 | B04/B06：Git 捕获与原生会话检查点的确认式回滚 | 致命资格缺失、脏检出、并发漂移、恶劣失败不改工作区 |
| 5.2 | D01/D02：多仓、子模块、稀疏检出及工作树生命周期 | 临时本地仓、路径复用和未提交内容保护 |
| 5.3 | D03：接通明确的推送/PR 创建、仅续未完成步骤 | 假服务和临时远端：已有 PR、失败恢复不重复提交 |
| 5.4 | D04：Diff 的选择性暂存与行内审查 | 同文件非选择 hunk 不变，选中行稳定，注释独立确认 |
| 5.5 | D08：项目脚本启动/退出、工作树事件和可取消输出 | 不默认执行导入脚本，隔离项目、取消无孤儿 |
| 6.1 | D05：macOS PTY 接线和尺寸/信号/回收 | Linux 协议和真实 PTY 对照，Mac 运行单列 |
| 6.2 | D05：Windows ConPTY 与受控 SSH PTY | 适配层错误、resize/信号及能力检测，不假装串流为 PTY |
| 6.3 | D06/D09：本机网页预览、端口发现及有界媒体渲染 | 不对公网监听；核对地址变更、服务退出、PDF 与错误边界 |
| 6.4 | D09：真实录音、转写与截图入口 | 黑盒设备替身与权限、取消、静默和删除原始录音 |
| 6.5 | A04/A10：设置真实消费、无障碍和命令面板 | 没有消费者的选项明确收起；键盘/焦点/读屏名称 |
| 7.1 | E03：本地工作流编辑、执行和状态投影 | 从编辑器到假执行器再落盘，确认/取消/失败/重启 |
| 7.2 | E01/E02：定时任务平台与退出后的授权边界 | 不迁移已有运行或自动批准；睡眠/重开用替身并单列平台 |
| 7.3 | E04：更新与诊断平台差别、原子下载与清理 | 可复用包、路径/版本/进程校验，系统权限与签名不放宽 |
| 7.4 | C04：账户用量与可信重置窗口 | 未知不算零，错账户不串，续跑只对已确认的原会话 |
| 7.5 | E05：性能基线与重现脚本 | 同机 p50/p95、真实进程首帧、长输出和滚动门槛 |
| 8.1 | F01：本机认证连接、快照/增量同步 | 两测试客户端断开重连，回环默认，版本和身份严格匹配 |
| 8.2 | F02：环境配对、撤销与认证重连 | 临时本机测试设备，失效授权不可重用，避免猜目标 |
| 8.3 | C05/C03：SDK/ACP 远端目录与执行入口 | 测试替身，不复制本机密钥到远端，不实际部署 |
| 8.4 | A06/A07/F01：跨端草稿和附件同步 | 取消/去重/冲突/跨环境权限，缺对象不能静默提交 |
| 8.5 | B01/F01/F04：跨端队列和收据 | 断线竞争领取、重放、幽灵进度；不承诺外部 API 恰好一次 |
| 9.1 | F04：Web/移动界面的共用客户端与离线恢复 | 基于已验连接，先只读，权限明确才开发写入 |
| 9.2 | F03：访客、共享撤销和组织策略 | 默认关闭；精确范围、过期、撤销、只读和越权拒绝 |
| 9.3 | F05：外部密钥提供方抽象 | 本机假 vault、生命周期与作用域；真实账户须另获授权 |
| 9.4 | D07/E03：非 GitHub 仓库 / 工单和 triage | 假传输验证归属/只读；不在真实项目开单、提交或评论 |
| 9.5 | F02/E02：可选中继、公网 Webhook 的接口和部署边界 | 实现先通过本机隔离验收；真实公网开放、帐号和托管由用户另行决定 |

趋势：优先用户看得见并且真正调用生产代码的路径。后续按组更新状态，从未验证的选项开始不自动启用。

| 组 | 当前状态 |
|---|---|
| 1 | 五线已集成，Linux 验收通过 |
| 2 | 五线已集成，Linux 验收通过；OpenCode 问答附件后由提供方补齐组落实 |
| 3 | 初次五线通过 Linux 本地验收；Claude 与 Antigravity 活动会话交付后由提供方补齐组落实 |
| 4 | 五线通过 Linux 本地验收，尚有协议与真实账号差异 |
| 5 | Git 与项目五线已集成并通过 Linux 验收（其中检查点仅只读） |
| 提供方补齐 | 五线已集成，按实际原生能力区分同一会话与同一轮次（见补齐批次） |
| 6 | 桌面能力五线集成；各平台与真实设备验证状态见第 6 组 |
| 7 | 工作流、定时后台、更新、用量和性能五线，见第 7 组 |
| 8 | 配对、受控读取和远端路径已接；跨端写入仍未开放 |
| 9 | Web/移动离线、访客策略、密钥抽象、工单与 Webhook 边界，见第 9 组 |

### 第 1 组变更范围（当时状态）

- A08/E05：点击工作组后用列表坐标固定原标题，不随滞后的视口变换跳走；用户主动滚轮可立刻接管。
- D03：会话详情中的提交推送只提交已暂存文件，先显示文件、固定提交说明和唯一已绑定目标。确认后重新核对检出、索引、分支和目标；不自动暂存、不推送到隐式分支。部分提交、创建 PR 和安全重试仍待第 5 组。
- A10：设置页快捷键支持本地 JSON 的有界预览、显式确认和撤销；并发变更时拒绝覆盖。
- E02：任务专属 Webhook 管理移到该任务的触发编辑区；未保存或未启用的任务不能创建端点。全局监听仍默认关闭，macOS 后台权限独立。
- E04：更新备份只在指定版本确已通过 SQLite 初始化并打开主窗口后清理；请求启动后不能确认就绪时留备份，不自动降级或替换可能仍在启动的应用。Mac 原生安装、重启和实际签名仅用 Linux 替身覆盖决策。

验收：合并树 Linux Release 零警告；Core 2,014 通过、5 项可选基准跳过，另 1 项受沙箱限制的命名管道未运行。Linux 浅、深主题各通过工作组锚点、长组渐进加载、快捷键文件导入、定时设置、Webhook 安全、更新卡首开、Markdown 围栏和内嵌/弹层 Git 确认。Win/macOS 原生文件选择器与真实签名更新未实测。

### 第 2 组变更范围（当时状态）

- A05：Composer 加入插入 Markdown 引用和显式将纯文本剪贴板粘贴为代码块，两者均支持原生单次撤销；普通粘贴与发送键不变，不执行剪贴板内容。
- A06：同一本机项目可在不同对话间取回暂存正文和通过 SHA-256 验证的附件；源和目标均以 SQLite 原子条件更新，不迁移在目标会话失效的原回复引用。项目模型预设的兼容高级选项一起恢复。
- A07：附件准备改为可观察、可取消；切换输入范围或取消不发送、不覆盖原稿，清理仅本次持有的部分文件。跨设备附件仍在第 8 组。
- A09：已配置的 OpenCode HTTP/SSE 路径根据原生 `multiple` 支持同题多选、按顺序回答和合法空选项；Codex 仍单选、过期请求不提交。T3 的问答附件依赖编排服务先落盘再转成引用，当前未为这些原生回复接上同等链路，不把它标为完成；第 4 组 OpenCode 路径继续核验是否可提供隔离的附件引用通道。
- A11/B05：侧栏标签按精确标识筛选，并和已选项目、搜索/归档视图相交；重开恢复，取消筛选不清除其他条件。目标建议是显式把文字放进空草稿，不触发发送或重新运行。

验收：合并树 Linux 严格 Release 零警告；Core 2,031 通过、5 项可选基准跳过，1 项宿主命名管道因云沙箱未运行。Composer、项目暂存、问答、侧栏标签目标、工作组、渐进加载、Git 发布和定时设置的深浅主题 16 项通过。OpenCode 为协议夹具，未连接真实服务或验证系统文件选择器。

### 第 3 组变更范围（当时状态）

- 3.1：Codex 只采纳当前原生线程和已确认轮次的用量通知，分别存本轮观察、最近调用和线程累计；缺数据不显示成 0，真实 0 保留。恢复或切换会话不会把旧帧和其他身份的用量归给新轮。本机进程和 SQLite 重开测试不代表真实账单或缓存率。参考 [T3 的 Codex 用量归属](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/server/src/provider/CodexTurnTokenUsage.ts)。
- 3.2：已有 Claude 常驻查询仍需显式启用且满足账号/工作目录/权限约束。并行会话分别保留最多四个短暂闲置连接；拒绝借用其他会话的根结果或审批，撤销有问题的连接。不是完整 Claude SDK 迁移，也不是已支持原生同轮引导。
- 3.3/3.4：发送菜单仅在有当前原生轮次可确认的租约时允许引导。另行选择排队仍然可用，默认发送无法确认时保留草稿。Claude 的 [T3 priority:next 路径](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/server/src/orchestration-v2/Adapters/ClaudeAdapterV2.ts#L13370-L13379) 可能进入下一原生轮；Antigravity 的 [T3 ACP 路由](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/packages/provider-acp/src/server/adapter.ts#L11649-L11720) 只确认已派发而没有指定预期轮次及原生接收回执。两家原生同轮引导均未实现，不用排队、停止或新开一轮模拟。
- 3.5：本机实例可单独选 Pi 账号目录和受限的根证书文件，明确目录/文件形态及登录/检测/运行优先级；不让远端 SSH 继承本机覆盖，不接受任意脚本或把明文秘密存入该配置。现有 Codex/Claude 自己的账号目录和代理仍按原路径。

验收：合并树 Linux 严格 Release 零警告；Core 2,050 通过、5 项可选基准跳过，1 项宿主命名管道受云沙箱限制未运行。深浅主题验证原生引导、提供方、重试、额度、Composer 与问答。CLI/ACP、账户和用量均为本机替身，没有真实服务或账单验证。

### 第 4 组变更范围（当时状态）

- 4.1：Pi 发送前在同一进程校验实际加载的 provider/model 对、模型清单及必要的推理等级；名字含斜杠不再先拆一段猜提供方。不会用可能修改全局默认值的 mutating RPC 补救。当前仍没有连续的原生 Pi 会话，`/compact` 不提供，也不当作普通提示词执行。
- 4.2：受支持的本机 OpenCode v1 启动带随机认证的仅回环 HTTP 服务。原会话恢复核对实例、凭据、工作区和会话归属；只有已认证且明确为 v2 的全新会话可在发送前回到旧 ACP 路径，不因认证失败或结果不明回退。外部 HTTP、SSH 及特殊权限保留原路径；问答附件仍未找到合适的安全原生传递方式。
- 4.3：Cursor SDK 的原生会话绑定最初的凭据、提供方实例和会话所有者。旧记录无归属或凭据改变时不发送、不新建替代会话，也不自动补发。同一凭据可跨进程恢复；复用 worker 不等于复用 T3 的长驻 Agent，实际账号迁移待验。
- 4.4：ACP v2 的临时空会话只读取所选模型真实提供的 `thought_level` 或兼容 select；发送前再次校验模型、选项和回执。不从目录猜能力，不认证、不批准、不改默认 v1。
- 4.5：Kiro 从当前会话重新确认模型支持的推理档位后才设置；Fx 的 Auto 不误映射到 Ask；Kiro/Fx/Muse 在无法验证已有原生会话时不静默另起。未宣称已实现完整 Muse 原生续聊、Kiro Agent 选择或 Fx 目录缓存。

验收：合并树 Linux 严格 Release 零警告；Core 2,098 通过、5 项可选基准跳过，1 项宿主命名管道因沙箱未运行。提供方、问答、原生引导、重试、用量限制及 Composer 的深浅主题回放，以及本机 OpenCode 假进程与真实回环 HTTP 验证通过；没有连接实际外部服务。

### 第 5 组变更范围

- 5.1：本机 Codex 的准确原生轮次完成后，可为同一干净 Git 检出记录提交；聊天内「查看 Git 检查点」只读，切换账户、原生会话或工作区后不放行。不保存未提交改动，不执行会话或 Git 回滚。
- 5.2：本机多仓首轮预检覆盖重复检出、嵌套仓撞 Git 跟踪路径和已有目录；仅尝试清理由本次创建且归属、分支、提交及内容都未变化的工作树。失败时宁留痕也不强制清理，不宣称跨仓原子恢复。
- 5.3：提交成功后以本地回执绑定目标和提交重试未完成推送。已推送的同仓 github.com 分支可查看或明确确认创建 PR；使用用户已有的 gh 权限，不要求或代为登录。结果不明时只查已有 PR，不重复 POST。
- 5.4：检查器提供独立未暂存片段视图，可选择同一文件中的单个或非相邻普通文本片段。越界或快照过期不修改索引；片段备注加入同一会话草稿，不提交评论或发送消息。Windows 的暂存写入未启用。
- 5.5：工作树创建/收尾事件按项目、根目录、命令和事件精确授权。不沿用导入或旧标记，切换项目不会把输出交给别的会话。输出限制长度，完成后展示；关页、撤权、取消或关闭程序会停止所拥有的 POSIX 进程组，不承诺主动脱离进程组的程序。macOS 仅编译，Windows/SSH 自动运行不启用。

验收：合并树 Linux 严格 Release 零警告，Core 2,120 通过、5 项可选基准跳过，1 项沙箱禁止的宿主命名管道未跑。Diff、Git 发布、项目草稿、Composer、工作列表、消息共 12 项深浅主题回放通过。临时真实 Git 与假 GitHub/Codex 仅本机测试，没有动真实 PR、登录或跑 GitHub Actions。

### 提供方补齐批次

**第 5 组后插入五线提供方补齐批次，完成后再进入第 6 组。** 这五项是可交付缺口，不是长期豁免。每条以 T3 源码和具体原生请求、回执为准，通过实际入口的 Linux 替身测试后更新状态。在此之前不把排队、静默新会话、普通提示词或仅草稿保护标为通过。

| 线 | 对齐项 | 验收重点 |
|---|---|---|
| P1 | OpenCode 问答附件 | 本机问答选择、移除、取消、附件与题目绑定；按 T3 将受管快照引用加入对应原生回复；区分 v1、v2 与未共享存储的外部路径。 |
| P2 | Pi 原生 `/compact` | 精确原生会话所有权与恢复；用原生 compact RPC，支持空闲和已持久化会话的活动轮次；前后复查同原生 ID/文件，不降级成文本。 |
| P3 | Muse 原生续聊 | 传回已确认的原生会话 ID；验证同账户、同工作区恢复与状态；失效时不自动清空或替换历史。 |
| P4 | Claude 活动会话引导 | 对照 SDK priority 与用户消息回显；验证引导发往当前会话并有回执；分别记录仍在原生轮次内还是跨 SDK 结果边界。 |
| P5 | Antigravity 活动会话引导 | 对照 ACP 的同会话在途请求；保持原始所有者，核验第二条请求及结果；明确原生协议是否能证明同一轮次，不以客户端已写入冒充接受。 |

### 提供方补齐验收与能力边界

- OpenCode：v1 的有序答复数组和经身份验证的本机 v2 私有 ACP 表单都传递当前问题的附件快照。取消、不支持的字段与外部 HTTP/SSH 不泄露本机路径；尚不提供 T3 的附件历史展示及文档提取附注。
- Pi：`/compact [附加指令]` 精确交给已验证会话，不作为提示词。空闲会话可执行；已持久化会话正在生成时可在同一进程压缩，发送前后核对实际文件与会话 ID，Stop 中断该操作。[T3 的 Pi 入口](https://github.com/pingdotgg/t3code/blob/9e6c4996610c8df359b47cdd8a6ff7fa797bf348/packages/provider-pi/src/server/adapter.ts#L3701-L3727) 也允许首轮尝试；LiberCode 未能证明首轮文件归属前不开放。
- Muse：恢复要用原生会话 ID 并核验每轮回执。仅明确返回 `sessionNotFound` 且本机运行范围与原 API 凭据均可核实，才启用 T3 式「上下文交接」；异常或结果未知不自动重发，无法核实的凭据模式可用 `/clear` 明确开启新上下文。
- Claude 与 Antigravity：都在活动会话直接递交并显示临时「等待读取」。[T3 Claude 的 priority: next](https://github.com/pingdotgg/t3code/blob/9e6c4996610c8df359b47cdd8a6ff7fa797bf348/apps/server/src/orchestration-v2/Adapters/ClaudeAdapterV2.ts#L16066-L16105) 可跨原生结果边界，Antigravity 的第二次 ACP prompt 只有会话级关联，不声称 CAS 式同轮。只有对应原生回执确认才记入会话；失败保留草稿。

验收：最终合并树 Linux 严格 Release 零警告；Core 2,170 通过、5 项可选基准跳过，1 项受限宿主命名管道未运行。引导、问答、工作日志、Composer 和提供方控件共 10 项深浅主题回放通过。测试使用实际产品驱动连接本机替身、临时文件和 SQLite，没有登录实际厂商账户，也未在 macOS/Windows 真机上验收或运行 GitHub Actions。


### 第 6 组变更范围

- 6.1：macOS 用独立 `forkpty` helper，区分非交互管道，接通终端真实行列更新、Ctrl+C 及进程回收。Linux 编译并运行同一份 C 源码用于协议对照；尚未测试签名 DMG 与 macOS 真机交互。
- 6.2：Windows 接 ConPTY；受管 SSH 以已登记设备及明确目录建立真正 TTY，必须通过主机、登录、目录与远端 PTY 握手，不伪装管道、不默默换目标。真实 SSH 与 Windows 内核验收单列。
- 6.3：Linux 发现限当前项目终端子进程持有的回环监听，用户明确加载后只显示有界的静态内容；端口被替换或项目/服务退出后不沿用结果。未提供浏览器执行环境或跨设备端口转发。
- 6.4：Linux 可用 `arecord` 与本机 `whisper-cli` 模型做听写。明确停止并转写，文本进同一草稿，不发送；静音、切换与取消不留原始音频。Linux/macOS 区域截图使用支持的系统选择器，结果只成为待发送附件。Windows 与真实捕获设备未验收。
- 6.5：命令面板 `Mod+Shift+P` 可键盘打开、检索、执行和回焦点；原 `Mod+K` 会话搜索保留。隐藏未消费的设置编辑器而不删除已保存配置，不动已有主要流程。

验收：最终合并树 Linux 严格 Release 零警告，Core 2,210 通过、5 项可选基准和 1 项 Windows 原生 PTY 跳过，另有沙箱受限宿主管道未跑。实测真正的 Linux PTY/信号/行列与回环端口，SSH 和媒体使用本机替身；命令面板、Composer、当前终端预览、项目草稿和窗口位置共 10 项深浅主题回放通过。未运行 Darwin/Windows 原生、真实 SSH、实际音视频设备或 GitHub Actions。


### 第 7 组变更范围

- 7.1：命令面板打开本机工作流，保存、预览及确认分开；内置平台断言与延迟可执行并落 SQLite。失败、取消和中断有实际状态，不自动重复执行。
- 7.2：明确安装的 Linux .deb 可选用当前用户的 systemd timer。Linux 系统与每个任务的授权默认关闭，和 macOS 标记隔离，不使用系统级服务、不启动 logout linger。验证单位路径和无额外覆盖，再激活定时器；后台只执行明确允许的本机 Codex 新会话。
- 7.3：下载前检查官方发布身份、SHA、长度与适用平台；先校验再原子进入缓存，打开时复查，只清理可确认属于本程序的旧缓存。缺少可验证摘要时仍可跳转官方发布页手动获取。Windows/Linux 保持手动安装，macOS 的已确认原位更新协议不变。
- 7.4：只在明确刷新时读取受支持的本机 Codex 账户窗口，区分未知、真实零、不可用。设置中显示的快照不驱动自动续聊；续跑另核对同一已确认会话、实际 credential identity 与原始限制事件，不用同名邮件推定为同一账户。
- 7.5：Linux 新增真实脚本进程的长输出和 550 轮 Headless Avalonia 时间线回归。首帧指真实渲染位图产出，不等于桌面合成器显示，也不等于 macOS NativeAOT 冷启动。

550 轮首次复现：实际点击展开后 24/24 帧都找不到被回收的标题，旧数据没有可计算的位移。改为按当前访问与行身份最多补一次可见化后，24/24 帧都能观察到标题、最大位移 0 px，达成 2 px 门槛；实际点击 27 次可到全部 550 轮，最多 6 条同时渲染。用户滚轮仍可接管。

Linux 同机 p50/p95（不同项目不是同一计时起止点）：20 次新进程到 Headless 位图 3.31/4.20 秒，20 次滚轮到偏移更新 83/107 ms，实际子进程首条输出 1.32/3.53 ms，读完 4 MiB 长行和 6,000 行输出 68.22/82.97 ms。脚本与可比较的本机采样保存在云电脑的本地验证区，不加入 GitHub Actions。未将 Headless 位图当作实际桌面首帧。

验收：Linux Core 2,240 通过；6 项可选性能测试与 1 项 Windows 原生 PTY 跳过，另 1 项受限宿主命名管道未运行。应用严格 Release 零警告；工作流、调度、回环 Webhook、更新、用量与聊天工作视图共 16 项不同的深浅主题回放通过，其中两种主题都在最终合并树上重复了 550 轮位移门槛。未启用实际用户 systemd 服务、安装实际更新包、读取真实账户或运行 GitHub Actions。


### 第 8 组变更范围

- 8.1：本机只读投影按已允许的版本、设备和范围提供当前快照与增量；超出持续范围时重新取快照，撤销会令下次读取清空。监听只在明确开启后绑定回环，连接验证固定 TLS 身份；不公开端口或导出全库。
- 8.2：「设置 → 提供方 → 本机只读共享」审阅接收设备和会话文本，再签发一次性配对凭据；重连只接受原范围，可撤销，不继承成草稿写权限。两端都在同一台 Linux 替身验证，不是完成跨网配对。
- 8.3：显式注册的 SSH 工作区可用已安装的 ACP v2 接入受限文本对话。验证远端真实工作目录，拒绝本机凭据、附件、环境和 MCP 配置转发；不降级到 v1，不远端安装。Cursor/Claude SDK 仍需主机侧组件，不以 CLI 路径代替 SDK。
- 8.4：真实输入区菜单可手动导出、导入 `.lcdraft`；仅把已核对的正文和经哈希校验的附件填入完全相同的项目/会话的空草稿。目标已编辑、附件缺损、取消或更换会话时不提交，不发送；不是在线自动同步。
- 8.5：本机 SQLite 队列修复竞争领取，输了的窗口不会越过已领取的项重复发送；受限收据和租约组件可单独验证重连/未知结果等边界。未授权的只读设备既不能领取，也不能触发本机或外部 API。

验收：最终合并树 Linux 严格 Release 零警告，Core 2,260 通过；6 项可选性能用例、1 项 Windows 原生测试跳过，另 1 项受限宿主管道未运行。提供方/配对、草稿、Composer、设置和引导共 10 项深浅主题回放通过。本机实际 TLS、两个 SQLite 连接、远端 ACP 替身及固定临时文件测试通过。未连真实 SSH/远程设备、未打开公网端口、未运行 GitHub Actions。


### 第 9 组变更范围

- 9.1：本机拥有者明确选择要共享的文本，单独批准后可以生成独立、适合窄屏的离线 HTML。文件无外部请求、账号凭据、脚本或写入能力；不默认公开。撤销只能停止仍在线的访问，无法回收已经交付的副本。
- 9.2：访客默认关闭，必须明确启用所属项目；一次性邀请、作用域、过期、撤销和只读在重连时复核。关闭再开启不会复活旧权限；不宣称组织管理或允许真实公网访客。
- 9.3：外部 Vault 使用默认未启用的接口，宿主必须消费一次性精确授权，再用本机受信适配器查询并复核当前权限。用户、环境、项目、提供方、账户任一不匹配都不交付；值只一次性在内存交付并清零。没有连接真实供应商。
- 9.4：当前项目的 GitLab.com 来源独立确认，显式查看只读议题和合并请求，可做本地筛选；不能写入，也不跨仓复用临时令牌。
- 9.5：内置 Webhook 只接受绑定本机的确切地址，拒绝转发头及不匹配的 Host；V2 签名包含目标端点，并与兼容签名共享防重账本。不开放公网监听、不安装中继、不改变定时任务执行授权。


### 九组之后的剩余差距

- **需要实际开发**：Git/原生会话/SQLite 的联合回滚仍是只读检查点；任意命令或 Agent 工作流、跨仓发布/跨 GitHub fork、可执行网页预览、服务端集成与转发仍不完整。
- **需要真实能力而不是替身**：Mac/Windows 原生终端和更新安装包、真 SSH、语音与屏幕权限、真实模型与账户额度/原生复用、读屏与输入法，以及安装版长会话性能。
- **单独决定产品范围和安全边界**：实时 Web/手机客户端、自动跨端草稿/附件与远程队列写入、设备联网/公网 Relay 与入口、组织/租户、真实 Vault 与外部工单供应商。当前使用本机只读、可审阅离线副本或替身，不等于已部署。
- **以协议证据区分能力**：Claude/Antigravity 能确认活动会话接收，但不总能证明同一原生轮次；Pi 尚未持久化的首轮不能确认文件归属；外部 OpenCode 不传只在本机存在的私有附件路径。

最终 Linux 验收：整合后 Core 2,300 通过、0 失败；跳过 6 项显式性能基线和 1 项 Windows 原生 ConPTY，另排除 1 项沙箱禁止的宿主管道。严格 Release 构建零警告。提供方设置、浏览/工单、Webhook 安全、任务设置和草稿共 10 项深浅主题桌面回放通过；验证使用本机 TLS、假 Vault、模拟 GitLab 传输和临时 SQLite，不是实机账号、移动浏览器或公网上线。未更改 `main`、未修改或运行 GitHub Actions。

## T3 单元测试对齐：逐例索引

冻结 T3 源码 [15a3ce8](https://github.com/pingdotgg/t3code/tree/15a3ce8d56336fe98a388f7582830cbb60511b99)，LiberCode 从 `dfa578d` 起比较。上表 42 项是产品差距，**不是测试覆盖分母**。测试分母要看逐例索引，而不是之前跑通的 LiberCode 测试总数。

- [源文件索引](test-parity/t3-source-files.tsv) 用 `file_id` 对应 [声明索引](test-parity/) 的 14 个 `t3-cases-*.tsv` 分片；各条目的路径、行号和标题可回到冻结源码。
- [静态扫描统计](test-parity/inventory.json)：2,261 个 JS/TS 测试候选文件，含集成测试和平台测试；记录 12,553 条可定位测试声明（含 51 条 Rust 原生测试），2,106 个静态参数表可识别 5,252 行。排除了 `.repos` 中导入的第三方参考项目。仍有 99 条动态标题/参数化声明、36 个未定位到常规声明的文件，以及 98 个进入语法恢复的文件，须结合源码和官方测试运行器继续核对。静态登记数不等于可移植单元测试数或完整运行数。
- [原生补充索引](test-parity/t3-native-supplement.tsv) 另外登记 113 个 Android JUnit 声明、6 个 Python 发布打包测试、6 个 iOS Swift 测试驱动源文件和 2 个 C/C++ 原生测试驱动，均不计入前述登记数或当前通过数。Swift/C/C++ 驱动可能包含多条断言，不能把文件数当作运行用例数。
- [证据表](test-parity/verified-mappings.tsv) 只登记找到明确运行依据的映射或精确的已知边界。未登记默认为尚未核对；部分覆盖、平台专有、依赖真实账号以及未运行都不算通过。参数表中的某一组数据通过不代表整条声明全部覆盖。
- 用例按共享/契约、提供方、桌面与 Web 行为、服务端业务、客户端/移动拆开。等价行为走 LiberCode 的生产实现或真实桌面控件，缺少行为先补回归；不把 Electron 原生产物、React DOM 或其他 T3 自有托管服务的断言改写成没有约束的 .NET 测试。测试标题引用 T3 的冻结版本，附 [上游 MIT 许可](test-parity/t3-license.txt)。

首批逐例审核：38 条已审，其中 **22 条等价验证、5 条部分覆盖、8 条平台专有、3 条确认缺失**；12,515 条尚未逐例核对。补齐的生产路径包括 Git 补丁 UTF-8 路径、损坏定时任务隔离、OpenCode 问答附件、Pi 发现命令、Muse 状态/授权/推理选项、临时会话提醒、输入长度和模型选择器 IME 操作。Linux 严格 Release 构建 0 警告；Core 2,344 通过、0 失败，跳过 7 项，另过滤 1 项当前宿主禁止的管道用例。未运行 GitHub Actions；没有把 Windows/Mac 原生或真实提供方验收计入。

下一批先核对已知缺口（桌面入口链接、输入状态保护），并逐条用现有回归梳理 Git、持久化和提供方协议覆盖，避免把同一端口的产品功能通过误计成整组 T3 断言通过。

第二批累计逐例审核 43 条：**24 条等价验证、10 条部分覆盖、8 条平台专有、1 条确认缺失**；12,510 条仍待逐例核对，不含上面的原生补充索引。输入保护逐条复现 T3 的同一待处理请求不重复拦截；真实 Git 覆盖工作树容器的全部七个判定，并在添加项目时使用。已有工作区关闭后的应用重启和系统 URL 注册未加入；入站链接只在现有运行实例收到系统事件后，在就绪窗口逐条确认。SQLite 使用生产库实测原子迁移、WAL 读写和回滚，但没有 T3 CLI 的服务器家目录所有权协议。Pi 保留外部错误脱敏，两种失败状态行为验证不等于文案相同。

下一批按五线逐文件核对：共享文本与链接分类、提供方用量累计及缓存、对话文件预览、到期恢复业务、客户端终端状态。先匹配现有 .NET 断言和单文件上游用例，只有缺少等价行为才改生产代码；按结果类型分别统计，不能按文件名相似度认定通过。
