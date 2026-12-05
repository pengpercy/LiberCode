# 定时任务进阶：3 组 × 5 线

关联 [已有本机任务](T3CODE_SCHEDULED_TASKS.md) 与 [总对齐表 E01/E02](T3CODE_PARITY_PLAN.md)。同组独立施工，上一组完成云端集成验收后才启动下一组。每组保留“源码核对 / 离线用例 / Mac 实机”的区别。

| 组 | 线 | 产物和验收 |
| --- | --- | --- |
| 1 远程与工作树 | 1 定义与 SQLite | 精确环境身份和工作区策略、旧数据迁移、定义编辑与到期认领仍校验同一版本；仅更改元数据也使旧操作失效。 |
| 1 | 2 工作区准备 | 当前检出／新工作树／明确已有检出；只走已有 Git 与 SSH 边界，不做默认分支猜测或静默回退，不自动执行项目脚本。 |
| 1 | 3 执行路由 | 绑定已注册的同一项目、SSH 环境、提供方及模型；掉线或替换时不转本机；原审批上限不变。 |
| 1 | 4 设置界面 | 可见环境、项目与模型严格对应；工作树基准和已有检出有独立编辑、保存和冲突提示；已有会话继续用已绑定工作区。 |
| 1 | 5 验收 | 真实设置控件＋合成 SSH/临时 Git，检查远程／本地、过期绑定、工作树和本机回归；不连接真实 SSH。 |
| 2 退出后继续 | 1 后台入口 | 进程入口与桌面入口隔离，不从普通点击静默安装常驻服务。 |
| 2 | 2 单实例与认领 | 明确前台与后台职责，识别持有者，保留 SQLite 到期原子认领和退出边界。 |
| 2 | 3 交接和权限 | 只运行明确允许后台的任务；不能交互时绝不自动批准、索取凭据或放宽权限。 |
| 2 | 4 状态与重启恢复 | 显示实际后台状态和最近运行，保留未知状态，不把中断或未运行误写成成功，不重放已认领时段。 |
| 2 | 5 验收 | 假运行器与独立子进程测试：退出、并行认领、失败、重启；Mac LaunchAgent 另验，不在验证中安装。 |
| 3 Webhook | 1 接收入口 | 显式开启、默认不监听外部地址，限制方法、大小、并发和超时。 |
| 3 | 2 认证和密钥 | 随机令牌、签名校验、可撤销／轮换；密钥不出现在任务表、调试输出和共享信息。 |
| 3 | 3 过滤及去重 | 受限配置匹配允许字段、限制超时事件、持久幂等，杜绝重放或自动拼接执行指令。 |
| 3 | 4 执行与投递历史 | 只把允许字段和经过校验的事件交给普通调度；不绕过审批；记录结果、脱敏和有界保留。 |
| 3 | 5 安全验收 | 临时监听或内存请求验证坏签名、重复、超限、轮换、禁用和成功路径，不开放真实端口。 |

参照 T3 的[设置编辑器](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/web/src/components/settings/ScheduledTasksSettings.tsx)、[任务契约](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/packages/contracts/src/scheduledTask.ts)、[工作树选择](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/packages/client-runtime/src/scheduledTaskWorktree.ts)、[运行服务](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/server/src/scheduledTasks/ScheduledTaskService.ts)和[Webhook 路由](https://github.com/pingdotgg/t3code/blob/82eacef94bbaeb8a6b223e29efa1be3209025984/apps/server/src/scheduledTasks/webhookRoute.ts)。不假装实现 T3 Cloud 中继。

## 执行记录

- 第 1 组：完成。SQLite 元数据与迁移、同主机模型绑定、工作区验证与定时界面已集成；64 项专项、1726 项核心回归及深浅主题通过，另有 5 项跳过和 1 项命名管道因沙箱未纳入。合成 SSH／Git 验收不等于真实主机、账号或 Mac 验收。
- 第 2 组：等待第 1 组集成验证。
- 第 3 组：等待第 2 组集成验证。
