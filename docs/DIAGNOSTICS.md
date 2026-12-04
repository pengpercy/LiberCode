# LiberCode 本机诊断日志

含此功能的桌面构建会尝试在每次启动时创建本机日志。下载新版并不等于已经替换正在运行的应用，旧版也无法补录此前未记录的退出。

- 应用能打开时，在「设置 → 诊断 → 正在运行的桌面版本」查看当前进程的版本。它与启动日志中的 `app.version-…` 对应，不代表本机某个下载包或另一个应用副本的版本。
- macOS 应用无法打开时，在 Finder 找到平时启动的 **LiberCode.app**，按 **⌘I** 查看「显示简介」中的版本。如果磁盘上有多个副本，先确认要打开的是哪一个，再对照日志或更新包的版本。Linux 云端的无头检查不能确认这台 Mac 的实际安装结果。

| 平台 | 目录 |
|---|---|
| macOS | `~/Library/Logs/LiberCode/` |
| Windows | `%LOCALAPPDATA%\LiberCode\logs\` |
| Linux | `~/.libercode/logs/` |

应用打开时，可在「设置 → 诊断 → 本机诊断日志」查看或复制实际目录。若应用无法打开，在 macOS 的 Finder 按 **⌘⇧G**，粘贴上述目录。复现后记下本地时间，打开相应时间的 `libercode-*.log`；若存在同一名字的 `.older.log`，一起保留。日志不会上传。分享前仍建议检查涉及本机的软件版本、系统路径上下文或错误时点是否方便公开。

- 日志记录版本、架构、单实例检查、启动阶段、数据库打开、工作区恢复、窗口打开/关闭、后台工作树初始化、退出状态、托管异常类型与可用方法栈。二次启动被正常拦截时有独立记录。
- 不写入异常自由文本、项目/个人文件路径、SQL 内容、令牌、提示词、对话或附件。没有使用远端遥测。日志限大小并轮换，日志目录不可写也不阻止启动。
- 正常生命周期通常会记录 `desktop.exit.requested`、`desktop.cleanup.complete` 和 `desktop.returned`。最后记录只是已走到的阶段，不证明它导致退出。系统强杀、原生库崩溃或沙箱限制时，托管清理和异常记录可能无法运行，应将最后一条记录的时间和 macOS 系统报告对照。

下次获取到主实例锁时，应用会在新日志记下上一次运行的证据：`normal-exit`（桌面主循环正常返回）、`failure-recorded`（已有异常或非零退出状态）、`closure-not-recorded`（有启动记录而未见关闭证据）或 `unclassified`（无法可靠判断）。缺少关闭证据不等同于崩溃；也可能只是日志未写完或进程被系统结束。 在 Mac 上可先保留这次及前一次运行的本机日志，再到「控制台」查看相近时间、对应进程 ID 的报告（若有）；仅凭最后一行或没有报告，不能判断根因。若日志目录尚未生成、不可写或版本不带此功能，不要据此推断正常或崩溃。

若最近一次运行只留下轮换后的 `.older.log`，但缺少同名主日志 `.log`，下次会记为 `unclassified`。这可能只是轮换中断；不能用旧分段里的返回记录或前一次正常退出替它下结论。保留已有分段，不必自行补一个空主日志。

## 按 PID 对照 Git 进程与系统退出记录

桌面日志记录应用直接启动的本机 Git 子进程。例如：
`git.child.worktree-list.started … value=12345` 与
`git.child.worktree-list.exit-0 … value=12345` 中的 `value` 是同一子进程的 PID，
`exit-0` 是退出码。启动失败没有子进程 PID；取消与其他失败会单独记录。
操作只显示固定分类，不写入命令全文、目录、仓库 URL、环境变量、凭据或进程输出。
SSH 远端、Git 自己派生的辅助进程以及其他程序启动的 Git 不属于此记录范围。
系统日志中的 PID 和时间应一起核对；同一 PID 在不同时间可能被复用。

### macOS 上的 Codex App Server 与信号诊断

LiberCode 将本机 Codex App Server（含启动时的账号与模型探测）在运行前放到独立的 POSIX 会话和进程组。其普通子进程继承这个组；发给该组的 `SIGHUP` 不会波及桌面进程。该隔离适用于本机 Codex。由 macOS 启动器打开的桌面进程也会处理直接收到的 `SIGHUP`，继续运行并写入 `desktop.signal.sighup`。此事件不含信号发送者的 PID。

`codex.app-server.launcher.started` 的 `value` 是子进程 PID；`codex.app-server.session-isolated` 的同一个值也是新进程组 ID。若隔离无法建立，则不会执行 Codex，日志记录失败和 errno，不记录命令参数、远端地址或环境变量。Codex 派生的 Git 不会出现在 `git.child.*`（它只记录 LiberCode 直接启动的 Git）。若仍有闪退，可用系统记录的时间与 PID 对照这些日志；仅凭同时间出现的 Git 进程不能认定信号来源。

### 本地 Codex 的代理环境

本机 Codex App Server（包括登录、模型探测和对话）启动前，会读取实际 `CODEX_HOME/.env`；未指定目录时使用用户目录下的 `.codex/.env`。LiberCode 只将 `HTTP_PROXY`、`HTTPS_PROXY`、`ALL_PROXY`、`NO_PROXY` 及其小写形式的字面值显式传给 Codex 子进程；同名配置覆盖继承值，没有配置的变量照常继承。这与 [T3 的子进程环境合并方式](https://github.com/pingdotgg/t3code/blob/f3e5eaed8c8c7bee90bbb2bfc48721d0c050cda4/packages/provider-core/src/server/instanceEnvironment.ts) 一致，LiberCode 的配置来源仍是实际的 Codex 目录。

不会执行 `.env` 里的命令、读取项目目录的 `.env`、把代理值写进日志，或把本机代理转发给远程 SSH。需要变量展开等完整 dotenv 语义时，仍由 Codex 自己处理。此变更不强制使用 HTTP，也不改变 Codex 的传输回退策略。

### 提供方实例的本机代理

在「设置 → 提供方 → 实例 → 高级」可以分别设定 `HTTP_PROXY`、`HTTPS_PROXY`、`ALL_PROXY` 和 `NO_PROXY`。这些值只用于选中的本机提供方：传给它的子进程，也适用于 Cursor SDK 的账号/模型查询及显式配置的外部 OpenCode HTTP 服务器。留空不覆盖继承环境。Windows 环境名不区分大小写；POSIX 上显式代理同时设置大小写两种拼写，避免不同客户端选择不同变量。可填写 HTTP、HTTPS 或 SOCKS 代理端点；含用户名、密码、路径或查询参数的地址不能保存。需要带密码的代理时，用你自己的进程环境或 CLI 原生配置，不要填进实例设置。

| 路径 | 启动环境与仍需验证的范围 |
| --- | --- |
| Codex | 实例代理传给 App Server；当前 Codex home 的原生 `.env` 保持原有优先级。 |
| Claude Code | 探测、启动、对话和从应用打开的登录终端不再继承宿主 Claude 会话、IPC 或 Electron 模式变量，不更改 `HOME`。显式配置目录转换为绝对路径；本机技能发现也认继承的 `CLAUDE_CONFIG_DIR`。继承的 `ANTHROPIC_BASE_URL` 不再被误当作默认网关。Claude 自己处理 `settings.json`；完整自定义网关识别尚不等同 T3。 |
| Cursor SDK / CLI | CLI 与 SDK 子进程使用实例代理；Cursor SDK 核验账号和目录时也按实例代理及 NO_PROXY 发起 HTTP 请求。控制面仅访问固定的 Cursor HTTPS 地址，不跟随重定向。 |
| Antigravity、Kiro、Pi、FX、Muse、ACP Registry、OpenCode CLI | 共用本机启动规则；各 CLI 对代理协议与自身配置的支持仍由提供方决定。 |
| Grok（独立 xAI CLI） | 同样支持本机覆盖；它不是上游 Cursor SDK 的 Grok Build，不据此认定协议对齐。 |
| 外部 OpenCode HTTP 地址 | 启动探测、模型目录和对话共用同一实例代理策略；只作用于所配置的来源地址，仍不跟随重定向。 |
| SSH、应用内安装及更新请求 | 不使用这些实例代理字段；SSH 保持远端自己的配置，安装和更新保留原应用网络策略。 |

对照基线：[T3 内建提供方](https://github.com/pingdotgg/t3code/blob/f3e5eaed8c8c7bee90bbb2bfc48721d0c050cda4/apps/server/src/provider/builtInDrivers.ts)、[T3 实例环境](https://github.com/pingdotgg/t3code/blob/f3e5eaed8c8c7bee90bbb2bfc48721d0c050cda4/packages/provider-core/src/server/instanceEnvironment.ts)、[T3 Claude 启动规则](https://github.com/pingdotgg/t3code/blob/f3e5eaed8c8c7bee90bbb2bfc48721d0c050cda4/apps/server/src/provider/Drivers/ClaudeHome.ts)。LiberCode 此处只对齐代理和 Claude 会话隔离，没有接入 T3 的通用实例环境变量或托管策略。

### 智能体启动探测失败

本机探测找不到可执行文件、达到探测期限或输出超限时，分别记录 provider.probe.executable-missing、provider.probe.timeout、provider.probe.output-limit。主动取消不记作超时；日志不记录命令参数、环境值、凭据或子进程输出。ACP 明确返回不支持的协议版本时，设置页会标为不兼容，不当成未登录。
