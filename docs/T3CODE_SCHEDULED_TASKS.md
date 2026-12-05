# 定时任务设置对齐

参考 T3 Code [设置页面](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/web/src/components/settings/ScheduledTasksSettings.tsx)（列表、编辑器、目标和动作）、[任务契约](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/packages/contracts/src/scheduledTask.ts)与[调度实现](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/server/src/scheduledTasks/ScheduledTaskService.ts)。旧 LiberCode 页面只是三条全局默认设置，不是可管理或可运行的任务列表；已有本地 SQLite 计算与认领没有接到桌面。

| T3 功能 | LiberCode 当前实现 |
| --- | --- |
| 任务列表、项目筛选、空态、读取失败、启停 | 本地工作区 SQLite；真实启停、下次运行、上次状态和会话链接。 |
| 新建、编辑、删除 | 项目、模型、提示词和会话目标随任务保存。编辑、启停和确认删除时比对当前定义，不把旧表单或旧按钮覆盖到新配置；删除任务保留会话。新任务默认暂停。 |
| At a time、Once、Every interval | 明确的本机调度时区、星期选择、一次性本地日期和时间、不短于一分钟的间隔，落盘后按实际调度计算显示下次。星期时刻沿用夏令时处理。 |
| Destination、Workspace、Model | 仅本机项目检出区。每次新建会话，或明确指定已有本机会话；已有会话不被移到另一个模型，有运行中或排队的消息时不插队。项目、模型、登录状态或目标不再有效时不自行替换。 |
| Run now、到期执行和结果 | 立即运行是一项显式动作，不提前消费未来时段；应用开启时检查到期任务，使用已有原子认领，过时定义不派发。通过同一对话运行链路，权限上限为需审批，无假完成；崩溃后仍留“结果未确认”而不重放已认领的时段。 |
| 多环境、应用退出后后台工作、Webhook 和投递日志 | 未接入。没有公开回调服务、凭据表单、跨设备转发、指定检出或自动新建工作树选项。退出应用后无调度；重新打开时遵守本机去重与已有到期策略，不补跑全部漏掉的间隔。 |

数据库与主资料库同目录，另存本机任务。既往未配置实际运行目标的定义不会自动派发。调度时区首次初始化后记录，避免系统时区改动静默改写旧计划。

验证入口：`bash build/scripts/test-chat-controls.sh --only scheduled-settings`；该夹具打开实际设置页面，用临时 SQLite 验证无效表单、新建暂停、筛选、启用、立即运行的调用、上次会话和确认删除，提供方用测试替身，不联网及不提交真实提示词。Core 排程测试涵盖星期、到期去重、重开和运行记录不被旧编辑覆盖。

合并最新 main 的 macOS 无头测试兼容改动后，云端 Release 构建零警告，真实设置窗口深浅主题均通过；39 项定时任务专项通过，核心回归 1,701 项通过、5 项跳过，另 1 项命名管道测试因云沙箱未纳入。Mac 原生窗口外观与已登录智能体的定时执行仍须真机验收。
