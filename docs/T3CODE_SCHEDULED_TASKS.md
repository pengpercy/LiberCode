# 定时任务设置对齐

参考 T3 Code [设置页面](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/web/src/components/settings/ScheduledTasksSettings.tsx)（列表、编辑器、目标和动作）、[任务契约](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/packages/contracts/src/scheduledTask.ts)与[调度实现](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/server/src/scheduledTasks/ScheduledTaskService.ts)。旧 LiberCode 页面只是三条全局默认设置，不是可管理或可运行的任务列表；已有本地 SQLite 计算与认领没有接到桌面。

| T3 功能 | LiberCode 当前实现 |
| --- | --- |
| 任务列表、项目筛选、空态、读取失败、启停 | 本地工作区 SQLite；真实启停、下次运行、上次状态和会话链接。 |
| 新建、编辑、删除 | 「新建任务」立即打开设置内独立弹层，不等任务库刷新；表单独立滚动，底部操作始终可见。 项目、模型、提示词和会话目标随任务保存。编辑、启停和确认删除时比对当前定义，不把旧表单或旧按钮覆盖到新配置；删除任务保留会话。新任务默认暂停。 |
| At a time、Once、Every interval | 明确的本机调度时区、星期选择、一次性本地日期和时间、不短于一分钟的间隔，落盘后按实际调度计算显示下次。星期时刻沿用夏令时处理。 |
| Destination、Workspace、Model | 支持本机、已配置 SSH 设备；新会话可用项目检出、指定该仓库的已登记检出或新建工作树。已有会话保持原工作区和模型，已有运行或排队消息时不插队。不替换断开的主机、项目或模型，不静默回退本机。 |
| Run now、到期执行和结果 | 立即运行是一项显式动作，不提前消费未来时段；应用开启时检查到期任务，使用已有原子认领，过时定义不派发。通过同一对话运行链路，权限上限为需审批，无假完成；崩溃后仍留“结果未确认”而不重放已认领的时段。 |
| 退出后定时运行 | 未单独授权的任务退出后不调度。已安装的 macOS 应用可由用户启用后台助手，并逐项授权本机 Codex 的新会话项目任务。前台未完成的请求不重放；没有用户审批界面时不批准操作。 |
| Webhook 和投递日志 | 已接本机回环，默认关闭，应用关闭后不接收。签名、过滤、去重和脱敏历史均独立于时钟排程。不支持公开回调、T3 Cloud 中继或将请求正文插入提示词；已登记 SSH 也不等于集中托管。 |

数据库与主资料库同目录，另存本机任务。既往未配置实际运行目标的定义不会自动派发。标签相同的本机和 SSH 目标也必须按持久身份严格匹配。定时创建工作树不执行项目自定义设置或初始化脚本。调度时区首次初始化后记录，避免系统时区改动静默改写旧计划。

验证入口：`bash build/scripts/test-chat-controls.sh --only scheduled-settings`；该夹具打开实际设置页面，用临时 SQLite 验证无效表单、新建暂停、筛选、启用、立即运行的调用、上次会话和确认删除，提供方用测试替身，不联网及不提交真实提示词。Core 排程测试涵盖星期、到期去重、重开和运行记录不被旧编辑覆盖。

合并最新 main 的 macOS 无头测试兼容改动后，云端 Release 构建零警告，真实设置窗口深浅主题均通过；39 项定时任务专项通过，核心回归 1,701 项通过、5 项跳过，另 1 项命名管道测试因云沙箱未纳入。Mac 原生窗口外观与已登录智能体的定时执行仍须真机验收。

后续实现与验证状态见 [三组五线执行记录](T3CODE_SCHEDULED_ADVANCED_PLAN.md)。
