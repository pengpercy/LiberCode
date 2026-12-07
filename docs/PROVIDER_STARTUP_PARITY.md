# C01 专项：智能体启动与 T3 对照验收

参考基线：[T3 f3e5eae](https://github.com/pingdotgg/t3code/tree/f3e5eaed8c8c7bee90bbb2bfc48721d0c050cda4)；LiberCode 起点为 53e8e1e。这里核对实例配置、可执行文件、设备与工作目录、探测与登录、首次握手、报错、取消和清理，不把模型能力、完整协议或外观混算为启动已对齐。保留 LiberCode 已有的权限、代理和隔离边界，不通过放宽权限来追求对齐。

证据分开记录：**源码**（找到对应实现）、**夹具**（离线真实子进程或模拟服务）、**实机**（签名包、实际账号及提供方）、**未完成**。某条夹具通过不意味着整条启动链等价。

## 第一组 · 五线处理已定位且可离线验证的差异

| 线 | 差异和处理范围 | 验收条件 |
| --- | --- | --- |
| S01 Codex | 探测和会话的 App Server 身份与初始化分散；探测没有使用实例的兼容启动参数。 | 假 CLI 验证启动身份、显式覆盖、协议初始化和启动参数过滤；不复制 T3 标识，不靠探测设置削弱会话权限。 |
| S02 Claude Code | 无提示的能力探测可能启动用户 hooks、连接 IDE 或留下探测会话；企业托管 MCP 配置和严格 MCP 参数相冲突。 | 假 CLI 验证探测和真实会话隔离，托管配置存在时不加冲突参数；真实登录、业务 gateway 和 SDK 会话另验。 |
| S03 ACP / OpenCode / Antigravity | ACP 未明确拒绝不支持的协议；OpenCode 授权成功但空/无效目录可能误判；打开模型选择器会重复启动 Antigravity。 | 不兼容版本在创建会话前停止；空/无效目录不标为 Ready；选择器不触发 Antigravity 子进程，显式检测仍可用。 |
| S04 Muse / Pi / 原生驱动 | Muse 缺少上游启动环境净化和版本前置检查；核对 Kiro/FX 真实 ACP 入口，避免把已有 ACP 当成缺失。 | 无真实凭据的程序验证版本失败不会启动桥接，启动环境不会串用；Pi 完整状态探测与其他驱动按第二组继续。 |
| S05 共享启动层 | Linux AppImage 挂载目录可能污染工具解析和子进程；有限命令的输出没有上限。 | 挂载路径过滤不影响外部工具或显式设置，输出泛滥时停止子进程且不回显原始输出，尊重取消。 |

**第一组结果（夹具）**：5 条线已落地，Release 构建 0 警告，151 项定向测试通过。只完成表中界定的差异，未使用任何真实账号，也未实测签名包。

## 第二组 · 五线追查剩余的实现差异

| 线 | 未完成的范围 | 验收条件 |
| --- | --- | --- |
| S06 Codex 运行寿命 | T3 的共享 App Server 卸载、空闲与重连，不等同当前每轮单独起服务；探测回收策略也不同。 | 先用隔离夹具覆盖同实例与跨实例复用、旧进程不能串会话、取消/断连及启动失败后重试，再决定是否改变生产生命周期。 |
| S07 Claude 生命周期 | 网关/PAT 等不应误判为第一方登录；SDK 初始化、探测超时、退出中断策略有差异。 | 有实际握手才能确认可用；自定义网关不补第一方模型；超时、用户取消、启动失败的可见状态可区分。 |
| S08 OpenCode / ACP 深入 | OpenCode 外部 HTTP 健康握手和工作区目录；ACP v2 与 Antigravity 冷探测策略。 | 假服务器核验健康检查、工作区与中断；ACP 只声明已实现版本；Antigravity 背景扫描不做昂贵提取但不会把未知账号标成可用。 |
| S09 其他原生提供方 | Pi 的只读状态与命令探测、Cursor SDK 的控制面 HTTP、Kiro / FX 模型或 Agent 启动能力。 | 每个提供方独立走启动夹具和首轮回包；区分无模型、无授权、运行时不兼容、未连接。独立 xAI Grok 不是 T3 的 Grok Build。 |
| S10 公共启动边界 | RPC 帧/消息和 stderr 限流、Mise 自动探测、外部登录终端环境及 SSH 路线。 | 有界内存与超时；缺工具不会因后台探测自动安装；SSH 不发送本机代理或凭据；正常关闭保留既有权限限制。 |

**第二组结果（夹具）**：5 条线的第一批改动已落地，Release 构建 0 警告，194 项定向测试通过。已验证 Codex 初始化期限与退出分类、Claude 自定义网关不误报登录、OpenCode HTTP 健康探测、Kiro/FX 版本与账号检测、RPC 启动帧限长和本机后台 Mise 离线。共享 Codex 服务与 Claude SDK 生命周期、ACP v2 等架构项仍未等价，不能据此关闭 S06–S10 的全部范围。

## 第三组 · 五线补足离线覆盖

| 线 | 本组范围 |
| --- | --- |
| S11a Codex | 运行真实 Linux apphost 的离线夹具，检查 PID / PGID / SID、后代、工作目录、参数与 stdio；不对用户或未知进程发信号。 |
| S12a Claude | 有界初始化与模型选项握手，区分超时、拒绝、断开与调用方取消，不发送未初始化的消息。 |
| S13a Antigravity | 只有未检查的本机实例才走不启动进程的安装快检；保留完整探测，文件存在不等于账号可用。 |
| S14a Cursor SDK | 单次账号/目录 HTTP 请求预算和一次仅超时重试，不重试认证/套餐/调用方取消。 |
| S15a SSH | 使用实际启动参数构造经过模拟的远端 shell；区分远端配置路径和环境字面值，验证引用和本机代理隔离。 |

**第三组结果（夹具）**：5 条线均已验证，Release 构建 0 警告，累计 213 项定向测试通过。Linux 实际 apphost 验证通过（隔离测试进程组、继承 PID/参数/环境/目录及标准流、exec 失败返回 127）；这不是 macOS 验收。

## 第四组 · 继续补五条离线验证线

| 线 | 范围 | 验收与边界 |
| --- | --- | --- |
| S16 Codex | 本机成功短探测的退出路径 | 先收 stdin、给进程有界退出机会；挂起回收，远端、登录、用户取消和真实对话不挪用这条路径。仍不是共享 App Server。 |
| S17 Claude | 启动结束后的用户取消 | 只在协议与生命周期可验证时发送中断；不新增授权或继续发送请求，保持有界进程回收。仍不是完整 SDK 生命周期。 |
| S18 ACP | 不兼容会话初始化的行为 | 区分明确支持版本、无效响应和错误；不让不兼容响应通过到创建会话，不据此宣称 v2。 |
| S19 Cursor SDK | 账号、模型目录 HTTP 的本机实例网络范围 | 仅选择该实例设置的代理和绕过规则；固定官方控制面、保留不跟随重定向、不修改宿主网络。 |
| S20 共享诊断 | 探测故障分类与隐私 | 可区分无法启动、超时与输出上限；日志只含固定状态标签，不记录命令参数、环境值或提供方输出。 |

**第四组结果（夹具）**：五条线均已实施并通过离线回归。Release 构建零警告，268 项定向测试通过。Codex 本机成功短探测最多等 450 ms 退出；Claude 活动轮取消立即停审批，若已发送首条用户消息才尝试 interrupt，最长 300 ms 后强制回收；ACP 明确不兼容版本与损坏响应分别处理，已声明模型选项不能静默回退；Cursor 的固定地址账号/模型 HTTP 读取使用实例代理；本机探测诊断只记录固定故障类别。没有开启共享 Codex App Server、完整 Claude SDK 生命周期或 ACP v2，也没有改外部 OpenCode 的 HTTP 代理策略。

## 补充离线 A 组 · 启动接口与模型目录

| 线 | 已验证的范围 | 保留的边界 |
| --- | --- | --- |
| A1 Codex | 桌面本机 composer 的只读 App Server 复用；隔离实例、账号配置、工作区、启动参数和环境；旧进程回收 | 仅允许初始化和 skills/list。真实对话每轮拥有独立 MCP 权限与进程；当前不能用该复用入口启动对话。 |
| A2 Claude | 保留有效主会话标识，设置握手完成且首条用户输入写入后才发布；提前结束和交接失败可见 | NativeAOT 仍使用 Claude CLI。没有引入长驻 Agent SDK 查询、动态 MCP 注册或消息级恢复。 |
| A3 ACP | 实现 v2 Preview 的明确协商和空会话创建，验证协商响应，不发送授权或消息 | A 组 API 仅在离线夹具验证；A 组生产调用仍按 v1。B 组另验可安全接入的 v2 路径。 |
| A4 Antigravity | 同实例显式 API 密钥、配置和二进制范围内缓存已验证目录；区分未知与已确认空目录；改配置、换密钥或移除时失效 | 不把缓存作为登录或健康证据。OAuth、ADC、SSH 无稳定账户身份，不复用目录。 |
| A5 OpenCode HTTP | 探测、目录与对话共用实例代理及 NO_PROXY；回环服务器验证路由、绕过和禁止重定向 | 只对配置的来源生效，不修改全局代理，也不把代理凭据写进实例设置。 |

**A 组结果（夹具）**：Release 严格构建 0 警告，302 项定向测试通过。全量 1,315 项通过，5 项可选基准跳过，1 项既有的云端命名管道权限失败。没有使用真实账号或 SSH。

## 补充离线 B 组 · 生命周期与回归

| 线 | 实施范围 | 仍未对齐 |
| --- | --- | --- |
| B1 Codex | 只读复用验证并发排队、独立取消、账号重配置、空闲回收及断开后的下一次查询；不重发失败请求 | T3 把 MCP 授权按会话注入；本应用现有本机对话按每轮把桥接参数放在进程启动参数，不能直接共享真实对话进程。 |
| B2 Claude | 主会话结果到达即停审批、抑制迟到中断；按请求 ID 取消；有界回收；用原生 resume 测试首轮和续轮只各发一次 | 仍是隔离的逐轮 CLI，不等同 T3 长驻 SDK 查询、并行审批 UI 或动态 MCP。 |
| B3 ACP | 本机 ACP Registry 可在设置显式启用 v2 预览；有限文本轮次、确认空闲后续聊、按会话处理状态、否决工具审批、尽力取消、无自动降级或重发 | 默认仍 v1；预览只接受全权限文本，不支持图片、审批交互、SSH、应用 MCP/委派或完整 ACP v2。 |
| B4 Cursor SDK | 会话 worker 在完成回执之前清理；取消/流退出通知 worker 停止；有界等待并回收；不重发 | 每轮隔离 worker；没有 T3 的长驻进程复用，也没有替换 SDK 版本。 |
| B5 综合回归 | 经公共探测和执行入口检验 Kiro、FX、OpenCode 的启动、权限拒绝、取消/失败和新会话，断言无跨实例配置或重复消息 | 本机夹具不证明真实账号、原生系统或远端 SSH 行为。 |

**B 组结果（夹具）**：云电脑 Release 严格构建 0 警告；326 项定向测试全部通过。全量 1,339 项通过，5 项可选基准跳过；仅既有的云端命名管道权限测试未通过，单独重跑仍报 Permission denied。已验证两组离线用例，不等于已关闭以上协议和架构差异，也未完成实机验收。

## 架构补充组 · 进程归属与会话权限

| 线 | 本组范围 | 保留的边界 |
| --- | --- | --- |
| Codex 真实对话 | 同一应用会话、原生会话、实例、账号和运行策略才复用；每轮单独挂载 MCP，只有收到精确卸载确认才保留 App Server。仅在首次握手、不曾创建会话或发消息时可回到独立进程。 | 不在同一进程并发跑多个对话；远端、自定义启动参数和未确认支持的 CLI 继续用独立进程。 |
| Claude MCP | 提供方启动参数 `--libercode-dynamic-mcp` 可试用动态注册：发送首条消息前挂载本轮连接，结束撤销，撤销不明则回收。自定义 `--mcp-config` 保持原路径。 | 仍逐轮启动 CLI。主轮结果不保证原生会话空闲，后台可能唤醒下一轮；长驻 SDK 需要独立于每轮的传输、审批和 MCP 授权生命周期。 |
| ACP v2 预览 | 发现已声明的模型，等待确切切换确认；同一会话前台支持的审批交给用户，只能本次允许或拒绝，取消、后台、跨会话或未知请求不授权。只有明确声明能力的智能体才发送受限图片附件。 | 预览默认关闭，v1 不变；未完成全部协议，仍不支持通用附件和实时快照替换。 |
| Cursor SDK | 同一会话和有效环境下可跨轮复用 Node worker，每轮独立创建或恢复 Agent、注入当轮 MCP、清理完成才归还；同一存储目录不并发执行。 | 复用的是 worker，不是 Agent 或上一次权限连接；取消、协议异常、凭据和权限变化不复用或自动重发。 |
| 宿主与回归 | 挂接真实路由的会话归属，关闭路由会回收进程；最后发消息前复核本地存储的实例凭据。覆盖换账号、工作区、权限隔离和下一轮。 | 本机离线夹具不证明真实 SDK 服务、签名系统或 SSH 行为。 |

**本组结果（夹具）**：Release 严格构建 0 警告，358 项定向测试通过（较上组增加 32 项）。全量 1,371 项通过，5 项可选基准跳过，仅既有云端命名管道权限测试失败。验证了真实子进程的协议与生命周期；未使用真实账号或稳定版 Codex 服务，未实测签名 Mac 或 SSH。

## 下一批 · 五线继续对齐运行时

| 线 | 本批范围 | 保留的边界 |
| --- | --- | --- |
| Claude | 启动参数 `--libercode-live-query` 可试用持久 stream-json：同一本机会话、显式 API key、同启动策略，当前轮结束且已确认空闲、撤销当前 MCP 后才保留。重新接入下一轮工具和审批；后台或异常信号有界回收。 | 不是引入 Node Agent SDK；CLI 不报告空闲、OAuth、自定义启动覆盖和远端等不复用；保留原本按轮启动。 |
| ACP v2 | 确认提交回执和精确用户消息回显后，实时按消息 ID 追加、替换或清空；旧快照不得进入新轮，桌面通过同一路径保存最终及历史 Markdown。 | v1 不变，推理仍在轮次结束时显示；尚未完成通用附件、所有后台工作或全部 v2 兼容。 |
| Codex | 同账号、工作区及运行权限范围内，不同应用对话可以串行复用空闲 App Server；必须确认前一原生会话卸载，按当前会话及轮次过滤消息和审批。 | 活跃对话仍各自隔离，不并发复用同一进程；近程所有权校验不替代桌面的持久会话授予。 |
| Cursor | 在 SDK 接受本次请求前限定 45 秒，并校验轮次 ID、握手顺序和帧大小；接受后正常流式回复不受启动超时限制。超时、断开或异常帧只回收当前进程，不自动重发。 | 下一轮仍重新建立 Agent 和 MCP 配置，未验证 SDK 可在同一 Agent 安全撤销和替换授权。 |
| 隔离回归 | 使用本机夹具注入旧会话晚到的消息、结束事件和重复审批 ID；断开前已提交的请求不能重复发送。 | 不以假 CLI 或模拟 SDK 替代真实账号、实际提供方和签名平台验收。 |

**本批结果（夹具）**：云电脑 Release 严格构建 0 警告，377 项定向测试全过，桌面 ViewModel 的实时更新及保存 8 项检查通过。全量 1,390 项通过、5 项可选基准跳过；仅既有的云端命名管道权限测试未通过。未使用真实账号，未验证签名 Mac 或 SSH。

## 第五组 · 五线实机验收

| 线 | 必须在实际环境验证 |
| --- | --- |
| S11 macOS 已签名安装 | 从 Finder 启动，确认所选工具、配置目录、代理和退出回收；Codex 同组信号不会带走桌面。 |
| S12 Claude 账号与网关 | 分别测试订阅、CLI 登录和经授权的自定义网关；记录启动到第一条流式事件，取消后可再次发起。 |
| S13 其他已授权提供方 | Cursor SDK、Antigravity、OpenCode、ACP 等分别用可用账号或服务器验收，不把模拟结果充作实机。 |
| S14 SSH 与平台 | 在授权远端与真实 macOS/Windows/Linux 环境验证 PATH、工作目录、权限边界、代理继承和回收。 |
| S15 证据回填 | 从设置或模型选择器真实触发探测和对话，复查对照表及所有剩余差异；没有证据的项目保留未验收。 |


**第五组状态：未实测。** 本轮只连接了 Linux 云电脑，没有签名 Mac 环境、真实提供方账号或授权 SSH 测试设备。第二区分出的实现差异继续独立处理；这些实机项目不会用模拟结果关闭。本专项暂不改变产品已有授权、SSH 主机信任、用户身份、可用性或自动更新策略。

## 续聊的时间线提示：提交、冷启动与恢复分开

[T3 的运行状态投影](https://github.com/pingdotgg/t3code/blob/80526ebf1c3539bb0d8fc80a23be769b01622aef/packages/client-runtime/src/state/threadExecution.ts#L135-L211)区分提供方报告的启动、连接与恢复阶段。LiberCode 提交新消息时先开始计时并显示准备状态，不再无条件显示「正在启动」。Codex、Claude Code 和 Cursor SDK 只在实际启用冷进程来开启新会话时显示「正在启动」；已知会话需要重新载入时显示「正在恢复」，可直接复用的就进入思考状态。Cursor 复用的是 worker，仍可能调用 SDK 恢复同一 Agent 会话。没有阶段证据的适配器保持准备状态直到报告进展。

保持原有进程池和权限策略：Codex 进程是否复用取决于匹配作用域、进程空闲和安全卸载等条件；无可复用进程时仍可通过原生会话 ID 恢复。登录、配置切换、工作目录和权限边界不因这次展示改动而放宽。离线夹具同时查看 PID、会话 ID 和阶段提示，不凭 UI 文案判断是否新建了会话。

## 跨轮连续性与上下文重放边界

参考 T3 `c51bab1`：[会话管理器先复用已加载的同一原生线程，必要时才恢复](https://github.com/pingdotgg/t3code/blob/c51bab12b8ee18734b1632d1216e40877261752e/apps/server/src/orchestration-v2/ProviderSessionManager.ts#L3019-L3083)，[失败的启动不清除原有线程身份](https://github.com/pingdotgg/t3code/blob/c51bab12b8ee18734b1632d1216e40877261752e/apps/server/src/orchestration-v2/ProviderSessionManager.ts#L2958-L2981)，[Codex 恢复原 ID 时不读取整个历史](https://github.com/pingdotgg/t3code/blob/c51bab12b8ee18734b1632d1216e40877261752e/apps/server/src/orchestration-v2/Adapters/CodexAdapterV2.ts#L8951-L8978)。

- 同一实际实例、账号配置和工作目录优先保留原生 ID。已证实的身份不会因 503、用量限制、取消或中断被删除。继续发消息时不重放原生会话已经覆盖的聊天；身份与本轮是否成功独立。对成功会话的旧数据库记录保持兼容，但不把旧失败记录的未知 ID 当作证据。已知存在原会话而无法确认时，不静默改走新会话。跨实例或不兼容设置的 handoff 仍按原边界执行。
- Codex App Server 成功安全卸载后，兼容进程按 T3 可恢复 runtime 的默认值空闲 2 分钟。计算的是空闲时间，不再因执行了较长命令就丢掉已安全卸载的进程。空闲回收后使用原 ID 恢复。仍只保留有界的单个空闲连接，保留原安全卸载、认证和每轮 MCP 授权；这与 T3 可以把已加载的原生线程保持在共享服务内并直接开始下一轮，**不是同一种进程架构**。
- Claude 保持已支持范围内的长驻查询，其他采用 CLI `--resume`；Cursor SDK 对 `Agent.resume` 返回的 ID 做一致性检查再发消息；托管 Antigravity 只在原会话由适配器验证、且明确回报空闲时发送；ACP v2 继续按已协商能力恢复。没有可验证 resume 的适配器不承诺与 T3 等价。不要用降低权限隔离换取更多复用。
- 验收看实际请求：持久化失败轮、重开数据库后保留原 ID，只有一次 `thread/start`，后续 `turn/start` 只含新输入；用 PID 验证进程复用和空闲回收。缓存命中及账单要用同一真实账号、模型和路由的供应商计量复测，不能从原生 ID 或 PID 推断。
- OpenCode 现有 HTTP 适配器先核对原会话 ID 及目录，然后只向同一个会话发送最新消息。会话不存在、ID 不符或工作目录不匹配时不发消息、不另开会话；OpenCode 的其他传输和自动额度续跑不在这一项中。

### Codex 已加载原生线程的跨轮复用

基准：[T3 ProviderSessionManager 原生线程加载](https://github.com/pingdotgg/t3code/blob/c51bab12b8ee18734b1632d1216e40877261752e/apps/server/src/orchestration-v2/ProviderSessionManager.ts#L3019-L3083)。同一个会话、账号、实例、工作目录、模型和运行权限的正常桌面续聊，在 Codex app-server 连接与线程仍有效时直接走 `turn/start`，不再先 `thread/unsubscribe`、再 `thread/resume`。推理强度随轮传入，不触发重新加载；模型、权限、配置、账号或线程身份变化则不能复用旧加载。并行打开几个会话时分别留驻，最多保留四个空闲加载，两分钟空闲回收；故障、取消、连接断开或授权边界不确定时丢弃内存加载状态，不丢弃已确认的持久化原生 ID。下一轮只按原 ID 恢复，不重发可见历史。

与 T3 的 HTTP MCP 传输不同，LiberCode 仍使用单客户端、仅当前操作系统用户可连接的随机命名管道。管道随原生线程留驻，但工具授权随轮创建和撤销。编排 RPC 必须对应当前原生线程与轮次实际发出的工具启动事件，按工具名、参数比对并一次性消费；工具调用仍由本轮的工作区和权限处理。未获确认、已完成、上一轮或其他线程的调用不得接续。旧版、自定义启动参数、SSH、受限委托或没有可用留驻桥时继续用已有兼容路径，不改变各自的权限行为。

云端检查覆盖同会话续聊、交替切换会话、仅改推理强度、失败和权限切换后按原 ID 恢复，以及 MCP 调用不跨轮借用授权。Mac 真机及真实账号的 `cached_input_tokens` 仍需单独验收，不将线程或进程复用率视为缓存命中率。

### Pi 提供方检测

参照 T3 [Pi 状态探针](https://github.com/pingdotgg/t3code/blob/aa8113c37b13d7063a0c512027d239c34d61d00d/packages/provider-pi/src/server/status.ts)及[驱动](https://github.com/pingdotgg/t3code/blob/aa8113c37b13d7063a0c512027d239c34d61d00d/packages/provider-pi/src/server/driver.ts)。
状态标题参照 T3 [providerStatus.ts](https://github.com/pingdotgg/t3code/blob/aa8113c37b13d7063a0c512027d239c34d61d00d/apps/web/src/components/settings/providerStatus.ts)，诊断文字按源文和条件翻译，仅把应用名称换成 LiberCode。参见 [T3 MIT 许可](T3CODE_PI_PROBE_LICENSE.txt)。

- 先以只读的 `pi --version` 验证 CLI（10 秒），再以实例实际的启动参数执行短命 RPC（30 秒）。本机用独立检测目录，探针为 `MISE_OFFLINE=1`、`--no-session --offline`；项目授权挡住 RPC 时只重试拒绝，不代替用户授权。SSH 保留远程路径，不在远端创建检测目录，并默认拒绝新信任。
- 以 `get_state` 和 `get_available_models` 为准：有效空目录为无可用模型，RPC 失败不等于退出登录；保留 Pi default 与自定义模型的启动入口。默认模型所属提供方无可用模型、但其他模型可用时，用 `auth check --json --no-refresh` 细化提示，不刷新凭据；有 `--api-key` 时不查持久凭据。模型按 `provider/id` 去重，读取推理等级和图片能力。
- 工作区命令和技能从本项目的 `get_commands` 读取。此次没有移植 T3 的 Pi 版本兼容性公告服务、独立文本生成的无扩展模型探针、扩展服务等级注入或 `/compact` 执行；不将未实现的选项暴露给用户。

### Antigravity 提供方检测

依据 T3 [AntigravityDriver](https://github.com/pingdotgg/t3code/blob/f0a9d81650bbb327e05e58dee3c57ef8efab2cae/apps/server/src/provider/Drivers/AntigravityDriver.ts)、[AntigravityProvider](https://github.com/pingdotgg/t3code/blob/f0a9d81650bbb327e05e58dee3c57ef8efab2cae/apps/server/src/provider/AntigravityProvider.ts) 和 [AntigravityInstallation](https://github.com/pingdotgg/t3code/blob/f0a9d81650bbb327e05e58dee3c57ef8efab2cae/apps/server/src/provider/AntigravityInstallation.ts)；沿用对应的中英文状态与诊断信息，保留 [上游 MIT 许可证](T3CODE_PI_PROBE_LICENSE.txt)。

- 打开设置和自动检测只确认安装，既不启动 ACP 会话，也不判定账号在线。PATH 探针只运行 `--version` 和 `acp --help`，禁用自动更新，成功结果短期缓存；自定义二进制只解析路径，版本由显式 ACP 探针确认。模型选择器仍走不启动进程的快速检查。
- 手动“重新检测”独立进行 ACP 模型刷新，最长 90 秒，不自动登录或打开浏览器。按 T3 区分明确需要登录、仅安装未检查登录、启动失败、模型目录刷新失败及 1.5.1 之前的受限 CLI；代理缺少 python-socks 的结构化错误只显示已识别的提示，不透传 stderr。
- 沿用 LiberCode 的按配置隔离缓存、ACP 实现和 SSH 支持。此次不移植 T3 的托管运行时安装器、兼容性公告服务、Node 浏览器助手或 PATH 中多个候选的优先级排序。真实 Google 登录需在有 agy 的环境验证。

### 其余提供方检测复核（T3 `f0a9d816`）

以下判定、诊断与模型发现按 T3 逐项核对。这里记录的是提供方检测，不表示整套运行时、真实账户或所有平台均已验证。

| 提供方 | 本轮对齐 | 保留的实现差异 |
|---|---|---|
| [Codex](https://github.com/pingdotgg/t3code/blob/f0a9d81650bbb327e05e58dee3c57ef8efab2cae/apps/server/src/provider/CodexProvider.ts#L1120-L1157) | 有可见模型不代表已登录。账号结果不明但无需 OpenAI 登录时，仍可选择发现的模型，状态保持未知。 | 保留 LiberCode 的 app-server 生命周期与模型更新缓存。 |
| [Claude Code](https://github.com/pingdotgg/t3code/blob/f0a9d81650bbb327e05e58dee3c57ef8efab2cae/apps/server/src/provider/ClaudeProvider.ts#L707-L872) | 先检查版本，再从原生初始化读账号和模型能力；只在有明确证据时判定未登录。 | 自定义网关不能由握手证明凭据有效，保持未知；并非 T3 的 SDK transport。 |
| [Cursor SDK](https://github.com/pingdotgg/t3code/blob/f0a9d81650bbb327e05e58dee3c57ef8efab2cae/packages/provider-cursor/src/server/CursorSdkCatalog.ts#L124-L181) | 区分无效凭据、套餐限制、企业账户资料不可读、目录失败与空目录；保留模型别名。 | 仍走 LiberCode 的重试节奏和 Cursor CLI 入口，不把 T3 的 Grok Build 当成 xAI Grok。 |
| [OpenCode](https://github.com/pingdotgg/t3code/blob/f0a9d81650bbb327e05e58dee3c57ef8efab2cae/packages/provider-opencode/src/server/status.ts#L1163-L1196) | 已连接服务器但上游列表为空，不再误报未认证；按服务器报告的模型 ID 建目录。 | 本地仍用 CLI 列表；未移植 T3 的托管 HTTP 服务器和 OpenCode v2。 |
| [Muse](https://github.com/pingdotgg/t3code/blob/f0a9d81650bbb327e05e58dee3c57ef8efab2cae/packages/provider-muse/src/server/status.ts) | 版本和编号、离线只读 MSP 目录、Meta 范围和推理选项。 | 不把可列出目录等同为账户已认证。 |
| [Kiro](https://github.com/pingdotgg/t3code/blob/f0a9d81650bbb327e05e58dee3c57ef8efab2cae/packages/provider-kiro/src/server/status.ts#L378-L473) | 按 whoami 退出状态与明确的无账号 JSON 判定；模型探测失败不撤销已确认登录。 | 未暴露没有接通执行的 Agent 切换和推理预设。 |
| [Fx](https://github.com/pingdotgg/t3code/blob/f0a9d81650bbb327e05e58dee3c57ef8efab2cae/packages/provider-fx/src/server/status.ts#L272-L389) | 分别探测网关、Codex、Grok 和本机配置的后端；模型保留后端身份，ACP 先确认切换后端再选模型。 | 远端只探测内建后端；未移植 T3 的分后端目录合并和可选权限设置。 |
| [ACP Registry](https://github.com/pingdotgg/t3code/blob/f0a9d81650bbb327e05e58dee3c57ef8efab2cae/packages/provider-acp-registry/src/server/probe.ts#L522-L728) | 按 T3 等待同会话的迟到模型通知、区分认证所需配置，并仅在协议明确支持时清理本次测试会话。 | ACP v2 仍是 LiberCode 独立的可选预览。 |
| 独立 xAI Grok CLI | 与 T3 公开驱动表无直接对应，不借用 Cursor/Grok Build 的检测。 | 保持独立，不用近名重定义认证或模型选择。 |
