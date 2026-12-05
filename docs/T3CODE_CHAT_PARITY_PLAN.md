# LiberCode × T3 Code：对话功能对齐审阅稿

**状态：已获准按组执行；进度和验收口径见文末。当前不自动合并、发布或修改 GitHub Actions。**
**基线：** T3 Code [`dd0bf52`](https://github.com/pingdotgg/t3code/commit/dd0bf5244c96b626db95a212415952d7e4a458c2)，LiberCode `main` [`b44384e`](https://github.com/pengpercy/LiberCode/commit/b44384ec081bbacc622ef9e9dda261ac3fc47d7a)（0.1.16 发布准备）。基于两边固定版本的源码；此轮没有读到 Percy 的 Mac 上安装的 Electron 包，也没有进行真机视觉 A/B。链接随 commit 固定，以免上游 main 变化。本文是现有 42 项表中「对话」的验收子表，不用它替换原表。

标记：**差**＝源码可确认差异；**部分**＝已存在，继续补语义或验收；**验**＝已见对应实现，以对照复测为主，未证实有缺陷；**边界**＝需你决定是否纳入，不因名词相同就照搬。P0 优先修你在真机遇到的行为，P1 对齐主要用户路径，P2 处理低频与验收。

## 1. 四个已坐实的差异

| 现场反馈 | T3 的行为和数据来源 | LiberCode 的现状 | 对齐判据 |
| --- | --- | --- | --- |
| 启动时缺少实时「已工作 xx」 | [T3 启动投影](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/ChatView.tsx#L1741-L1764)从活动轮次、运行时与本地提交时刻推导活动起点；[实时工作行](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/TimelineWorkGroupRows.tsx#L346-L376)带分隔线与等宽变化的时间数字。本地已发送、服务端尚未确认也有过渡。 | [已工作 VM](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/ChatTurnViewModel.cs#L191-L212)显示结算后的 duration，普通完成标题在活跃时不出现。现有 [ProviderTurnClock](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode.Core/Orchestration/ProviderTurnClock.cs#L3-L58)正确分离提供方耗时和本地收尾，不能拿它覆盖整个体验计时。 | 独立显示「本轮活动计时」和内部「提供方耗时」。排队未开始不假跑；本地接受发送后即时显示；秒数不中途跳变，结束、停止、失败后冻结。 |
| 第二行只有「正在处理…」 | [T3 启动状态](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/packages/client-runtime/src/state/threadExecution.ts#L135-L177)有 Starting、Connecting、Resume、Plugins、MCP、Hooks、Skills；[第二行](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/TimelineWorkGroupRows.tsx#L434-L480)使用真实 provider 图标，启动文字优先，其后才是活动、答复预览或 Thinking。只有提供方观察到相应状态才显示具体阶段；有输出即不沿用陈旧启动标签。 | [TurnWorkLogView](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/Views/TurnWorkLogView.axaml#L96-L123)目前直接绑定 IsLive 到泛化文本；[执行链](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/ConversationPreview.cs#L379-L452)已有准备、运行、事件与完成边界，但还没有映射成这两行。 | 冷启动首帧为「已工作 0 秒」＋「[图标] 正在启动 Codex／Claude Code」，目录或环境准备有自己的文案；收到首个有效输出后换成实际工作状态，不等待首字才更新。热复用无假启动长闪。 |
| 切换模型后要发消息才看到交接 | [T3 待交接](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/packages/client-runtime/src/handoff.ts#L26-L75)用最后有效已启动轮次与当前输入框选择比对；同实例不用交接，同驱动且共享 continuation group 的不同实例也不误判。选择不发送，只在[时间轴尾部](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/ChatView.tsx#L3579-L3609)显示 pending；真正提交后转为正式事件，已记录交接但仍启动的轮次也防双行。同实例的模型／推理更改是[另一种分隔行](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/V2LifecycleRow.tsx#L665-L685)。 | [ExecutionChange](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/ChatTurnViewModel.cs#L158-L182)要 `Started=true` 才产出字符串，后者在准备好请求后才赋值；当前没有即选即见的 pending 投影，正式行是实例 ID/模型拼字符串。已有 [ProviderHandoffPlanner 调用](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/ConversationPreview.cs#L327-L359)，要复用真实会话授权，而不是另造一套切换逻辑。 | 非空会话跨不兼容的实例切换，**关闭选择器前后无需发送**即可见「待交接上下文　[图标] 原 → [图标] 新」；换回、空白会话、共享续接组、不可用目标不误显示。开始真正交接后正式行替代待交接，失败不标成功。视觉依 [HandoffRow](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/V2LifecycleRow.tsx#L689-L768)，两端优先实际模型显示名，模型信息缺失才回退到智能体/实例名。 |
| 步骤鼠标悬停整行高亮 | [T3 WorkLog](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/WorkLog.tsx#L54-L84)为步骤保留键盘焦点与展开；[时间戳](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/TimelineRowParts.tsx#L14-L41)可在 hover/focus 显示，不等同整行底色。 | LiberCode [步骤按钮](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/Views/TurnWorkLogView.axaml#L5-L44)复用 ghost，当前只对工作总标题做透明覆盖，步骤/分组继承全局 [ghost:pointerover](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/Styles/Controls.axaml#L124-L145)。 | 温和无底色悬停；箭头、键盘焦点、可点击链接、复制、可访问的时间和原有展开仍在。仅限时间轴工作行，不改模型弹框的选中优先或其他页面 hover。 |

## 2. 功能边界及整体状态机

- **数据流**：编辑草稿及选择模型 → 验证输入/权限/工作区 → 乐观用户消息或队列 → 准备工作树与附件 → 本地提交/启动 → 工具、推理、评论或答复逐段投影 → 暂停等用户（审批/提问）或正常产出 → 提供方结束 → 本地落库/记录 → 已完成/中断/失败。换会话不等于中止；旧 run 的晚到事件不能改新 run。
- **模型流**：选择器显示的草稿选择、会话已提交选择、当前运行绑定的模型分开；队列条目持有发送时选择。普通切换、同 harness 续接、跨 harness 交接、全新上下文及回退后的重跑是不同动作。标记要基于业务状态，而非单纯根据 provider 名称猜测。
- **展示范围**：时间轴、回复卡片、工作日志、即将发送的队列、输入框、与该会话相关的侧聊/子智能体/工作区状态。保留 Avalonia、macOS 原生外壳、既有快捷键和用户已确认的全局布局；对话内部行顺序、尺寸、边距、动效和交互按 T3 对齐。执行期间不动设置窗口、发布脚本、GitHub Actions，不引入 Electron 或默认放宽工具权限。
- **上游专有云功能**：分开标注 Guest 公共分享、协作权限、跨设备迁移/T3 Connect、MCP Apps/嵌入 HTML、云端自动化。它们确实在 T3 对话代码中出现，但不能当成已有 LiberCode 服务，也不默认开启任意 HTML、后台联网、外部链接或远程权限扩张。计划中先定兼容展示和缺失状态，完整移植另行审批。

## 3. 八组，每组五条可独立推进的线

每条都给出「现状 → 目标 → 验收」。共享入口由组长在五条输出完成后集成，不让两条线同时编辑同一 ViewModel/XAML；建议下面的模块名是责任边界，不要求新增同名文件。八组已获准顺序执行。

### G1／P0：从按下发送到首个输出（建议首批）

| 线 | 差异与计划 | 通过条件 |
| --- | --- | --- |
| G1-1 活动时间投影 | **差**。基于 T3 `deriveActiveWorkStartedAt` 调整显示计时，保留 LiberCode `ProviderTurnClock` 原计量，不在视图计时器每秒写 SQLite。 | 伪钟 0、1、59、60 秒，前后台回切、过午夜，进行中单调增长；停止/完成冻结。工作区准备及本地收尾各自不污染提供方耗时。 |
| G1-2 启动事件与 Provider 图标 | **差**。统一启动时间、实例图标、连接/恢复/MCP 等标准状态；适配器只转译实际收到的阶段；不强制改所有驱动协议。 | 冷启动 Codex/Claude/ACP 假驱动不输出 10 秒，显示正确图标和名字；远程连接态不显示本机启动，取消后晚到阶段不能复活。 |
| G1-3 首个活动和首字切换 | **差**。独立规则决定从启动行切到 Thinking、工具执行、答案预览或等用户。保留 keyed vs legacy 回复和已启动会话复用规则。 | 首包分别是 session ack、推理、工具、审批、文字，逐条录制；启动不在首个实际输出后残留，不丢首字、不显示两个思考指示。 |
| G1-4 终态和收尾 | **部分**。已有 ProviderCompleted 与 LocalSettlement；对齐中断/失败/本地收尾的可辨识行，状态与耗时/保存解耦。 | 完成与停止同时到达保留正确结果；无输出失败不造空助手消息；工作树失败≠模型失败；切会话后归属仍正确。 |
| G1-5 两行样式和步骤 hover | **差**。专属样式隔离 ghost；按 T3 对齐密度、图标、分隔线、等宽时间、减弱动态效果；工作行布局的组内所有权在此。 | Mac 浅深色、窄窗、键盘、减弱动态逐项截图；鼠标经过非选中工作行不涂色，时间及 focus 不消失；其他菜单不变。 |

### G2／P0：选择模型、实时待交接、实际续接

| 线 | 差异与计划 | 通过条件 |
| --- | --- | --- |
| G2-1 选择立即反馈与保存 | **部分**。现有 `ComposerModelDraft` 已有本地 pending 和并发校验；对照 T3 `useApplyThreadModelPick`，同实例写入、跨实例非即刻替换运行中会话。把写盘阻塞、选框反馈和实际会话变更分开。 | 20 次快速切换只以末次有效选择为准；关闭弹窗即见有效选择，切会话不串；并发保存失败有反馈，不静默改正在回复的模型。 |
| G2-2 同会话模型／推理选项 | **部分**。用 capability + 默认值比较 model/effort；配置保持原文，不把中文翻译后的 label 当 ID。对齐同 harness 的历史分隔行。 | 同模型改 effort 只显示旧→新推理值；等效默认不出分隔线；同实例改模型没有交接；不可选/未知选项不发无效命令。 |
| G2-3 即时待交接投影与显示 | **差**。以最后有效已启动轮次与当前可用选择计算，键按会话与来源/目标；处理相同 scope、分享组、空时间轴、已撤销、禁用目标。两端图标、名字、箭头沿用 T3。 | A→B 选完未发就出现；B→C 只更新一个条目；换回 A 消失；空会话、同续接组、不合规目标均不冒出；换会话回来仍与草稿一致。 |
| G2-4 已提交交接与失败回执 | **部分**。复用 `ProviderHandoffPlanner`，明确原生 resume / compact context / fresh 和权限边界；把选择预览、实发、失败分开存；迁移旧纯字符串历史。 | 发送后 pending 转正式只一行；真实传递内容仅一次；失败不标已完成、不重复发送、不跨账号/SSH 工作区复用外来的原生线程。 |
| G2-5 草稿、队列与运行选择隔离 | **部分**。明确禁用或延后切换规则，正在跑的模型与下一条队列快照互不覆盖；切换回退或重开不误触发请求。 | A 正在跑，切 B 并入队、再选 C：A 继续，队列按 B 处理，C 仅是下一条草稿；断线、权限变化、工作区搬迁走可解释的重新校验。 |

### G3／P1：执行步骤、流式推理与工具详情

| 线 | 差异与计划 | 通过条件 |
| --- | --- | --- |
| G3-1 结构化步骤投影 | **部分**。对照 T3 turn item/attempt + `TimelineWorkEntryRow`，统一开始、进度、结束、失败、不可展示事件；沿用已有 `CaptureActivity` 与路由防串。 | 一次工具调用只一行，晚到输出并入原事件；重复、交叉、旧 run ID 丢弃；工具失败和本轮终态分别表达。 |
| G3-2 活跃与已完成分组 | **部分**。对齐 T3 从正在执行的简明行到已执行可展开组、时间和分组位置；保留工具、评论与最终答复的顺序。 | 混合工具→文字→工具不重排；工具活动很多时默认收起/有限高度，展开不跳；组名、数量与深浅样式可看。 |
| G3-3 推理摘要/过程预览 | **部分**。只展示提供方允许的摘要/状态，不推测或持久化隐藏推理；对齐 inline 长文截断、展开、实时尾部与断流收敛。 | 无 reasoning 能力不造空行；成对快照/增量、未闭合 Markdown、等审批、裁剪及重开后表达一致。 |
| G3-4 命令、文件/差异和结果 | **部分**。对照 T3 工具详情、终端输出、读/写/查文件的图标和 diff 计数；保留取数、空结果、错误信息和实际「打开差异」。 | 运行中命令有限输出，用户回滚查看时不抢滚动；点击文件或 diff 不触发展开副作用；失效/远程路径不错误跳本地。 |
| G3-5 大量步骤与交互显隐 | **部分**。长组虚拟列表、独立滚动、复制/展开焦点、可选择文本；复用 G1-5 样式，折叠/展开不刷新整条消息。 | 长轮次 100+ 步骤无布局抖动；键盘 Enter/Space 可展开，选中文字不误触发；内外滚动边界清楚。 |

### G4／P1：聊天消息的内容、渲染和操作

| 线 | 差异与计划 | 通过条件 |
| --- | --- | --- |
| G4-1 用户消息行与来源 | **部分**。对齐乐观发送／确认为一条、文字/链接/长消息折叠、引用首行、发送者、来源及相同附件布局；已有气泡/截图复用。 | 重复 ACK 不变双条，空文字＋附件合法，失败能识别原草稿，窄窗不遮时间；支持的来源正常，不支持的显式降级。 |
| G4-2 助手多段回应与元信息 | **部分**。核对 `KeyedReplyProjection`、旧式流及 T3 AssistantTimelineRow；梳理进度评论、正文、末段、元数据与失败/停止标签。 | 多文本段＋中间工具＋最终文本全顺序；修正/撤回不复制；历史和断线再开保持已提交内容；空完成不会凭空造消息。 |
| G4-3 Markdown 基础 | **部分**。已有 `MarkdownBody` 的代码块、表格、列表、链接；对齐流式稳定块、横滚、复制、代码行号/高亮、引用/任务清单排版。 | 未闭合代码围栏、表格长行、CRLF、中英混排/反引号、空格和 link 目标逐项与样本对照；不执行 Markdown。 |
| G4-4 富内容和预览 | **边界／部分**。审计 T3 图片放大、终端/视频、Mermaid、HTML/工具产物。优先附件预览、已有能力和安全退化；独立决定是否做富交互渲染。 | 内容无法解析有可读替代；不自动加载外部内容、不执行代码；附件丢失/受限不阻塞正文；Mac 放大、关闭与焦点返回正确。 |
| G4-5 回复、复制、引用、分叉入口 | **部分**。LiberCode 已有复制/回复/分叉；对照 T3 选区、原消息定位、引用显示、消息可用状态。真正重跑/回退的数据处理归 G6-5。 | 引用片段不变，点击找到消息或给明确缺失提示；复制不带 UI 元数据；非法/未完状态不提供破坏历史的动作；快捷键只作用当前会话。 |

### G5／P1：输入框、附件与发送前约束

| 线 | 差异与计划 | 通过条件 |
| --- | --- | --- |
| G5-1 编辑器与键盘 | **验／部分**。保留三种发送键，核对多行、中文 IME、输入法候选、撤销重做、Esc、快捷菜单和命令优先级。 | 三种键盘配置覆盖单行、换行与候选；中文选字不误发送；Tab/Esc 不抢正文编辑，不丢草稿或引用。 |
| G5-2 草稿和暂存 | **部分**。已有本地草稿、附件与 stash；核对项目/会话/侧聊身份、从旧消息回填、并发保留与重开。跨设备 stash 另标边界。 | 回填只是草稿，仓库变更/重启后同会话恢复，不能覆盖已有草稿；真正发送才消耗条目；附件只进入所属会话。 |
| G5-3 @文件、附件、终端上下文 | **部分**。对齐 T3 拖放、粘贴、上下文 pill、上传/准备进度、取消、防误发与快照；保留 LiberCode 已有附件完整性检查。 | 只附件、队列快照、源文件移动、大文件、无权目录、远程不可读、图片不支持都给有效状态；失败不丢文字。 |
| G5-4 Slash、技能和菜单 | **部分**。复查 T3 `composerSlashCommandSearch`、`useComposerSend` 对命令候选、作用位置、`/clear`、`/compact`、side chat。以能力定义，不把动作路由一律塞进模型 prompt。 | 搜索/排序、键盘选择、参数尾部保真；新会话/清上下文先提示，正确标记下一轮；未支持不伪执行、不静默清历史。 |
| G5-5 发送验证与行动区 | **部分**。把查找、草稿、审批回答、数据准备、点击提交、处理中的状态统一区分，对齐文案与按钮优先。 | 双击不重复，长度上限可见；提问时回传已打开 request 而非新轮；通常模式下按钮显示【发送／排队／停止】，不用笼统禁用。 |

### G6／P1：发送后运行控制、队列和历史改写

| 线 | 差异与计划 | 通过条件 |
| --- | --- | --- |
| G6-1 队列状态与恢复 | **部分**。保留 SQLite 认领和恢复闸门；核对 T3 队列、held/blocked、自动接续、权威 ACK 与底部位置。 | 重启不会在未经明确恢复时发出旧队列；取消/认领/最终 ACK 并发去重；工作区/审批守卫优先于自动出队。 |
| G6-2 队列编辑、排序、立即执行 | **部分**。对照 T3 `QueuedRunsControl` 的编辑/取消/删除、可用快速动作、折叠；复用持久队列和草稿，并明确 “送到正在跑的轮次” 与 “放队首”。 | 编辑保存不发送、不改变条目作者；取消编辑归还原输入；重排经重启保持；删除不会因迟到回执复活。 |
| G6-3 运行中引导/改道 | **差／部分**。现有路由的默认引导多是有条件停止然后排队，不能叫原生 steer。按 T3 支持能力区分原生、重启、排队，真驱动不可用则显式降级。 | 原生请求必须关联当前 turn，独立 ACK/拒绝不二次发送；不具备能力、不兼容模型、待审批、跨设备都按明确策略处理，不自动冒充本轮引导。 |
| G6-4 停止、重试与输出保留 | **部分**。核对 T3 stop pending/失败后重试与终态，分别处理本地准备、Provider 执行、已完成本地收尾、队列等待。 | 只能停对应请求；停止提示即时；已提交部分回复不丢；同手势不反向触发发送；错误可重试重启时须经明确动作。 |
| G6-5 旧消息编辑、回退与分叉 | **部分**。当前回填草稿不等于 T3 `useTimelineRewind`。在可靠检查点边界下加入明确确认的编辑重跑；无检查点建议非破坏性分叉/回填，区分是否回退工作区。 | 回退前显式确认影响；失败不得删除历史或回放 prompt；原线程不被分叉改写；支持的检查点还原正确，不能的明确原因。 |

### G7／P1/P2：审批、问题、计划与多智能体状态

| 线 | 差异与计划 | 通过条件 |
| --- | --- | --- |
| G7-1 工具审批与撤销 | **部分**。对齐 T3 timeline card/输入区状态、实际可选按钮、tool/作用域/拒绝，保留原有权限边界。覆盖[主分支历史 CI](https://github.com/pengpercy/LiberCode/actions/runs/47383687596/job/145218234188) 的 ACP v1 Deny 写入与 EOF 竞态。 | 一次性允许/拒绝各用真实 optionId；错误会话只撤销，不提示用户；多请求交界、切模型、取消/断开或已有终态不重复发送审批。 |
| G7-2 提问/多问与敏感输入 | **部分／待验**。T3 pending questions 按序、支持回退/下一题、跳过、选项/自由输入；区分 secrets、MCP 登录、普通问题，不假装普通 prompt。 | 仅向活跃 request 回传；发送不会开新 turn；无明文日志/侧聊泄露；过期请求清晰并回到普通输入框。 |
| G7-3 计划、任务清单、实现 | **部分**。对照 `ProposedPlanCard`、任务列表、实现入口；不同 provider 的计划引用、草稿和运行权限是不同状态。 | 已给计划可复制/查看，是否实施由明确动作决定；选择「实现」关联正确计划；过时计划/被替换清单不会误启动。 |
| G7-4 子智能体和侧聊 | **部分**。T3 provider-native 子智能体、delegated thread 和 side chat 的身份、计时、上下文和后台工作显示分别梳理；保留现有 AgentOrchestration。 | 并行、完成、撤销和失败各自独立；到原子会话和回上级路径可理解；一个子任务的审批不会显示在另一层；切换时不改变权限。 |
| G7-5 上下文窗口、工作区和恢复提示 | **部分／边界**。对齐 `ThreadNow`、worktree setup、usage/capacity 和 compaction。可恢复状态和持续后台进度不冒充助手正文；缺失工作区不自动移到别的项目。 | 无上下文量信息不造数字；没完的工作树能提示重试，正在 compact 独立展示；未发的新模型/新会话不会继承不相干窗口用量。 |

### G8／P1/P2：历史浏览、可靠性与真机验收

| 线 | 差异与计划 | 通过条件 |
| --- | --- | --- |
| G8-1 分页/虚拟化/折叠 | **部分**。已有 `TimelineHistory` 及折叠；T3 基于稳定行键、历史分页、明细懒载入、attempt/turn fold；避免移植 Web 组件。 | 500+ 轮回读、更早加载不跳、不重复；折叠位置保真；最终回复不被工具日志挤走；Native AOT 发布方式不变。 |
| G8-2 跟尾、滚动锚点、minimap | **部分**。对照 `useTimelineFollow` 与最近位置恢复：贴底、锚定新消息、自由浏览三态；现有 minimap 保留，补提示、跳转和键盘验证。 | 流式回复时向上读不抢滚动，回底重启跟随；展开过程、图片加载、输入框变高不移锚；切会话恢复正确；含尖括号、代码标记预览正确。 |
| G8-3 会话内搜索及定位 | **部分**。现有 `ThreadFindViewModel`；对照 T3 Find 的折叠、工具/消息/附件、选区、键盘导航、临时展开与恢复逻辑。 | 结果完整且可逐个定位；历史不在当前窗口也能找到；引用或搜索打开后仍可折叠；退出搜索回到合理浏览位置。 |
| G8-4 跨视图一致性与专有服务边界 | **边界**。主聊天、侧聊、只读历史、无网络/断线的共用状态做一致；明确哪些 T3 云分享/多设备协作可用本地替代，哪些不排入本次开发。 | 同一个 run 在同端显示一致；只读不提供可写操作；外部分享、浏览器嵌入、远程能力不默认启用，也不展示假按钮。 |
| G8-5 可重放样本与真机签收 | **验**。用相同输入/事件序列验证 T3 参照和 Avalonia；建立 macOS 冷/热、多智能体交接、停止、历史与长输出的录屏清单。 | 每组提交带测试、对应 T3 commit 与通过场景；Linux 云端严格构建/回归，Mac 现场核对样式及真实 Codex/Claude；未实测的账号/SSH 能力继续标待验。 |

[离线回放和 macOS 真机验收表](T3CODE_CHAT_ACCEPTANCE.md) 单独记录通过条件、硬件矩阵及真实账号的未验项。

## 4. 复核与执行约定

- **建议顺序：G1 → G2 → G3 → G4 → G5 → G6 → G7 → G8。** G1-5 只动工作行样式，不等后续组才能交付；G2-3 切换实时反馈最优先，用共享契约与 G2-4 对接，不提前启动实际交接。G3/G4 使用相同 timeline item ID 契约；G5/G6 共享草稿/队列输入快照；G7 消费 G1/G3 的状态；G8-5 可从第一组记录验收数据，但最终签收仍放第八组。
- **五线执行方式**：上一组云端验证完成后启动下一组。组内各线分别领纯投影、驱动事件、XAML、持久化适配或独立回归的产权；需要改同一原文件的只由集成人合并，避免五个 worker 抢 ChatView/主 VM/同一 AXAML。每组交付比对截图/视频或测试输出，说明已做、未验和下一组边界；不自动合并、发布或重跑 GitHub CI。
- **首批真机验收建议**：① 关掉旧 provider，冷启动 Codex/Claude 各一次，记录点击后首帧、首工具、首字、结束；② 已有上下文 A→B，不发送，检查待交接；换回 A；再切 B 后发送，检查正式行只一条；③ 鼠标/Tab 掠过工作步骤与分组，核对只有焦点、时间和明确的链接反应。
- **当前无百分比**：本文的 40 条是可验收执行单元，并不等于 40 个已证实缺陷。断定源码差异与高概率运行差异分开；真实 provider 可用性、时间差、Editor 使用习惯和 UI 像素仍以相同版本、相同步骤真机比对。

## 附：固定版证据索引

| 面 | T3 主实现 | LiberCode 主实现 |
| --- | --- | --- |
| 启动、事件与计时 | [threadExecution](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/packages/client-runtime/src/state/threadExecution.ts#L135-L248)、[session-logic](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/session-logic.ts#L207-L245)、[工作两行](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/TimelineWorkGroupRows.tsx#L346-L480) | [ConversationPreview](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/ConversationPreview.cs#L242-L507)、[ProviderTurnClock](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode.Core/Orchestration/ProviderTurnClock.cs#L3-L58)、[TurnWorkLogView](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/Views/TurnWorkLogView.axaml#L1-L150) |
| 选择与交接 | [useApplyThreadModelPick](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/useApplyThreadModelPick.ts#L17-L52)、[handoff 判定](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/packages/client-runtime/src/handoff.ts#L26-L115)、[真实交接 delivery](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/server/src/orchestration-v2/ContextHandoffDelivery.ts)、[handoff divider](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/V2LifecycleRow.tsx#L689-L768) | [ComposerModelDraft](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/ComposerModelDraft.cs#L20-L113)、[ExecutionChange](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/ChatTurnViewModel.cs#L158-L182)、[provider 续接入口](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/ConversationPreview.cs#L327-L392) |
| 工作记录/审批 | [WorkLog](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/WorkLog.tsx#L124-L189)、[WorkEntry](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/TimelineWorkEntryRow.tsx#L600-L740)、[Pending approval](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/TimelinePendingApprovalRow.tsx#L47-L138) | [工作展示](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/Views/TurnWorkLogView.axaml#L1-L151)、[事件和审批](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/ConversationPreview.cs#L396-L452)、[ACP 审批测试](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/tests/LiberCode.Core.Tests/ProviderApprovalTests.cs#L55-L96) |
| 消息与内容 | [用户消息行](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/TimelineUserMessageRow.tsx#L509-L630)、[助手消息行](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/TimelineAssistantRows.tsx#L28-L96)、[ChatMarkdown](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/ChatMarkdown.tsx) | [MessagesTimeline](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/Views/MessagesTimeline.axaml#L100-L215)、[MarkdownBody](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/Controls/MarkdownBody.cs)、[MessageActions](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/MessageActions.cs) |
| Composer、运行与队列 | [useComposerSend](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/useComposerSend.ts)、[QueuedRunsControl](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/QueuedRunsControl.tsx#L88-L232)、[ComposerPrimaryActions](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/ComposerPrimaryActions.tsx#L142-L230)、[rewind](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/useTimelineRewind.ts) | [ComposerViewModel](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/ComposerViewModel.cs#L957-L1046)、[ComposerQueueRecovery](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/ComposerQueueRecovery.cs)、[现行对齐表](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/docs/T3CODE_PARITY_PLAN.md) |
| 审批/计划/后台任务 | [ComposerPendingUserInputPanel](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/ComposerPendingUserInputPanel.tsx)、[ProposedPlanCard](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/ProposedPlanCard.tsx)、[ThreadNow](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/ThreadNow.tsx) | [ApprovalCard](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/Views/ApprovalCard.axaml)、[PendingPreviewAction](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/PendingPreviewAction.cs)、[AgentOrchestration](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/AgentOrchestration.cs) |
| 分页/跟随/查找 | [MessagesTimeline](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/MessagesTimeline.tsx#L451-L591)、[跟随状态](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/timelineScrollAnchoring.ts#L38-L112)、[minimap](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/timelineMinimapItems.ts#L16-L72)、[Find](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/ThreadFindProvider.tsx) | [TimelineHistory](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/TimelineHistory.cs)、[滚动与 minimap](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/Views/MessagesTimeline.axaml.cs#L216-L303)、[ThreadFindViewModel](https://github.com/pengpercy/LiberCode/blob/b44384ec081bbacc622ef9e9dda261ac3fc47d7a/src/LiberCode/ViewModels/ThreadFindViewModel.cs) |

## 执行记录

复审：[对话控件逐状态验收](T3CODE_CHAT_CONTROL_STATES.md)分开记录源码比对、无头交互及 Mac 真机验收。

- G1：五线实现已集成：本轮活动计时、真实启动事件、首输出状态切换、终态分离、步骤无 hover 底色。云端 Release 构建 0 警告，桌面模型烟测 10 项，全量可运行用例 1,411 通过、5 跳过；另有未改动的命名管道测试因云沙箱禁止 Unix socket 无法验证。Mac 真机验收单列。
- G2：五线实现已验证。立即待交接与正式交接分开，同续接组与同实例变更不误标；未发送的选择不触发运行，当前运行和已入队选择不改写。Release 0 警告；54 项专项、7 项桌面交接烟测通过；全量可运行 1,427 通过、5 跳过，另有已知命名管道沙箱限制。Mac 真机仍待验。
- G3：工作步骤按实际 ID 原位更新，失败独立标记，推理、命令输出和文件标签有上限；冻结旧组，只对留在底部的当前组跟随。Release 0 警告；35 项专项、7 项 G3 桌面烟测通过；全量可运行 1,457 通过、5 跳过，另有已知云沙箱命名管道限制。只展示已报告的提供方输出与可安全定位的文件；无输出流的提供方不伪造实时终端。Mac 滚动与视觉待真机复测。
- G4：云端已验证。单一用户气泡，未交给提供方才显示未发送；有键/无键回复同一投影，流式 Markdown 与查找共用解析；引用失败保留草稿，复制只复制正文，本地可校验的附件才预览。27 专项与 7 桌面烟测通过，全量可运行 1,477 通过、5 跳过，Release 零警告。Mac 视觉待验；未引入主动联网或执行 HTML/Mermaid 的引擎。
- G5：云端已验证。保留三种发送键，IME 优先接收按键；草稿延迟保存用 CAS，A→B→A 的过期回调不再发错会话；发送附件校验 SHA-256 后原子入库；斜杠参数保留尾部、核对目标能力；本机空闲会话可用 /clear 武装下一条新上下文（只限当前运行，不删除历史，不强制清除已入队消息）；普通输入上限 120,000 字符。现有预览问答不会误开新轮；完整真实提问协议在 G7。73 项专项与 6 项桌面烟测，Release 零警告；全量可运行 1,517 通过、5 跳过。Mac 原生 IME 与真实 provider 仍待验。
- G6：队列认领和结算用持久回执去重；已提交回执重放只返回原轮、重启不自动发送。队列文本可独立编辑并保留来源、附件和顺序；不确定条目要先人工复核。运行中的本机 Codex 在已验证的共享 app-server 能力与严格作用域下使用原生 `turn/steer`；未支持时明确排队，拒绝或确认不明时保留原稿且不自动重发。停止只作用于绑定的轮次，不覆盖已开始收尾的结果。旧消息可确认后新建分叉，不自动发送、不回退工作区；没有可靠检查点时不提供破坏性的同线程回退。59 项专项、6 项桌面模型烟测，Release 零警告；全量可运行 1,533 通过、5 跳过，另有已知云沙箱命名管道限制。Mac 和真实账号待验。
- G7：ACP v1 审批写入只发一次；EOF 竞态只接受已缓冲且 ID 精确匹配的正常终态。已用本地协议夹具验证 Codex 的结构化非敏感提问：逐题选择或自填、允许返回上一题，单独提交同一 RPC，保留普通草稿；过期/断开不重发，敏感请求明确不可用。按原生事件更新任务清单，只认正式计划，加入草稿由用户确认且不发送。子智能体绑定父轮身份，过期终态/审批不串线；计时完成即定格。工作区恢复、初始化和显式只读复查有真实状态，发送前复核原路径；无实际用量不显示虚构比例。56 项专项、7 项桌面模型烟测，Release 零警告；全量可运行 1,569 通过、5 跳过，另有已知云沙箱命名管道限制。Mac、真实账号和真实 SSH 待验；秘密输入不在支持范围。
- G8：长历史按稳定轮次分页；远距离引用或查找只加载目标附近，回到最新恢复尾部，记录修订不替换原有折叠状态。滚动区分跟尾、新轮锚定和自由浏览；已上翻不会被后台输出拉回，按会话恢复位置，缩略轨以稳定 ID 跳转。查找覆盖全历史、可见正文、流式答复、正式计划、已发引导和附件名，只临时展开命中行；按 T3 范围不把工具内部数据、推理或隐藏字段混作正文结果。导入历史不提供发送、回复或分叉入口，侧聊独立展示真实进展，仍可浏览和复制。云服务分享和多设备协作没有新增；[Mac 原生和真实账号验收表](T3CODE_CHAT_ACCEPTANCE.md) 单列，未把离线通过当作真机签收。48 项专项、7 项本组桌面模型烟测通过；Release 构建零警告。全量可运行 1,597 通过、5 跳过，另有已知云沙箱命名管道限制。至此 8 组的开发和云端验收完成。

### 复审追加的两组五线

- 第 1 组：回复复制时机、窄栏触摸动作、附件类型卡、精确步骤引用、实时工作组展开。已完成云端验收；保留 T3 的完成后复制规则，无流式提前复制。见[第一组逐项结果](T3CODE_CHAT_CONTROL_STATES.md#剩余差异执行第一组聊天里直接可见)。
- 第 2 组：洞察内引用、计划复制与 Markdown 另存、待答问题折叠与恢复。问答多选、提供方附加权限仅完成协议核对，未改变转接协议或扩大授权。见[第二组逐项结果](T3CODE_CHAT_CONTROL_STATES.md#剩余差异执行第二组计划与提供方边界)。
