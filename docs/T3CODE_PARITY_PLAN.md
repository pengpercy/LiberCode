# LiberCode × T3 Code：功能核对、重写计划与验收表

基线：2026-12-03。上游 T3 Code `main` 固定为 [82eacef](https://github.com/pingdotgg/t3code/tree/82eacef94bbaeb8a6b223e29efa1be3209025984)；LiberCode 从 `9048405`（已认可的设置窗口 + 主界面样式版）起步。原 `DEVELOPMENT_PLAN.md` 的 Provider 核对使用较早的 `73c1866`，不能据此认定新上游已对齐。

**对齐目标是行为，不是 Electron 实现。** 保留 C# / Avalonia / NativeAOT、LiberCode 品牌、现有主界面布局、交互和动画。只在对应功能验收确有需要时扩展入口；不引入 Electron/Node 作为应用运行时。个别提供方仍可调用其官方运行时。桌面本地先闭环，远程、移动和托管分开立项，不默认为同一交付门槛。

## 1. 上游如何拆分

| 边界 | 上游代码入口 | LiberCode 对应职责 |
|---|---|---|
| 桌面宿主、原生能力、发布 | `apps/desktop/src`、`native`、`docs/internals/01_architecture.md` | Avalonia Shell、平台适配器、打包和实机验收；不移植 Electron 生命周期 |
| Web 与移动 | `apps/web/src`、`apps/mobile/src` | 先按现有桌面视图验证交互；跨设备客户端在服务契约稳定后新增 |
| 连接与消息契约 | `packages/contracts/src`、`packages/client-runtime` | DTO、能力与协议版本；远程只鉴权后访问所属环境，跨端保持状态一致 |
| 运行与持久化 | `apps/server/src/orchestration-v2`、`persistence` | `LiberCode.Core` 的命令、事件、读模型、SQLite、恢复与队列；现有 DB 要可迁移 |
| 外部能力 | `packages/provider-*`、`source-control-*`、`secret-provider-*` | 按驱动隔离，区分本机和远程身份；功能取决于显式能力而非品牌或菜单名 |
| 工作区工具 | `apps/server/src/{git,project,terminal,preview,checkpointing}` | 项目、Git、终端、检查器、本地预览；UI 不直接跨设备访问文件或凭据 |
| 计划、工作流与托管 | `apps/server/src/{scheduledTasks,workflows,triage,auth,relay,guest,policy}` | 本地持久任务与托管能力分开；共享或远程功能默认不开，不以复制服务替代设计 |

**判定口径**：有源码消费路径且见到相关测试叫「已有 / 待实机」；只有类型、页签或局部行为叫「部分」；在本次定位范围未找到等价链路叫「缺失（待复核）」；「外部」需要真实账号、平台、设备或部署环境。这个表是功能级源码审计，不假设所有上游测试已运行，也不把文档或 UI 文案计为功能完成。P0 为本地使用会出错或丢状态；P1 为桌面闭环；P2 为高级本地；P3 为跨设备。工期为单人开发净人日估算，不是日期承诺。

## 2. 按功能逐项核对

| ID | 优先级 | 上游功能 / 证据入口 | LiberCode 当前状态 / 证据 | 要补的工作与验收 |
|---|---|---|---|---|
| A01 | P0 | 客户端偏好保存 | 已验收本机 SQLite：发送键、跟进方式、推理强度、工具详情默认展开。 | 维持重启与默认值回归。 |
| A02 | P0 | 运行中消息排队、引导：`web/composer-logic.ts`、`docs/user/composer.md` | 部分。本地 Codex/Claude 的直接轮次，只有原模型与权限匹配、无待审批/子任务且输入是纯文本才允许取消后在队首启动；其余正常排队，不打断。 | 尚非提供方原生 steer；仍需基于明确支持的传输实现并验证原生跟进与实时审批。 |
| A03 | P0 | 三种发送键策略：`web/composer-logic.ts` | 已验收。支持 Enter、修饰键 + Enter、多行才需修饰键三种模式。 | 保留默认键位和现有候选菜单优先级。 |
| A04 | P1 | 设备 / 环境 / 项目作用域：`contracts/settings.ts`、`server/serverSettings.ts` | 部分。项目配置独立保存；设置窗口部分 Scope 选项使用固定演示名称。 | 用真实环境和仓库 ID 建模；继承、覆盖、还原分别测试；不可达目标不能回退写到其他目标。 |
| A05 | P1 | 富文本、撤销、代码块、引用：`ComposerPromptEditorTiptap.tsx` | 部分。Avalonia 文本输入、附件、候选提示、回复链接已接线。 | 在现有编辑区逐轮补齐富文本等价行为和撤销粒度，不复制浏览器编辑器、不改主界面布局。 |
| A06 | P1 | 草稿、提示收藏、历史回填、编辑旧消息：`composerDraftStore.ts`、`promptStashStore.ts`、`composerPromptHistory.ts` | 部分。已有会话可恢复文字草稿和仍存在的同会话回复引用，从队列打开编辑的附件也可恢复。空输入框支持当前会话的旧提示词召回；本机会话可暂存和取回纯文字，也可从用户消息菜单回填纯文字，不会覆盖草稿、改写历史或自动发送。 | 跨会话暂存列表、富内容暂存、支持提供方检查点的回退编辑并重跑、未入队临时附件及新会话草稿的跨重启恢复待补；本批历史召回只回填文字。 |
| A07 | P1 | 文件、图片、上下文附件及来源设备：`contracts/chatAttachment.ts`、`server/attachmentStore.ts` | 已有本地附件和 Provider 校验；跨设备、多窗口与大型文件生命周期待验收。 | 明确大小、引用和清理规则；同名文件和目录外附件必须可区分；取消上传不会留下悬空草稿。 |
| A08 | P1 | 时间轴、找字、侧栏搜索、minimap：`web/threadSync.ts`、`contracts/threadSearch.ts` | 已有 `TimelineHistory/ThreadFind/SidebarSearch`。本机验证跨分页查找、等号/引号/尖括号与代码原样匹配；远处命中合批加载并可继续键盘导航。 | 仍需按大规模真实长对话、表格与附件、滚动锚点及 macOS 实机做完整验收。 |
| A09 | P1 | Plan、权限、审批与提问附件：`contracts/orchestrationV2.ts`、`pendingUserInput.ts` | 审批、计划和用户输入已有部分处理；不同 Provider 和提问附件尚未全验。 | 用能力矩阵展示交集且不放宽默认权限；测试拒绝、取消、重复回应、缺少 Provider 能力。 |
| A10 | P2 | 键位、屏幕阅读器、全局 Command Palette：`web/keybindings.ts`、`server/keybindings.ts` | 常用快捷键已实现；全局冲突检查、读屏宣布和可配置规则仍待核对。 | 保留当前默认键位；可导入键位、冲突提示、覆盖焦点与辅助技术实测。 |
| A11 | P2 | 提示链接、目标、推荐提示和线程标签：`composer.md`、`contracts/threadTags.ts` | 部分。LiberCode 已有新会话和回复，未确认等价高级入口。 | 先定义安全的本地导入与预览；无确认不发送或执行分享链接里的内容。 |
| B01 | P0 | 事件、读模型、收据、outbox：`orchestration-v2/{Orchestrator,EventSink,EffectWorker}.ts` | 本机队列里程碑已验收：正文、附件快照和有效的同会话引用可恢复，编辑可把原草稿交换入队，普通与跨会话消息的重排和取消落盘。重启后须手动继续普通消息，已启动但结果不明、命令或失效引用须先检查。损坏附件不会发送。 | 此里程碑不含跨进程共用工作区、远程队列或对外部 API 的严格恰好一次保证；macOS 实机仍待验。 |
| B02 | P1 | Provider 结束与后台收尾区分：`ProjectionSettlement.test.ts`、架构文档 | 部分。记录提供方确认完成和开始本地收尾两个独立时间点；现有停止按钮区分收尾/本机保存，回复与发送凭据保持同一事务；确认完成后的停止保留回复，并取消后续工作。 | 完整 checkpoint 生命周期与跨平台真实提供方收尾仍待验证。 |
| B03 | P1 | Provider checkpoint 与 portable handoff：`ContextHandoffService.ts` | 有 `ProviderHandoff` 与会话 checkpoint；跨驱动上下文预算、裁剪、恢复未证明等价。 | 实测 Codex 与 Claude 往返、旧 run id 失效及附件限制；保持用户当前审批边界。 |
| B04 | P1 | Git 工作区 checkpoint / 回滚：`CheckpointCaptureService.ts`、`CheckpointRollbackService.ts` | 部分。已有 Provider checkpoint 和 Git 工作区，但不是同一个恢复机制。 | 增加隐藏 refs 与回滚前置校验；不支持上游会话回退时不能动用户文件；脏文件回归。 |
| B05 | P1 | 结束、归档、稍后、持久标题/排序：`server/persistence/Migrations`、`thread-sidebar.md` | 置顶、稍后、归档与部分排序已经落盘；自动规则和迁移边界待验。 | 准确区分完成/归档/隐藏；迁移保留老数据，重复通知与重复清理应幂等。 |
| B06 | P1 | 导入旧版、原生 CLI 历史：`AgentSessionScanner.ts`、`thread-migration.md` | 有 `NativeSessionImport/ProjectSessionImport/SqliteProjectImport`；各来源覆盖和可否续聊待对照。 | 以脱敏 fixture 覆盖重复导入、损坏记录、路径映射、只读历史与可恢复会话。 |
| B07 | P2 | 子线程、委派的状态/停止/答复：`DelegatedTaskQuestionReactor.ts`、`subagents.md` | 有协调器、mailbox、MCP 和测试；云电脑命名管道端到端被环境拒绝。 | 保持有限并发、取消传播、失败可查、可审批；只验通用开发流程，不扩大自动化授权。 |
| C01 | P1 | 11+ Provider 统一适配：`packages/provider-*`、`provider/AdapterRegistry` | 已有注册和多种驱动；不能仅按名称认定模型、能力、认证、恢复都一致。 | 逐品牌记录探测、模型列表、初始轮、继续轮、流式、取消、审批、失败，缺失能力明确隐藏。 |
| C02 | P1 | Codex / Claude 实时契约与登录：`effect-codex-app-server`、`providers-claude.md` | 本机 App Server/CLI 和部分 fixture 已有；真实付费账号路径待授权实测。 | 先 fake transport 再实机；登录账户隔离、退出、换模型、中断后续聊。 |
| C03 | P2 | Cursor SDK / ACP Registry / 自定义 ACP：`provider-cursor`、`provider-acp-registry` | 本机下载、固定版本、摘要校验和认证入口已有；平台分发与远程运行不齐。 | 验收三类分发、坏摘要拒绝、断线恢复、远程主机选择，先不引入运行时全局依赖。 |
| C04 | P2 | 使用量、模型推荐、收藏、限额：`contracts/providerUsageLimits.ts`、`usage.md`、`web/hooks/useSettings.ts` | 部分。模型星标可重启恢复；用量页显示本机现存会话最近七天已落盘的执行次数和已测耗时，不计导入与复制历史。 | 模型排序、跨环境共享及提供方 Token、金额和限额仍未接入，不能以本机统计推算。 |
| C05 | P3 | 远程 SDK 和托管 OAuth：`environment/auth`、`docs/internals/04_environment-auth.md` | 部分。本机实例与 SSH 已有；自建 OAuth 与受管远端需要部署和账号。 | 明确所有者、刷新和撤销流程；不将本机凭据复制给远程，不要求用户发明文密钥。 |
| D01 | P1 | 项目、图标、默认项和关闭/恢复：`ProjectService.ts`、`project-settings.md` | 主路径已有项目配置、图标、导入、覆盖项及测试；筛选和手工顺序仍需对照。 | 使用本机与远端同名项目验证隔离、关闭恢复、配置继承及导入幂等。 |
| D02 | P1 | 多仓库和工作树：`ThreadWorkspaceService.ts`、`worktreeContainer.ts` | 已有 `ManagedProjectWorktrees/WorktreeManager` 及 `ProjectParityTests`，非完全缺失。 | 多仓、submodule、sparse、清理失败、保护未提交更改，分别跑本地 Git fixture。 |
| D03 | P1 | Git 提交/推送/开 PR：`GitWorkflowService.ts`、`GitManager.ts` | 有 Git 服务和部分 UI；失败续接、部分成功与多仓策略待核对。 | 基于临时仓库核对 commit 结束、push 失败、PR 失败可重试；始终确认发布目标。 |
| D04 | P1 | Diff、文件与行内审查：`diffs.md`、`contracts/review.ts` | 有 unified diff、工作区文件和链接；跨文件暂存、行内反馈与多种媒体，覆盖不全。 | 跟踪重命名与二进制；验证评论坐标，选择性暂存不会修改未选择文件。 |
| D05 | P1 | 真正的终端与 shell 选择：`server/terminal/{Manager,OutputProtocol,NodePtyAdapter}.ts` | 部分。`TerminalSession` 是 stdin/stdout 重定向，不是 PTY。 | AOT 安全地封装平台 PTY/ConPTY 与 resize、信号、滚动；本机 vim、Ctrl-C、彩色输出、远程 SSH 交互实测。 |
| D06 | P1 | 预览、端口发现与网页/媒体查看：`server/preview`、`docs/user/browser.md` | 浏览器/检查器已有入口与部分功能；端口发现、媒体 viewer、跨平台内核待核查。 | 优先本地端口、URL 状态和错误恢复；不打开额外监听范围；分别测 PDF、图片、文件和服务结束。 |
| D07 | P2 | Source control 及 Jira/Linear：`packages/{source-control-*,issue-tracker-*}` | `GitHubSourceControlService` 已有；其他托管选项即使可见也不能视为已接线。 | 先抽取只读接口，再按实际配置扩展；GitHub 与下一供应商分别使用 fixture 和授权验收。 |
| D08 | P2 | 项目动作、配置文件、开机/工作树脚本：`T3ProjectFileLoader.ts`、`t3-json.md` | 已有脚本、项目配置、工作树生命周期路径；参数、迁移和取消未全验。 | 默认不执行导入的脚本；路径/参数按所有者环境处理；覆盖触发顺序、可取消、输出归属。 |
| D09 | P2 | Web 快照、语音、HTML 内联：`snapShot`、`speech.ts`、`htmlRender` | 部分。部分按钮或接口存在，平台权限、实际录音/采集与隔离需逐项查。 | 分平台验证权限撤回、取消、离线、失败反馈；HTML 默认隔离，文件与截图不自动外传。 |
| E01 | P2 | 背景服务与恢复：`background`、`docs/user/background-service.md` | 未找到等价的持久桌面后台宿主与服务管理入口。 | 先研究本机服务职责和退出语义；不可让正常退出留下孤儿进程。 |
| E02 | P2 | 定时任务：`ScheduledTaskService.ts`、`Schedule.ts` | 部分。LiberCode 有内存模型和 HMAC 函数，缺实际持久/调度闭环证据。 | 先做本地持久化、手动触发与 dry run；再补时区、重启去重、失败日志；外部 webhook 单独设计。 |
| E03 | P2 | Workflows 与 triage：`workflows/{WorkflowEngine,WorkflowStore}.ts`、`triage` | 未找到等价持久工作流 DAG、运行记录和 triage 服务。 | 先用测试 fixture 和人工触发验证输入、步骤、取消、超时、失败；外部写操作保持显式确认。 |
| E04 | P2 | 更新、诊断、开源许可、国际化：`desktop/updates`、`internals/{07_server-updates,14_i18n}.md` | 已有更新服务、双语资源、流水线；多语言覆盖、包签名及诊断路径待实机。 | 分离可更新与已验证；查看许可，不复制上游品牌；推出可复现构建与诊断脱敏。 |
| E05 | P2 | 性能验收：`internals/16_performance-regressions.md`、`evals` | 有 AOT 配置、虚拟化和测试，但性能数值未测量，不能宣称更快。 | 同机同数据采集冷启动、常驻内存、首帧、1k 会话/10k 消息、长输出 p50/p95；再设门槛。 |
| F01 | P3 | 服务端多端同步、恢复、协议版本：`packages/client-runtime`、`internals/09_connection-runtime.md` | SSH 代理不是控制平面；未见同协议多端同步。 | 先 localhost 服务与只读客户端；以增量、重放、水位线及版本协商保证恢复，再扩写操作。 |
| F02 | P3 | 多环境、本地网、Tailscale、T3 Connect/Relay：`docs/user/remote-access.md`、`packages/{ssh,tailscale}` | SSH 有设备目录和运行；配对、Web/手机、Relay 及维护缺证据。 | 按原项目去中心化目标先自托管；托管是可选架构，确认预算、认证和数据主体再实施。 |
| F03 | P3 | Guest、共享与受管策略：`contracts/{clientRpcPermissions,guestShare,managedPolicy}.ts` | 权限模式存在不代表访客令牌或组织策略；未找到完整服务。 | 默认关闭；区分只读与管理，验证过期、撤销、范围以及越权被拒。 |
| F04 | P3 | 手机端操作、通知及离线队列：`apps/mobile`、`mobile-notifications.md` | 未见移动客户端，当前 Avalonia 为桌面优先。 | 依赖 F01/F02；先只读会话再审批、多设备离线重放；通知权限与隐私默认安全。 |
| F05 | P3 | Secret Provider、1Password、托管策略：`secret-provider-*`、`docs/user/secrets*.md` | 有本地提供方凭据与短期交付；第三方 vault/环境策略未完整接入。 | 先确认授权服务；凭据不进日志、补丁或数据库明文；测试过期、撤销和仓库隔离。 |

## 3. 建议执行顺序与完工门槛

| 阶段 | 工作包 | 依赖 | 估算 | 完工证据 |
|---|---|---|---|---|
| S0 | 固定 SHA，审计源码、记录现有测试/已有界面 | 无 | 1–2 日 | 此表可按 ID 复核，保留原基线和批准的 UI |
| S1 | A01–A03；然后 B01 恢复测试基线 | S0 | 3–7 日 | 三种发送模式、两种运行中行为、重启偏好，以及命令幂等和恢复 fixture |
| S2 | A04–A09、B02–B06、C01–C02、D01–D06 | S1；按模块分小提交 | 20–35 日 | Codex/Claude 真机、无头 UI、临时 Git 仓库、macOS/Win/Linux PTY 与安全回滚 |
| S3 | A10–A11、B07、C03–C04、D07–D09、E01–E05 | S2；外部授权按需 | 20–40 日 | 日志、调度、权限、体验与度量；NativeAOT 每平台发布检查，不出现未验证的新运行时依赖 |
| S4 | C05、F01–F05；部署策略按需求选择 | 先定义远端身份和状态所有者 | 35–70+ 日 | 多设备实测、连接恢复、撤销和权限隔离、安装/更新与包签名；托管功能不与本地发布捆绑 |

每批以「可重复测试 + 受影响平台实机验证 + 可应用补丁」交付。无头测试不能证明 macOS 原生菜单、图形重绘、系统权限或签名可信；Linux 云环境不能跑命名管道的用例必须保留，不以跳过冒充全绿。禁止把任何云端测试配置、账号目录、会话或令牌放进补丁。

## 4. 本批执行记录

- S0：已固定基线，逐项核对源码入口；「待实机」与「待复核」尚不算实现完成。
- S1：A01–A03 已补首批，分开记录本机与上游默认值。
  - 发送键、在运行中跟进、推理强度显示、默认展开工具详情接入原 SQLite。使用稳定的存储键；历史数据库无须迁移。
  - 修复运行中发送读取了不存在的设置项，以及进程脱离时引导输入可能消失的问题。保留 LiberCode 原有「排队」默认值；可引导才走当前引导路径，不可用时进普通队列。当前运行时的引导仍是取消后排头重跑，不等价于所有提供方的原生 steer。
  - 增加多行才要求修饰键的发送选项，保留原有快捷键与默认选项。
  - Release 构建、76 项可运行单测、无头 Settings 绑定/重启读写/队列与快捷键交互通过。命名管道独立用例未在云端通过，不能算全套通过。
- B02 部分补齐：从提供方执行开始用单调时钟计时，在首个完成信号（或流失败/中断）停表，不计工作树/附件准备和本地保存收尾；无测量时不显示虚构的 18 秒。新增 3 项测试，当前 79 项可运行测试通过。完整 checkpoint 生命周期和后台收尾状态仍未重写。
- A08 部分复核：LiberCode minimap 用户提示以纯文本处理，保留尖括号，不需要照搬上游同名修复。大型历史与性能仍未验收。
- 外观单独提交：主窗口工具栏、侧栏卡片和底部按钮、输入框、检查器仅调尺寸和间距；XAML 树结构、绑定、命令和动画未改。保留设置窗口和项目当前配色体系；无头验证覆盖最小窗口和浅色/深色。尺寸是项目实现选择，并非宣称 Apple 强制要求相同数值。
- 原生平台后续重点：命名管道用例、有登录态的 Provider、NativeAOT 平台发布和 macOS 15 实机验证。

## 5. B01 本机队列里程碑验收

- [x] 重启恢复普通队列，附件为设备本机的私有副本，不依赖原路径；回复只保存原会话轮次 ID。
- [x] 已取得发送权的消息不自动重发；恢复命令和失效引用必须先打开检查。
- [x] 重新排序、取消、把队列项换回编辑区后的数据均可重启恢复。
- [x] 损坏、同长度篡改和找不到的附件在发送前拦截；写入失败保留当前草稿。
- [ ] macOS 实机与真实提供方检查。云端无头与 SQLite 只能验证本机代码路径，不能替代登录态和平台验收。

附件缓存按内容摘要去重。完成、取消或删除会移除队列引用；在以后启动时回收超过一天的无引用副本（暂留近期副本以避免损坏正在写入或崩溃恢复的数据）。普通草稿中新添但从未排入队列的附件，仍是运行期临时附件。


## 6. A06 旧提示词召回：本轮验收范围

- 与固定版 T3 Code 的方向一致：空输入框按 ↑ 查看当前会话上一条本人提示词；↓ 往较新的提示词，越过最新一条回到空输入框。略过智能体唤醒、跨会话投递、纯附件等记录；连续重复的正文只浏览一次。
- 已有文字（包括空格）、回复或附件时不触发。候选菜单、非空选择、输入法预编辑以及普通多行/自动换行的光标移动优先。没有改控件、其他键位、布局或动画。
- 读取历史正文，不复制旧回复引用、附件或提供方扩展上下文。浏览历史不写草稿、不影响时间轴或队列，不会调用提供方。编辑文字或补附件/回复才保留为草稿；浏览期间切换会话会清除临时回填。
- 手工验证：创建两条会话，在第一条发至少两条一行文本和一条多行文本。清空输入框并按 ↑，检查先回填最新多行文本；继续 ↑ 应先在文内上移，再切换历史。↓ 越过最新条目回空。另一个会话保留未发草稿，来回切换确认不覆盖；改动回填文本后切换或重启，检查仅留下已编辑的草稿。macOS 真机需再检查中文输入法的候选导航。

## 7. A06 本机纯文字暂存

- 在现有会话的输入框按 macOS ⌘S / Windows 或 Linux Ctrl+S，或在 macOS「会话」菜单中选择「暂存或取回提示词」。有文字时移入该会话的暂存，空输入框则取回最近一条；不改变主窗口布局。
- 暂存与草稿在同一个 SQLite 事务中移交。取回前若已存在落盘草稿则不覆盖，不触发发送、重排和引导。纯文字保留原样（包括换行、缩进及尾部空格），重启后可取回。最多每会话 32 条，超限保留当前输入，不删除旧条目。
- 和 T3 Code 的跨会话富内容暂存不同：本轮不跨会话、不暂存附件及回复、不支持尚未建立的会话，也没有新增常驻入口或暂存列表。含附件/回复时保持原样；删除会话或项目时清理其暂存。

## 8. A06 从时间轴回填指定旧提示词

- 在本人已结束的用户消息正文打开原有文本菜单，选择「在输入框编辑此提示词」。仍可原样复制、全选。新入口只回填原始正文；不复制附件、回复引用或当时的提供方权限。
- 只向当前会话的空草稿回填。已有文字、附件、回复、仍在准备的附件以及待处理的审批挡住回填。SQLite 条件插入也不会抢占另一实例刚保存的草稿。
- 回填后只成为未发送草稿。不会回退检查点、改写历史或发送；后续按原发送键显式提交会启动新轮次。对照上游，这不是会删减对话的 `rewindToMessage`，后者单独跟踪提供方检查点与手工确认。

## 9. B02 提供方完成与本机保存

- 提供方明确完成后，现有停止按钮在原位用省略号标记收尾，悬停提示区分「正在收尾」和「正在保存」。还未确认完成时仍显示原停止图标。收尾时不做运行中引导。
- SQLite 回复与队列/投递凭据继续在一个事务中提交。保存不在界面线程执行，不受本轮用户停止信号取消；正常退出等待已经发起的写入，不等待新一轮或尚未完成的提供方。
- 回归验证：模拟提供方结束并故意延迟 SQLite 写入，在保存中点停止。已完成回复仍按成功保存，未开始的队列项不发送；真正的落盘失败仍显示保存失败，而非误报成功。
- 完整检查点回退以及真实提供方和 macOS 实机收尾仍未验收。

## 10. A08 跨分页会话查找

- 消息按显示文字查找，代码围栏内部保留原样，包含 SQL 反引号、引号和尖括号；不把围栏语言或普通链接网址算成正文命中。
- 搜索命中较远的旧轮次时，一次通知时间轴并按原轮次定位，避免逐条插入导致大量布局通知。普通「加载更早」和原界面、快捷键、动画不变。
- 本轮验收：初始未加载的旧消息、相同文本的后续命中、跳转后的查找框焦点与 Enter/Shift+Enter。超长会话滚动性能、特殊富内容与真实 macOS 仍单独验证。
