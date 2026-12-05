# 对话控件逐状态验收

基线：LiberCode `1e47315`（含聊天细节修复 `e0dc115`），T3 Code 固定在 [`dd0bf524`](https://github.com/pingdotgg/t3code/commit/dd0bf5244c96b626db95a212415952d7e4a458c2)。在现有 Avalonia 对话上修正行为，不重做主界面布局，不照搬 Web 的像素与动画。来源于 [8 组对话计划](T3CODE_CHAT_PARITY_PLAN.md)，不替代 [真机验收表](T3CODE_CHAT_ACCEPTANCE.md)。

`S` = 源码对照；`H` = 在真实 Avalonia 控件上跑无头交互；`U` = 单测或协议夹具；`M` = Mac 真机。标记不可互相替代；尤其是 H 不等于系统剪贴板、触控板、中文输入法或真实提供方通过。未授予额外权限，不把 T3 专有服务显示成已支持。

## 第一轮：容易漏验的可见状态

| 控件 / 状态 | T3 参照 | LiberCode 验收点 | 当前证据 |
| --- | --- | --- | --- |
| 用户消息 / 静止、悬停、键盘聚焦、鼠标按下 | [TimelineUserMessageRow](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/TimelineUserMessageRow.tsx#L903-L959) | 动作栏不抢正文布局，移入和 Tab 焦点可见，离开恢复。动作位于消息下方，不采用 T3 Web 宽屏浮动位置。 | S / H：悬停、键盘焦点、静止。 |
| 用户消息 / 复制成功、重复点击、复制提示词链接 | [MessageCopyButton](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/MessageCopyButton.tsx) | 成功反馈期间不重复写剪贴板，结束后可再次复制；原文与链接独立。链接仅写剪贴板，不访问网页，不附带仓库、账号或模型权限。 | S / H / U：原文、链接、重复写入；AppKit 剪贴板待 M。 |
| 用户消息 / 尾部空行、内部空行、只有附件、无可用正文 | [TimelineUserMessageRow](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/TimelineUserMessageRow.tsx#L968-L1014) | 只去掉显示上的尾部空行，复制仍保留原文；附件单发仍有气泡，不显示无意义的正文复制动作。无固定「今天」。 | S / H / U：实际附件气泡、空行高度和原文。 |
| 助手消息 / 流式、已完成、只读、引用 | [TimelineAssistantRows](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/TimelineAssistantRows.tsx#L181-L278) | 已完成回复可复制；只读不提供写操作，保留查看来源。流式部分复制、按具体工具条目引用及 T3 窄栏触摸动作仍不是同一实现。 | S / H：已完成、只读与引用；流式部分复制仅 S，见边界。 |
| 「工作了」行 / 静止、悬停、按下、键盘、收起、展开 | [TurnFoldTimelineRow](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/MessagesTimeline.tsx#L1901-L1937) | 悬停仅提高文字对比度，按下不填背景，键盘焦点保留。底部展开时标题及横线不随自动滚动跳动；无内容不留空状态行。 | S / H：指针、键盘、收展、滚动锚点。 |
| 单条步骤 / 无详情、有详情、失败、焦点、按下 | [TimelineWorkEntryRow](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/TimelineWorkEntryRow.tsx#L552-L628) | 无可见详情不画假的折叠箭头、不进入 Tab 顺序；真正的详情仍可由鼠标和键盘展开。失败有独立标识，不以隐藏整行解决；内嵌控制不闪按下底色。 | S / H：真实工具列表、输出与失败态；VoiceOver 待 M。 |
| 正在工作 / 启动、工具、回复、收尾 | [Working / ThinkingTimelineRow](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/TimelineWorkGroupRows.tsx#L346-L480) | 学习真实阶段切换和首段输出，不为没有事件的提供方造动画或计时状态；T3 的可切换实时组头与 LiberCode 的信息行布局仍有区别。 | S / H：空行与合成启动标签；真实阶段需 M / 已登录提供方。 |
| 普通发送 / 空草稿、只有引用、有文字、仅附件、准备附件 | [ComposerPrimaryActions](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/ComposerPrimaryActions.tsx) | 空和仅引用为灰显禁用，文字或附件可发送，资料准备未完成不能提前提交；不挪动停止按钮。原生快捷键保留现有输入法/候选保护。 | S / H / U：深浅色、禁用与按键路由；原生中文输入法待 M。 |
| 问题卡 / 同名选项、键盘数字、文本编辑、切题、提交中 | [ComposerPendingUserInputPanel](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/ComposerPendingUserInputPanel.tsx) | 只选当前问题的具体选项；数字仅在问答卡且未编辑文本时选项，不抢普通草稿、输入法或键盘输入；单独确认一次，同轮回答。 | S / H / U：合成请求的选择、切题、提交；已登录提供方待验。 |
| 工具审批 / 可操作、已提交、过期或拒绝 | [TimelinePendingApprovalRow](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/TimelinePendingApprovalRow.tsx) | 已提交要有可见、可播报状态；按钮禁用且不会再次授予。沿用实际一次性权限，不新增持续许可、静默默认决定或其他提供方不支持的选项。 | S / H / U：合成审批反馈与现有协议回放；真实提供方待验。 |
| 查找 / 打开、空白、加载、命中、无结果、失败、关闭 | [ThreadFindBar](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/ThreadFindBar.tsx) · [threadFindStore](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/threadFindStore.ts#L77-L106) | 打开聚焦，不因新输出回尾；只在本次查找已有实际命中后着色，无结果 `0/0` 与失败可重试区分。Enter 下一处，Shift+Enter 上一处，循环；清掉查询只撤销查找自己的跳转。继续使用本地扫描，不冒充 T3 服务器递进计数和 DOM 字符坐标。 | S / H / U：实际命中和循环；故障恢复由状态单测覆盖。 |

## 怎样重复验证

在仓库根运行。这个小型可执行测试不加入发布流水线；它加载应用的真实编译控件、注入本地会话和实际鼠标、键盘事件，不使用账号或网络。

```sh
bash build/scripts/test-chat-controls.sh
bash build/scripts/test-chat-controls.sh --dark
# 单独重放一个控件组
bash build/scripts/test-chat-controls.sh --only find
```

依赖版本和应用一致。Linux 测试固定 DejaVu 字体配置；可用 `FONTCONFIG_FILE` 为测试进程指定其他配置。仓库默认使用本地 NuGet 缓存；首次准备环境可用明确指定的 NuGet 包源恢复后再离线跑。Headless 剪贴板是测试平台的剪贴板，不是 macOS Pasteboard。

第一轮结果：Release 严格构建无警告；五组控件在深色和浅色模式都通过。全量可运行回归 1,637 通过、5 跳过；另 1 个现有命名管道用例受云沙箱限制不计入。

## 后续边界，不能提前标通过

- Mac 真机验焦点、滚动惯性、输入法、系统剪贴板、颜色和动态效果；首次按[真机验收表](T3CODE_CHAT_ACCEPTANCE.md)录屏，逐项标注。
- 触摸/无悬停的动作布局、T3 多媒体专用卡及富引用、流式复制和实时工具组头，另列差异，不写成已对齐。
- T3 多选问题、关闭后恢复、审批的提供方特定附加选项和计划中的额外动作，需要与真实协议和当前原生模型分别比对。不能靠改按钮文字冒充支持。

同时抽查了 T3 上游 `7183ecba`。第一轮留在同一个固定版本上做可重复比对；上游后续的 [流式洞察区块边界](https://github.com/pingdotgg/t3code/commit/9177d94c) 和 [CRLF 长计划折叠](https://github.com/pingdotgg/t3code/commit/5b639a69) 进入下一轮对照，不计入本轮通过。

## 第二轮：长计划和流式洞察

| 状态 | 源码差异 | LiberCode 对照方案 |
| --- | --- | --- |
| 短计划、长计划、原文换行 | [T3 5b639a69](https://github.com/pingdotgg/t3code/commit/5b639a69fcf8684f4d1ef824bbbd3e72159adf3b) | 短计划不产生无意义按钮；超过 900 个 UTF-16 码元或 20 个逻辑行时有折叠预览。LF、CRLF、CR 均计为一个换行。保留原文、保留内嵌换行；不把预览截断写回草稿或数据库。 |
| 长计划手动展开、收起、在底部点击 | [T3 ProposedPlanCard](https://github.com/pingdotgg/t3code/blob/7183ecbaaae1597f3f8d9cdc2b16e586864224d2/apps/web/src/components/chat/ProposedPlanCard.tsx) | 控件按钮能用鼠标或键盘；本地用同一行/同一计划身份维持视口锚点，不因为折叠操作跳到会话结尾。计划保持可选择的惰性文本，不从计划卡自动执行。 |
| Find 命中计划的预览内、隐藏尾部和清除查询 | [T3 ProposedPlanCard](https://github.com/pingdotgg/t3code/blob/7183ecbaaae1597f3f8d9cdc2b16e586864224d2/apps/web/src/components/chat/ProposedPlanCard.tsx) | Find 扫描完整计划；只有目标被截掉时临时展开那一张，改查别处和关闭时还原，保持独立手动状态。 |
| Claude 洞察开头、分段输出、代码围栏、结束 | [T3 9177d94c](https://github.com/pingdotgg/t3code/commit/9177d94cc5d05da262e815034ba86e82462e4040) | T3 修的是其现成解析器的分块歧义；LiberCode 原先没有洞察块。现在只为独立的受限 `★ Insight` 标记提供原生块，流式和最终渲染与 Find 共用解析；引用内不明确的标记仍为文本，内部 Markdown/HTML/链接保持惰性，不增加网页渲染或网络。 |

复测可分别运行 `bash build/scripts/test-chat-controls.sh --only plan-find` 与 `bash build/scripts/test-chat-controls.sh --only markdown`。T3 的嵌套引用语义和 Web 样式不冒充已移植。

第二轮结果（S/H/U，M 待验）：真实时间线在会话底部手动展开时卡片顶端保持锚定；裸 CR 长计划的隐藏匹配可揭示，关闭查找恢复原收起状态。洞察块逐增量重放与一次性渲染、查找文字一致；深色和浅色的完整控件组通过。Release 零警告，1,651 项云端回归通过、5 跳过；另有一项命名管道用例受云沙箱限制未纳入。

## 剩余差异执行：第一组（聊天里直接可见）

| 线 | 本轮范围与验收 |
| --- | --- |
| 1. 回复复制时机 | 纠正前一份明细：T3 [复制条件](https://github.com/pingdotgg/t3code/blob/7183ecbaaae1597f3f8d9cdc2b16e586864224d2/apps/web/src/components/chat/MessagesTimeline.logic.ts#L758-L769) 和 [轮次状态](https://github.com/pingdotgg/t3code/blob/7183ecbaaae1597f3f8d9cdc2b16e586864224d2/apps/web/src/components/chat/MessagesTimeline.logic.ts#L2475-L2494) 都明确排除正在流式/仍未完成的回复。保留完成后复制，加强同会话、当前轮次和可见按钮检查；不把执行日志拼到回复。T3 针对 Codex 特殊指令的剪贴板转换不在本轮。 |
| 2. 窄栏和无悬停输入 | 保留消息下方独立动作栏。隐藏时不拦截点击；实际触摸事件使该时间线显示操作；首次揭示不同时执行动作，回到鼠标输入后恢复悬停，键盘焦点仍可发现操作。动作栏不改变窄栏行高。不是对 T3 触屏像素大小的承诺。 |
| 3. 图片、音频和文件 | 显示分类型卡片与缺失/非本机状态；保留附件单发、查找高亮和键盘焦点。只有可校验的本机图片沿用预览，音频仍用显式系统打开，无内联播放器、自动播放或远端获取。 |
| 4. 引用具体工具步骤 | 仅对已结束且同一会话里能唯一确认的步骤提供引用；可返回原步骤，不需要存在最终助手正文。给提供方的是固定类型与序号，不包含命令、参数、路径、输出或内部 ID。原草稿不发送，步骤失效时不猜测；旧的普通回复可继续读取。 |
| 5. 实时工具组头 | 有真实运行步骤时才把实时工作标签挂到该组展开入口，保留计时、启动、暂停和终态；切换状态不覆盖手动折叠。空或不可展开项保持无按钮，按下不闪背景。 |

Mac 实机、触控硬件与系统剪贴板仍单列。

本组结果：五条线均完成云端验证，其中第 1 线为确认与加固既有行为，不新增流式复制。深浅主题真实控件无头通过（含合成触摸输入、附件图像解码、精确引用跳转和实时组展开）；Release 零警告，55 项专项、1,669 项云端回归通过，5 项跳过，另 1 项命名管道用例因沙箱隔离未纳入。

## 剩余差异执行：第二组（计划与提供方边界）

| 线 | 本轮范围与验收 |
| --- | --- |
| 1. 洞察块内嵌套引用 | 对照 [T3 的流式边界修复](https://github.com/pingdotgg/t3code/commit/9177d94cc5d05da262e815034ba86e82462e4040)。只在已识别的独立洞察块内渲染至三层显式引用。渲染、增量收束与 Find 共用解析，引用里的代码围栏不会吞掉外层内容；不支持惰性续行，不激活内嵌 HTML 或链接，也不把引用里的洞察标记当外层新块。 |
| 2. 实施计划复制和另存 | 收起也能复制完整原文，保留换行和空格。Markdown 另存由用户选择本机目标并确认覆盖，保留点击时的原文，取消不写文件，不推断工作区路径或执行计划。这是原生操作；对照 [T3 计划动作菜单](https://github.com/pingdotgg/t3code/blob/7183ecbaaae1597f3f8d9cdc2b16e586864224d2/apps/web/src/components/chat/ProposedPlanCard.tsx#L197-L222)，不复刻网页下载或隐式指定工作区。 |
| 3. 多选问题 | 仅源码和现有协议回归。T3 [问题面板](https://github.com/pingdotgg/t3code/blob/7183ecbaaae1597f3f8d9cdc2b16e586864224d2/apps/web/src/components/chat/ComposerPendingUserInputPanel.tsx) 遇到提供方明确声明 `multiSelect` 才显示多选。LiberCode 当前的本地 Codex 问答每题序列化一个答案，可有多题但不等于一题多选；其他接入尚无已验证的多选问答路由。本轮不展示假复选框或拼接答案。 |
| 4. 收起和恢复原问题 | 对照 T3 问题面板的本地折叠与协议 dismiss 的区别。LiberCode 仅可收起和重新展开同一仍在等待的请求，保留已有选项和自定义答案；不答复、不取消、不重置超时。收起时隐藏快捷键不执行，普通发送仍不会覆盖问题；已过期和替换请求不能恢复旧状态。 |
| 5. 提供方审批选项 | 仅源码和现有协议回归。对照 T3 [Codex 持续权限](https://github.com/pingdotgg/t3code/blob/7183ecbaaae1597f3f8d9cdc2b16e586864224d2/apps/server/src/orchestration-v2/Adapters/CodexAdapterV2.ts#L6640-L6714) 与 Claude、ACP 的提供方特定能力。保留本项目已验证的一次性批准、拒绝及取消映射，不把拒绝与批准混用，不新增会话级或永久权限。 |

单独复测用 `--only nested-insight`、`--only plan-export`、`--only question-collapse`。Mac 原生文件选择器和已登录提供方会话仍需单独验收。

本组结果：三项实现的深浅主题控件无头回归均通过，包括看不见的旧请求不能再次启用、计划文件写入必须先确认。两条协议线仅核对能力边界，未新增功能。Release 零警告、50 项专项通过；1,681 项云端回归通过、5 项跳过，另 1 项命名管道用例因沙箱隔离未纳入。

## 真机反馈：命令高亮、网页链接与思考详情

上游复核固定在 [T3 Code 82eacef9](https://github.com/pingdotgg/t3code/commit/82eacef94bbaeb8a6b223e29efa1be3209025984)。

- **展开步骤的命令文本**：[T3 的工具详情](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/web/src/components/chat/V2ItemInspector.tsx#L261-L276)把命令和执行输出分别渲染；[命令控件](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/web/src/components/chat/ShellCommandBlock.tsx#L35-L60)使用 Shell 或 PowerShell 语言高亮。LiberCode 只给展开后的命令正文添加原生、可选择的语法颜色，不改变折叠行和下方终端输出，不执行命令，也不加载 Shiki 或内嵌语言语法。
- **聊天里的 HTTP(S) 网页链接**：[T3 的默认设置是系统浏览器](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/packages/contracts/src/settings.ts#L319-L325)，[正文中的链接](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/web/src/components/ChatMarkdown.tsx#L1455-L1495)也保留应用内预览这一可选路径。LiberCode 按本次要求只把聊天中的 HTTP(S) 正文链接交给默认浏览器，不改工作区的预览入口和本机文件导航。正文展示不访问网址。
- **思考详情**：「思考摘要」来自 LiberCode 自带的旧活动名和展开正文的固定小标题，不是提供方额外返回的一行。[T3 的思考行](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/web/src/components/chat/TimelineWorkEntryRow.tsx#L390-L399)收起时预览内容，展开时在行标题显示简短状态，并[直接渲染真实正文](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/web/src/components/chat/TimelineWorkEntryRow.tsx#L268-L292)，不再加一层摘要标题。历史旧标题不显示，不回写旧记录；如果正文里确实有这些字，原样保留。只有条目明确报告运行中才标「思考中」。

验证：`--only command-syntax`、`--only chat-browser-links`、`--only reasoning-details`；深浅主题完整界面回归通过。Release 零警告，30 项专项与 1,699 项云端回归通过；5 项跳过，另 1 项命名管道用例因云沙箱未纳入。浏览器交接由实际控件的点击及键盘触发，通过测试替身验证地址和侧栏状态；未启动系统浏览器。


### 右键菜单表面

会话列表和聊天文本都走应用的 `ContextMenu`。[Fluent2 的默认模板](https://github.com/AvaloniaUI/Avalonia/blob/5d9e6d1b0e87337f74f233bead580db186412357/src/Avalonia.Themes.Fluent2/Controls/ContextMenu.axaml#L33-L54)未画阴影，LiberCode 原先只覆盖了背景与文字。共用样式现在给菜单及子菜单补上深浅色细边框和圆角阴影，并留出绘制阴影的空间；不换菜单模板，不改 AppKit 原生菜单或普通下拉框配置。

`--only context-menu-surface` 用真实指针打开聊天与侧栏菜单，验证深浅色边框、阴影空间、子菜单及 Esc；合并后的完整控件回归深浅主题均通过。macOS 原生弹窗的最终外观尚未实机验收。

### 长工作组展开响应

纯命令、文件编辑和混合步骤沿用同一个折叠控件。第一次展开有较多条目的组时，先更新标题箭头、开始原有的向下揭示动画，显示轻量占位，再挂接限高的虚拟列表；占位高度与折叠状态的步骤高度、内层可用高度相配。较小、已打开过的组直接过渡，不重新等待；快速收起会作废旧回调，打开过的组保留滚动位置。外层有较多中间消息或步骤组时也先显示轻量占位；单条详情保留既有过渡。查找结果和精确工具引用可以直接定位真实条目，不经过占位。

`--only progressive-work` 分别覆盖 600 条命令、8 条命令加 3 个文件编辑、4 条命令和 40 条外层中间消息。加载期间可取消、靠后的条目可滚动定位，重复展开保留内层滚动位置；600 条的无头首屏只生成 17–18 条控件。深浅主题完整回归均通过，Release 零警告；1,699 项核心回归通过、5 项跳过，另 1 项现有命名管道用例受沙箱限制未纳入。真实 macOS 滚动和帧率待复测。

运行中的命令组标题仅显示单行预览，命令里的换行在标题中视为空格，超宽部分省略；展开单条步骤仍保留完整命令、语法高亮和逐字复制。无头控件测试覆盖运行中多行命令与结束后多行原文。
