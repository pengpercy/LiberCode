# 对话：运行中引导与手动排队

固定对照 [T3 Code b0fadf8](https://github.com/pingdotgg/t3code/tree/b0fadf85979e32040a013a607e62492443270fa4)。

- [偏好默认值](https://github.com/pingdotgg/t3code/blob/b0fadf85979e32040a013a607e62492443270fa4/packages/contracts/src/settings.ts#L555-L560)是 steer，不是 queue。LiberCode 的缺省值和聊天设置已对齐，明确保存的「排队」仍有效。运行中右键发送按钮可显式选择「引导」或「排队」；当普通 Enter 即发送时，平台修饰键 + Enter 用于相反的行为。
- 本机通过版本握手的 Codex App Server 在共享或独立进程中都可原生发送 `turn/steer`，作用域固定为原会话、预期正在运行的轮和原配置。只发送一次，验证精确 ACK；审批、输入问题、结束、变更模型/权限等状态不重新解释为自动排队。不接受附件、引用或可能触发命令/技能的内容作为原生纯文本引导。无可用引导时保留草稿；不猜测未确认的结果、不自动补发。
- [T3 时间轴标签](https://github.com/pingdotgg/t3code/blob/b0fadf85979e32040a013a607e62492443270fa4/apps/web/src/components/chat/TimelineUserMessageRow.tsx#L1210-L1227)采用右侧气泡上方独立的小号图标与文字。LiberCode 将已确认的引导作为同一工作轮中的用户气泡，按前后步骤与回复位置插入，不拼入助手 Markdown。收起步骤或重开会话也能看到，旧的纯文本引导历史仍可读。 成功时输入框不再重复提示；被拒或结果未确认时仍保留反馈及草稿。
- [Claude](https://github.com/pingdotgg/t3code/blob/b0fadf85979e32040a013a607e62492443270fa4/apps/server/src/orchestration-v2/Adapters/ClaudeAdapterV2.ts#L15919-L15983)需要长驻 SDK 查询和 UUID 回显；[Antigravity](https://github.com/pingdotgg/t3code/blob/b0fadf85979e32040a013a607e62492443270fa4/apps/server/src/provider/acp/AntigravityAcpSupport.ts#L78-L87)要能力版本和多 prompt 的边界处理。这两条、SSH 与未知版本尚未移植，不以停掉旧轮、新开一轮或排队来冒充引导。

验证：模拟真实 App Server 进程收发确认同一轮、拒绝、迟到/不匹配和结束边界；Avalonia 深浅主题验收原轮顺序、已确认的右侧标签、折叠前后唯一可见、SQLite 重开。仍待真实 Codex 登录和 macOS 实机复测。
