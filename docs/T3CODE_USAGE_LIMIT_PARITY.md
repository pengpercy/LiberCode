# T3 对齐：用量达到限制与到期续跑

参照 T3 Code [3001ddd](https://github.com/pingdotgg/t3code/tree/3001ddd865a1dee345878bf370acd51d81b39278)。截图红框是同一个会话中的三件事：提供方原始额度提示、带当前观看者时区的历史警告、额度恢复后由应用发送的继续消息。它不是 GitHub 头像、PR 检查，也不是模型选择器的额度总览。

## 源码链路

1. **驱动识别结构化失败。** 不用通用文本做跨提供方识别。保留提供方实例和原始运行标识、终止时刻、可信的重置时刻与失败类型；重试消隐提示和终止状态分别处理。显示原始说明与结构化警告是不同职责，原始说明已经作为正文出现时不重复展示。
2. **调度新一轮，不重放旧消息。** [UsageLimitRecoveryWorker.ts:18–79](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/server/src/orchestration-v2/UsageLimitRecoveryWorker.ts#L18-L79)只处理明确由额度造成的终止：不能归档、结算或在等待审批/提问；必须有晚于终止时刻的有效重置时间。以会话、原运行、重置时间及恢复请求作稳定标识，经普通发送通路向原会话发出 `Continue where you left off.`。暂停至重置不等于续跑；取消的记录不能由全局设置重新自动武装。[同文件:82–154](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/server/src/orchestration-v2/UsageLimitRecoveryWorker.ts#L82-L154)先恢复持久状态，利用事件及下个到期时间触发扫描，不对流式增量重新扫描。
3. **历史警告与实时按钮各自投影。** [TimelineWorkEntryRow.tsx:478–528](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/web/src/components/chat/TimelineWorkEntryRow.tsx#L478-L528)用橙色圆叹号和文字附一直可见的时间戳；重置时间本地化并附查看设备的时区，无可信时间时只提示达到限制。[日期格式](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/web/src/timestampFormat.ts#L292-L312)区分当天、明天与更晚的日期。[MessagesTimeline.logic.ts:1093–1109](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/web/src/components/chat/MessagesTimeline.logic.ts#L1093-L1109)仅额度失败时保留执行步骤分组，普通错误逻辑不变。历史警告不随用户在底部点取消而消失。
4. **撰写区控制属于当前运行。** [ChatView.tsx:2923–2943](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/web/src/components/ChatView.tsx#L2923-L2943)把当前运行快照交給 [UsageLimitRecoveryBanner.tsx](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/web/src/components/chat/UsageLimitRecoveryBanner.tsx#L48-L149)，[当前运行上的按钮](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/web/src/components/chat/UsageLimitRecoveryBanner.tsx#L152-L212)分别执行到期/立即续跑、取消续跑、暂停至重置/唤醒。请求未完成时防重复点击；未知时间保留手动重试提示。[设置 → 通用 → 用量限制](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/web/src/components/settings/SettingsPanels.tsx#L2046-L2078)有独立的自动续跑和到期前暂停开关，不能把二者合并成一个默认开启的选项。
5. **消息归属不是比对文案。** [userMessage.ts:108–117](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/packages/client-runtime/src/userMessage.ts#L108-L117)以 `createdBy=agent` 和 `creationSource=server` 判定来源；[TimelineUserMessageRow.tsx:961–973](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/web/src/components/chat/TimelineUserMessageRow.tsx#L961-L973)显示右侧气泡上方的应用归属。普通消息即使文字相同，也不应显示「由 LiberCode 发送」。不要复用 LiberCode 的 `IsAgentWake`：它表示子智能体唤醒，已有独立的历史样式。

## 提供方适配

| 路径 | T3 的证据 | 对齐边界 |
| --- | --- | --- |
| Codex App Server | [错误分类](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/server/src/orchestration-v2/Adapters/CodexAdapterV2.ts#L1402-L1429)、[终止及重置选择](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/server/src/orchestration-v2/Adapters/CodexAdapterV2.ts#L7235-L7343)、[额度快照](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/server/src/provider/codexUsageLimits.ts#L168-L260) | 只读取匹配账号/实例的窗口，多窗口均耗尽则等最晚的一个；不能拿普通账户额度替代共享池或模型专属门槛。旧 CLI 文本只支持明确、可判定的证据。 |
| Claude Code SDK/CLI | [速率事件与错误分类](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/server/src/orchestration-v2/Adapters/ClaudeAdapterV2.ts#L5522-L5688)、[SDK 实时事件](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/server/src/orchestration-v2/Adapters/ClaudeAdapterV2.ts#L12080-L12126)、[终态](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/server/src/orchestration-v2/Adapters/ClaudeAdapterV2.ts#L13620-L13672) | 单有用量或账户状态事件，不等于此轮停下；区分明确的额度拒绝、普通 429/重试、账单/鉴权与过载。只有同一轮可信的重置时间能安排续跑。 |
| ACP Antigravity | [重置解析](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/server/src/provider/acp/AntigravityTurnOutcome.ts#L54-L67)、[结束分类](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/server/src/provider/acp/AntigravityTurnOutcome.ts#L226-L285)、[原文样例](https://github.com/pingdotgg/t3code/blob/3001ddd865a1dee345878bf370acd51d81b39278/apps/server/src/provider/acp/AntigravityTurnOutcome.test.ts#L89-L101) | 对应截图 `Individual quota reached… Resets in …`。优先明确重置时间戳，延时以本轮接收时刻转换；不能把正常正文或工具输出同名文字当作错误。 |
| Cursor、OpenCode、Gemini 及其他 ACP/旧路径 | 按各驱动终止事件检查，不继承 Antigravity 的解释器 | 支持有可信故障与期限的明确能力；缺提供方证据时不猜时间、不自动发消息。审批拒绝、短暂限流及普通失败保留各自语义。 |

## 执行次序：两组，每组五线

每组内部并行，组 1 的契约及解析回归通过后才集成组 2。下表为实施顺序。云端验证与实机边界见下方。

| 线 | 组 1：终止证据与驱动 | 组 2：恢复和交互 |
| --- | --- | --- |
| 1 | 统一失败/重置契约、可缺时限、保存运行与提供方范围 | 到期候选检查、唤醒与使用正常运行入口发送专用续跑消息 |
| 2 | Codex 结构化错误、活动窗口及保守回退 | 存储候选、原会话约束、稳定去重标识、重开恢复以及旧状态失效 |
| 3 | Claude SDK/CLI 分类、拒绝事件及时间来源 | 会话历史 warning 行、真实时区、原有步骤分组及来源标签 |
| 4 | Antigravity ACP 终止+时限、负例，禁止跨驱动共享文案判断 | 当前会话按钮、全局默认关、取消/暂停/唤醒、键盘与焦点 |
| 5 | 其余提供方证据矩阵与不支持边界，建立跨驱动样例 | 云端离线计时/持久化与深浅主题端到端验收，记录 Mac 真机和真实账号待验项 |

验收覆盖：在到期前不发送；到期后同会话同实例最多生成一条应用消息；重启、手动继续、取消、较新一轮、会话归档、流程忙碌、无重置时间和已过期的重置均无错误自动发送；故障前输出不丢失；普通限流/鉴权/拒绝不能误触发。通过云电脑本地构建和回归验证，不改 GitHub Actions，不把离线模拟记为真机验收。

## LiberCode 落地与范围

| 路径 | 显示额度警告 | 自动续跑资格 |
| --- | --- | --- |
| 本机 Codex | 当前轮结构化失败；本账号耗尽窗口的最晚有效时间，或可确认时区的提供方提示。共享池等无可靠时间时只警告。 | 可信时间 + 确认原生 thread ID；使用原实例、模型和工作区。 |
| 本机 Claude | 当前根轮拒绝和终态联合判断；多个阻塞窗取最晚，有未知窗或只有普通 429 则不推断可恢复期限。 | 可信时间 + CLI 在写入消息前确认原生会话；老版本未提前确认则停止并不会另开。 |
| 本机 Antigravity | 管理模式下只看当前原生会话新增的终态证据；保留已流出的提供方英文说明，再加独立警告。 | 支持原会话 resume 握手时同上；拒绝、缺能力或另一会话 ID 不降级成新会话。 |
| Cursor SDK、Mistral Vibe | 仅确认的 SDK / 原生终态额度错误；无可信时间。 | 不自动发。 |
| OpenCode Server、Muse | 仅结构化终态；受支持的明确重置可以显示。 | 目前该传输会新建原生会话，不自动发；已知时间可休眠。 |
| SSH、Kimi、Gemini CLI、通用 ACP 及其他路径 | 若已有可信终态分类则显示；没有适配证据的仍按原错误处理。Kimi 的 T3 私有 wire.jsonl 路径没有照搬。 | 不跨 SSH 或不同账号/模型跟随，不从 stdout、工具文字或通用网络错误猜时间。 |

默认不自动续跑，也不自动休眠。偏好可分别开启；单会话可以覆盖。运行期间和重开应用时检查待处理的失败；关闭应用不启动独立后台服务。只会提交固定的继续提示，不重放原消息、原附件或任何已排队内容来替代续跑。SQLite 在提交前不可重复地领取原失败和重置时刻；连接结果不明确不重发。不会趁机恢复工作树或放宽原来的权限。真实账户无需为测试故意耗尽额度。

macOS 真机未验：使用已经出现的真实额度失败会话，核对本地时区、原始说明和橙色警告，确认等待期间不发消息、取消与重启后状态不变；让配额自然恢复，观察同原会话只有一条右侧应用消息，之后能继续工作。Apple Intel / Apple Silicon 运行表现以真机为准。

### 已运行的云端验收

- Release 编译通过，无警告。专项界面在深浅主题通过：实际操作续跑/取消和暂停/唤醒，等待时不会发送；模拟 provider 原句、时区、横向时间列、可展开步骤及应用署名在 SQLite 重开后仍正确。普通人类消息即使内容相同也没有应用署名。
- Core 可运行项 1861 通过、5 跳过；全量另有 1 项既有 MCP 宿主命名管道用例因云电脑权限被阻断。不是对真实提供方账号或 macOS 的验收。
- 主线 `2fb2acb` 与本分支均能复现既有 `WorkDisclosure` 长会话滚动时找不到可见行头的回归失败；本专项的额度警告与步骤折叠用例单独通过。
