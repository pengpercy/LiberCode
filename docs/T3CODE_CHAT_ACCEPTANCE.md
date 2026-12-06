# 对话验收：T3 重放与 macOS 真机

固定参照：[T3 Code dd0bf524](https://github.com/pingdotgg/t3code/commit/dd0bf5244c96b626db95a212415952d7e4a458c2)。本表与 [8 组对话计划](T3CODE_CHAT_PARITY_PLAN.md) 配套。离线回归、macOS 原生界面、已登录提供方分别记录；离线通过不等于真机签收。

## 固定参照与预期顺序

| 场景 | T3 源码、重放样本 | 应保留的行为 |
|---|---|---|
| 冷／热启动 | [启动状态](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/packages/client-runtime/src/state/threadExecution.ts)、[两行工作状态](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/TimelineWorkGroupRows.tsx#L346-L480) | 本地受理 → 实時計时与真实智能体 → 准备或实际启动阶段 → 活动/首段答复 → 结算冻结。温启动只展示实际观察到的阶段。 |
| 选择即预览 | [待交接条件](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/packages/client-runtime/src/handoff.test.ts)、[生命周期分隔行](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/V2LifecycleRow.tsx#L665-L768) | 草稿选择仅产生预览，实际发送才交接；同提供方模型/推理变化使用不同分隔行。 |
| 步骤与流式正文 | [WorkLog](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/WorkLog.tsx#L54-L84)、[Markdown 分块回归](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/markdownStreamBlocks.test.ts)、[命令输出流](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/server/src/orchestration-v2/testkit/fixtures/command_output_streaming/codex_transcript.ndjson#L55-L58) | 步骤可展开且整行无悬停底色；逐段正文顺序稳定。部分 LiberCode 驱动仅在工具事件时提供输出尾部，不能从最终尾部正确推断所有驱动均支持逐块更新。 |
| 审批、问题与计划 | [审批请求与响应](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/server/src/orchestration-v2/testkit/fixtures/subagent_v2_approval/codex_transcript.ndjson#L51-L53)、[问题 #0 与定向回答](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/server/src/orchestration-v2/testkit/fixtures/plan_questions/codex_transcript.ndjson#L32-L34)、[检查清单替换](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/server/src/orchestration-v2/testkit/fixtures/todo_list/codex_transcript.ndjson#L29-L33)、[计划提案最终项](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/server/src/orchestration-v2/testkit/fixtures/proposed_plan/codex_transcript.ndjson) | 授权与答案属于原轮，不作为新消息发送；清单快照替换，只有当前轮的最终结构化提案进入正文。 |
| 停止和历史浏览 | [Codex 停止](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/server/src/orchestration-v2/testkit/fixtures/turn_interrupt/codex_transcript.ndjson#L26-L34)、[Claude 停止](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/server/src/orchestration-v2/testkit/fixtures/turn_interrupt/claude_transcript.ndjson)、[位置锚定](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/timelineScrollAnchoring.ts)、[会话查找](https://github.com/pingdotgg/t3code/blob/dd0bf5244c96b626db95a212415952d7e4a458c2/apps/web/src/components/chat/ThreadFindProvider.tsx) | 停止只影响正在运行的一轮，原历史和已显示部分保留，不重发；上翻与查找不被持续输出拖回到底部。 |
| 用户上传图片 | [用户消息缩略图](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/web/src/components/chat/TimelineUserMessageRow.tsx#L523-L544) | 上传后在已发送的用户消息显示缩略图；只有图片也成条，点击放大。 |
| 助手生成图片 | [Codex 生成事件](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/server/src/orchestration-v2/Adapters/CodexAdapterV2.ts#L6437-L6453)、[最终答复收录图片](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/server/src/orchestration-v2/Adapters/CodexAdapterV2.ts#L7480-L7507) | 成功生成的图片出现在助手回复，不藏在工具折叠里；没有正文也显示；另一轮生成结果不能串入。 |
| 重开会话查看图片 | [T3 图片预览](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/web/src/components/chat/ExpandedImagePreview.tsx) | 重开会话后，用户上传与助手生成的图片仍归属各自消息，能点开；缺失时明确提示。 |
| 用量限制与原会话续跑 | [T3 专项、证据和提供方能力矩阵](T3CODE_USAGE_LIMIT_PARITY.md) | 额度终止有独立警告，按本机时区显示可信期限；仅显式允许且能续接原会话时派发一条应用消息。 |

## Linux 离线回归

从仓库根目录运行；继续使用云电脑本地 CI，不改 GitHub Actions：

```sh
dotnet test tests/LiberCode.Core.Tests/LiberCode.Core.Tests.csproj --filter 'FullyQualifiedName~T3ChatAcceptanceReplayTests|FullyQualifiedName~CodexUserQuestionWireTests|FullyQualifiedName~ProviderApprovalTests'
```

- `T3ChatAcceptanceReplayTests` 使用 501 轮合成历史，连测交接预览/切回、实际交接、双计时、停止与迟到事件；另一条按序回放计划和长工具输出，再重开 SQLite 检查跟进内容和去重。不是 Avalonia 屏幕或滚动性能测试。
- `CodexUserQuestionWireTests`／`ProviderApprovalTests` 使用本地假进程重放 RPC：同轮问题、一次答复、取消、拒绝、错误线程和晚帧隔离。模拟输入没有真实账号和会话信息。
- 图片：`--only attachments` 用无头 Avalonia 对 SQLite 重开后的两类图片真实点击，检查放大和纯图片回复；`CodexGeneratedImageTests` 重放晚到的生成事件、串轮、失败与路径边界。先接本机 Codex App Server 返回的有效 PNG，可用该会话生成目录里的文件或正式事件的内联数据。未接 SSH 图片转运、其他提供方结构化图片、任意 Markdown 远程图片，也不追溯旧版本未保存的生成事件。
- 记录目标提交、测试数、失败数和运行平台。测试机没有触发的真实提供方行为仍标“未触发”或“未测试”。

## macOS 15 原生 A/B（待验）

使用独立测试资料库、临时工作区，不改日常历史。记录 LiberCode 提交/版本、T3 版本、macOS 小版本、机器架构、主题、语言、缩放。只在实际可用的 Intel 或 Apple Silicon 上签收，不用 Rosetta 代替 Intel 真机。高优先级场景在简体中文、英文和浅色、深色各试一遍，并用鼠标、键盘分别操作。

| ID | 操作 | 通过条件；任一不符即失败 |
|---|---|---|
| M01 | 完全退出应用再打开，空闲 5 秒，然后在新会话发送；Codex、Claude Code 各做一次。 | 空闲无计时；本地受理后立即显示「已工作」及实时数字，第二行显示实际智能体图标、名称和对应的准备/启动状态。计时不等首字、不回跳；出现真实输出后状态立即更新；终态冻结。 |
| M02 | 上一轮完成后紧接着发送、另开会话、恢复旧会话，分别比较。 | 新一轮独立计时；已观察到的热复用/恢复不显示成长时间冷启动；没有观察到的插件、MCP、技能阶段不凭空出现。 |
| M03 | 有 Codex 历史时选择 Claude，不发送；切回，再切过去并发送；另试同提供方改推理等级。 | 不发送就显示带正确图标和两端名称的交接预览；切回立即消失，且不新增消息或执行。发送后仅有一条正式交接，失败不标成功；同实例不出现跨提供方交接。 |
| M04 | 悬停工作标题、读/改/执行步骤；用 Tab/Return/Space 展开，点复制等原有动作，试宽表格及未闭合围栏。 | 整行无悬停底色，键盘焦点和展开/折叠不变；模型选择器选中样式不受影响。围栏闭合后不重复渲染，宽代码/表格只在内部横滚。 |
| M05 | 用安全测试项目触发审批，分别允许一次、拒绝、关闭；Codex Plan 触发澄清题，试选择、允许时手填、取消。 | 权限/问题不串轮，无默认答案自动提交，无伪造的新消息；取消/断开及时清除挂起卡，任务清单和最终提案互不覆盖。无能力的驱动不展示假按钮。 |
| M06 | 流式回复时连续按停止，再发另一条；重开同一会话。另在接近终态时停止。 | 之前已完成历史和可见的中断部分保留；停止不重复发送，迟到回复/错误不覆盖新轮；已确认的最终回复不被停止降级或重复保存。 |
| M07 | 至少 500 轮的测试历史；跨页上翻，继续输出时离开底部，改变输入框高度、加载测试图后回底；搜索消息、代码及附件并切会话返回。 | 旧页增加时锚点不跳、不重复；离开底端不被拖回，回底恢复跟随。历史结果可定位，键盘可顺序导航；搜索结束、折叠及切会话后保留合理位置，历史不丢。 |
| M08 | 比较主聊、侧聊、只读历史与网络断开。 | 已结算内容/计划在各视图一致；只读无提交或变更操作；离线功能受限时提示明确，旧历史仍可正常浏览。 |
| M09 | 把对话缩到窄栏，用鼠标、Tab 与可用触控硬件试消息动作；让一轮输出停在流式或工具收尾。 | 动作栏不盖正文、不改变行高；触摸第一次只揭示；回复在确实结算后才可复制。真实工具组展开时工作计时和滚动位置不跳。 |
| M10 | 打开一个带嵌套引用的洞察块并查找引用；把长计划收起，从卡片复制和另存。先取消，再用临时文件试确认覆盖。 | 查找能定位已显示的引用；复制和另存保留计划原文，取消不改文件，确认覆盖较短版本后旧尾部不残留。系统文件选取器和剪贴板须实测。 |
| M11 | 本机 Codex 真实触发问答后先选择或自填，收起再展开；收起后试数字键、普通发送，随后换轮。 | 收起仍显示等待回答；原答案和题号不变，隐藏交互不提交、普通草稿不发送。过期和替换后不能恢复旧问题；当前仍是每题单选。 |
| M12 | 展开实际命令步骤（含引号、变量、管道和选项），切换深浅色，复制命令；点聊天里的裸 URL、Markdown 链接；展开一条思考。 | 高亮只在展开的命令正文中出现，命令可完整复制，终端输出仍原样；HTTP(S) 用系统浏览器，应用预览栏保持原有状态；思考正文没有应用生成的「思考摘要」。 |
| M13 | 在侧栏会话和聊天文本上分别右键；浅色、深色各试一次，再打开会话菜单的子项，用 Esc 关闭。 | 圆角边框和阴影完整可见，菜单不因给阴影留白而偏离指针，子菜单同样清晰；键盘与点击外部的关闭行为不变。AppKit 菜单栏不受影响。 |
| M14 | 在对话底部展开一组长命令、混合的 8 条命令＋3 个文件编辑，再试短组；打开后滚到组尾，快速收起／再展开，最后点击历史引用跳到靠后的步骤。 | 长组点击后箭头和下展开场立即响应，短组不闪占位；真实条目出现后不跳离标题，重复展开不重载且保留内层滚动位置，快速关闭不重开旧状态，引用仍准确。外层中间消息很多时也先给反馈。 |
| M15 | 发一条只含图片的消息，再试带文字和图片的消息；重开同一会话。 | 用户消息各自显示图片，点击放大，不混进助手回复；重开后仍可见。 |
| M16 | 本机 Codex 生成 PNG：分别请求带正文、只返回图片、两张图片，重启应用再开历史。 | 图片出现在助手消息正文位置，能放大，纯图片也显示；同项重复事件不重复插入。仍需已登录 Codex 实机验收。 |

## 本机已登录提供方（待验，与 M 项独立）

只在已有授权的测试环境使用已登录的提供方。不新登录，不修改权限，不使用真实业务话题。记录 CLI 版本、架构、启动模式，分别跑冷启动、同 thread 续聊、跨提供方交接；比较可见顺序，不把服务端随机耗时当成 UI 退步。

- **Codex**：本机受支持 App Server，观察首轮和续聊，原位补充应明确成功或进入适用的排队路径。仅在模型实际提出结构化问题后签收 Plan 问答；测试审批时不扩大执行权限。
- **Claude Code**：观察冷/热启动、恢复、连续两轮与中断；只对实际暴露的问答及审批能力签收，不由 Codex 结果推断 Claude 支持。
- 判定只用“通过”“失败”“未触发”“未测试”。代理、SSH、其他提供方及另一架构不可自动算通过。录屏从提交前开始，延续到结束与重开历史；只留脱敏画面和必要元数据，不上传账号、问题答案或原始应用日志。

## 运行指示和主界面文字颜色

对照 T3 [`734ca3f`](https://github.com/pingdotgg/t3code/tree/734ca3feeb356a3525439d52c8890bd5cee7f3b7)：

- [运行中断](https://github.com/pingdotgg/t3code/blob/734ca3feeb356a3525439d52c8890bd5cee7f3b7/apps/web/src/components/chat/V2LifecycleRow.tsx#L89-L109)独立成分隔行，保留已有部分输出，不占用助手正文。准备阶段中断才显示启动前原因，失败、取消、用量限制仍保留各自的语义。
- [上下文交接](https://github.com/pingdotgg/t3code/blob/734ca3feeb356a3525439d52c8890bd5cee7f3b7/apps/web/src/components/chat/V2LifecycleRow.tsx#L689-L788)仍按既有待交接/已提交规则出现；已提交分隔行在对应用户消息之前，使用模型短名、提供方图标和已配置实例标签，不显示认证凭据。注册目录刷新后可以更新旧会话显示。
- [命令活动摘要](https://github.com/pingdotgg/t3code/blob/734ca3feeb356a3525439d52c8890bd5cee7f3b7/packages/client-runtime/src/work-log/threadFeed.ts#L2733-L2749)在运行期间显示「正在运行 程序名」，终端展开仍读原命令和输出；无法安全辨识时仅显示「正在运行命令」。
- [主机压力](https://github.com/pingdotgg/t3code/blob/734ca3feeb356a3525439d52c8890bd5cee7f3b7/apps/web/src/components/sidebar/SidebarHostPressureWarning.tsx#L140-L171)在侧栏底部报告严重主机压力。采样本机及已经登记且当前执行对话的 SSH 主机；断连/无读数不当作过载。Linux 读取 PSI 和 CPU 计数，macOS 读取系统负载、空闲及内存，Windows 本机目前仅磁盘。离线测试使用模拟采样，不涉及真实远端；没有 T3 的 cgroup/后台智能体资源归因。
- [主界面前景色角色](https://github.com/pingdotgg/t3code/blob/734ca3feeb356a3525439d52c8890bd5cee7f3b7/apps/web/src/index.css#L1208-L1219)按正文、次要信息、占位、链接、运行状态、增删行数分别对齐；只修改主窗口文字，不把样式传播到设置窗口，也不替换背景、布局或交互。自定义主题不在本次默认配色对照范围。

### 提供方重试提示

- 对照 T3 `80526eb` 的 [Codex 通知适配](https://github.com/pingdotgg/t3code/blob/80526ebf1c3539bb0d8fc80a23be769b01622aef/apps/server/src/orchestration-v2/Adapters/CodexAdapterV2.ts#L5891-L5970)、[文案映射](https://github.com/pingdotgg/t3code/blob/80526ebf1c3539bb0d8fc80a23be769b01622aef/apps/web/src/session-logic.ts#L334-L397)和[失败行](https://github.com/pingdotgg/t3code/blob/80526ebf1c3539bb0d8fc80a23be769b01622aef/apps/web/src/components/chat/TimelineWorkEntryRow.tsx#L478-L528)。
- Codex App Server 的同线程、同原生轮次 `error(willRetry: true)` 更新一条提示；原生轮次结束才显示恢复或失败。503 失败保留真实计数（例如 3/5）、错误简述和时间，重开会话仍可见。不主动重试，不重发提示词，不把其他线程的错误写进当前轮。无重试通知时不编造次数；用量限制继续显示原有橙色重置时间提示。
- 离线验收：模拟 App Server 的 1/5 → 3/5 → 503、外来线程/轮次、无上限等待；Avalonia 深浅主题检查真实消息列表和 SQLite 历史。此项不声称其他智能体已接入其各自的重试协议。
