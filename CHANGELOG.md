# Changelog

## 0.1.40

### 中文

- **右侧检查器内置文件编辑与安全保存**：支持在检查器内直接编辑并原子保存本地文本文件，提供防抖自动保存、冲突草稿保留、只读文件保护及恢复写权限后的自动续存；在切换会话、关闭检查器或文件面板、切换标签页、打开其他文件及返回文件树前自动完成草稿刷盘，避免丢失修改或产生误报冲突。
- **Git 差异面板与比较基准增强**：支持搜索并选择本地及远程追踪比较基准、从差异面板直接打开工作区内变更文件、按活动项目复制相对路径，并精确恢复阅读行位置；隐藏差异面板或切换会话时自动取消过期查询。修复空仓库首次提交前暂存变更显示、二进制文件提示、超大未跟踪文件过滤、重命名路径与空行上下文行号，并在提交后自动刷新差异视图。
- **分支管理、工作树与 GitLab 集成改进**：改进本地分支精确搜索、打开选择器自动刷新、拉取与分支切换互斥及失败诊断提示，切换分支时避免误恢复同名文件；完善受管工作树按仓库目录分组、自定义分支名冲突校验、缺失基准提前拦截、取消保护以及多仓库共享检出目录保护；GitLab 面板遵循 `Retry-After` 限流提示，标记来自 fork 的合并请求并保留精确本地 Issue 引用。
- **搜索、命令面板与会话历史优化**：命令面板支持跨会话标题、项目与分支联合搜索，支持连写相邻词匹配与分段高亮；持久化搜索索引支持助手渲染后的链接文本、与附件卡片共享展示索引、排除隐藏输入/未完成回复与损坏记录，并将仅由无人值守唤醒产生的输出排在同等相关会话之后。恢复已有分叉的继承历史标识，并将继承历史排除在“编辑并分叉”目标之外；优化已发图片去重展示、输入框边界翻页移交时间线，以及侧栏键盘菜单定位与空格激活。
- **内置终端与 Linux 桌面集成**：保持内置终端中剪贴板粘贴与击键顺序（同时保证 `Ctrl+C` 随时可中断），修复 Linux 下 `Ctrl+Space` 与 `Ctrl+@` 发送 NUL 字节，隔离继承的终端复用器会话并按所属会话复用默认终端；Linux 支持在文件管理器中定位文件、在新窗口打开 VS Code 工作区、按行号列号打开文件引用，并剥离 AppImage 运行时与 Electron Node 环境变量。
- **应用更新下载可靠性提升**：更新下载改用 60 秒无进度空闲超时（不误杀慢速但持续推进的传输），支持断点续传、有限重试、满页预发布后继续查找正式版、在过期发布源下保留已校验的新版本地包、阻止下载期间并发替换版本，以及后台轮询失败时自动重试一次。
- **MCP 编排工具与 Codex / 能力目录增强**：`t3_thread_read` 与 `t3_thread_list` 支持 30 KB 整页字节预算、按需读取历史窗口、`beforePosition` 向前翻页与双排他边界、保护 Unicode 代理对、隐藏未预期的内部异常详情并遵循延后/活跃状态；只读能力目录支持忽略重音组合的模型名匹配、按提供方限制返回数量并暴露精确推理选项 ID。改进 Codex 断线回收提示、原生压缩路由与进度展示、热进程隔离复用及 Hook 停止说明。
- **启动性能与本地预览稳定性**：桌面数据库已就绪且校验一致时跳过启动写初始化以加速启动；本地预览忽略过期的子进程时间戳。

### English

- **In-place inspector text editing and guarded saves**: Edit and atomically save local text files directly in the inspector with debounced autosave, conflicted draft retention, read-only file protection, and automatic retry when write access returns. Pending edits flush cleanly before switching conversations, closing the inspector or Files pane, changing inspector tabs, opening another file, or returning to the file tree.
- **Git diff panel and comparison base improvements**: Search and select local and remote-tracking comparison bases, open in-workspace changed files from the Diff panel, copy project-relative diff paths, and restore the exact diff reading line. Cancel stale diff and comparison ref queries when the panel is hidden or the conversation changes. Fix staged changes before the first commit, binary file handling, oversized untracked file filtering, renamed paths, blank-line context, and post-commit diff refreshes.
- **Branch management, worktrees, and GitLab integration**: Improve exact local branch search, picker refresh on open, mutual exclusion between branch switch and pull, actionable pull failure diagnostics, and branch-only checkout without restoring same-named files. Group managed worktrees under their repository directory, validate custom branch names and missing bases early, honor cancellation, and protect shared active checkouts. Honor GitLab `Retry-After` headers, mark merge requests from forks, and keep local issue references exact.
- **Search, command palette, and conversation history**: Search conversation palette entries across title, project, and branch with adjacent-word matching and segmented highlights. Index rendered assistant link labels, share displayed attachment indices with sidebar search, exclude hidden inputs, unfinished replies, and malformed records, and rank unattended wake-only output below equally relevant conversations. Restore inherited history identity for existing forks, keep inherited history out of edit-to-fork targets, deduplicate sent image display without mutating receipts, hand composer page keys to the timeline at boundaries, and anchor keyboard thread menus with Space activation.
- **Integrated terminal and Linux desktop integration**: Preserve clipboard paste and keystroke ordering in the native terminal (while letting `Ctrl+C` interrupt immediately), send NUL bytes for `Ctrl+Space` and `Ctrl+@` on Linux, isolate standalone terminals from inherited multiplexer sessions, and scope default terminal reuse to the owning conversation. Reveal files in Linux file managers, open Linux VS Code workspaces in a new window, jump to inspector citations by line and column, and keep AppImage and Electron Node variables out of child launches.
- **More reliable application updates**: Enforce a 60-second idle timeout instead of a hard total download cap so slow active transfers finish cleanly, resume verified downloads after midstream stalls with bounded retries, find stable releases behind full prerelease pages, preserve intact newer local packages across stale feeds, prevent concurrent release downloads, and retry a failed background poll once.
- **MCP orchestration tools and Codex / catalog improvements**: Add 30 KB response byte budgeting, bounded history reads, `beforePosition` backward paging, dual exclusive cursors, Unicode surrogate-pair protection, private unexpected handler errors, and snooze/live-activity filtering for MCP thread tools. Match configured model names regardless of accent composition, bound per-provider model search results with omitted counts, and expose exact reasoning option IDs. Improve Codex disconnected stream recovery, native compaction routing and activity display, warm process preservation, and owning-turn hook stop explanations.
- **Faster desktop startup and local preview stability**: Skip write initialization when the desktop SQLite database is already initialized and verified, and ignore stale child process stamps in local preview ownership.

## 0.1.39

### 中文

- **优化会话切换速度与交互手感**：点击侧栏会话时仅增量更新受影响的行，并将时间线容器重置延后至切换反馈上屏后执行，点击响应显著加快；修复切换时选中高亮滑动动画丢失或卡顿的问题，连续快速切换时从当前位置平滑接续。
- **新增全可视区聊天骨架屏**：切换会话期间在聊天区展示覆盖整个可视区域的多组差异化骨架占位（包含提问气泡、工作摘要、多行正文及代码块卡片）并附带轻量呼吸动效（遵循系统减少动态效果设置），正文就绪后短暂淡入；打开新会话直接定位到最新消息，返回之前阅读到一半的会话仍恢复原阅读位置。
- **优化 Markdown 渲染与本地图片缓存**：为 Markdown 中的本地图片预览增加基于路径、修改时间与文件大小的 LRU 缓存，避免切回会话时重复从磁盘解码缩放图片；修复虚拟化复用容器时误重渲旧会话正文的问题，跳过不可见与未变化内容的冗余渲染。
- **精简左侧会话列表鼠标反馈**：去掉普通会话、已收尾会话与搜索结果行在鼠标悬停和按下时的背景与标题高亮，保留点击选中与键盘导航的清晰状态提示。
- **修复 Linux AppImage 终端环境与 MCP 文本分页**：在 Linux AppImage 下启动内置终端时自动剥离继承自 AppImage 挂载目录的环境变量，避免遮蔽系统命令和库；修复 MCP 线程文本分页读取可能拆断表情符号等 Unicode 代理对的问题，并补充 `textTruncated` 字段。
- **改进发布构建缓存与测试覆盖**：为 Windows、macOS 与 Linux 安装包加入按平台输入哈希区分的 CI 缓存，拆分 Windows 打包工作流以减少重复构建；同步合并 T3 对齐分支，补充 ACP、Codex 提问、工作树发布与线程通信等回归测试。

### English

- **Faster conversation switching and smoother sidebar motion**: Sidebar clicks now update only the affected rows and defer timeline container teardown until after the selection feedback paints, making clicks feel much snappier. Restore smooth selection-highlight sliding that continues cleanly from its current position during rapid switching.
- **Full-viewport chat skeleton screen**: Show a multi-group, viewport-filling conversation skeleton (user bubbles, work summary bars, varied prose lines, and a code card placeholder) with a subtle breathing pulse (respecting reduced-motion preferences) while switching conversations, followed by a brief fade-in when the transcript is ready. Opening a conversation lands directly on the latest turn while returning to an earlier scroll position restores the exact reading anchor.
- **Markdown rendering and local image caching**: Add an LRU preview cache keyed by path, modification time, and file size for local Markdown images so revisiting conversations avoids re-decoding images on the UI thread. Prevent virtualized container recycling from re-rendering the outgoing turn's Markdown and skip redundant renders for hidden or unchanged content.
- **Cleaner sidebar row hover and press styling**: Remove background and title highlight changes on mouse hover and press for regular, settled, and search-result conversation rows while keeping selection and keyboard navigation indicators intact.
- **Linux AppImage terminal isolation and MCP pagination fix**: Strip inherited AppImage mount environment variables when launching the integrated terminal on Linux so system tools and libraries are not shadowed. Preserve UTF-16 surrogate pairs (such as emoji) across MCP thread text pagination and include explicit `textTruncated` metadata.
- **CI installer caching and parity test coverage**: Cache Windows, macOS, and Linux release installers by per-platform build input hash and split Windows packaging into a dedicated workflow while keeping version verification on every run. Merge the T3 parity branch with expanded regression coverage for ACP, Codex questions, worktree evidence, and thread communication.

## 0.1.38

### 中文

- 修复安装 0.1.37 后「关于」仍显示 0.1.36、应用反复提示更新的问题。应用程序集和发布包统一使用仓库根目录的 `VERSION`，发布流水线会校验安装包中的版本。
- macOS 上如果 0.1.37 无法在应用内安装此更新，请先退出 LiberCode，从此发布下载对应架构的 0.1.38 DMG，将其中的 `LiberCode.app` 拖到原安装目录并选择替换，再重新打开应用。
- 修复切换会话时侧栏选中背景闪动，改进可见会话的范围选择和时间线定位。修复流式回复时的自动滚动，改进会话内查找的匹配高亮和结果提示。
- Markdown 表格可复制为适合粘贴到聊天里的等宽文本，中文、日文和表情字符按显示宽度对齐。改进代码块复制、Markdown 文件链接和中日文转录的空格处理。
- 排队消息的编辑失效时，可将内容恢复为本地草稿。改进输入框对引号、文件引用和技能补全的处理，并避免会话切换时把草稿恢复到其他会话。
- 差异和拉取请求面板会保留阅读位置，差异文件的展开状态按会话、工作目录和比较基准记录。修复差异中的行号偏移、过期的 Git 刷新结果和文件搜索结果，并按自然顺序显示文件名。
- 终端支持双击选词、三击选行和 `Ctrl` 加方向键，改进终端与输入框之间的焦点切换，防止切换终端时粘贴到其他会话。
- 改进模型别名查找、推理等级和提供方状态提示。OpenCode 2.x 服务器会显示明确的模型目录兼容提示。改进 Claude API 错误提示、Pi 工具执行结果以及 Antigravity 命令失败的显示。
- 设置搜索可以查找已配置的快捷键，移除提供方实例前需要确认。重新导入时可补齐符合条件的已有会话历史，并改进间隔定时任务和应用更新说明的展示。

### English

- Fix the About screen showing 0.1.36 and repeated update prompts after installing 0.1.37. The application assembly and release packages now use the repository's root `VERSION` file, and the release workflow checks the packaged version.
- If the in-app update from 0.1.37 cannot install on macOS, quit LiberCode, download the 0.1.38 DMG for your Mac from this release, replace `LiberCode.app` in its current installation folder, then reopen it.
- Eliminate the sidebar highlight flash when switching conversations. Improve range selection among visible conversations, timeline navigation, streaming scroll follow, and in-conversation search highlights and feedback.
- Copy Markdown tables as aligned monospace text for chat, with display widths accounted for in Chinese, Japanese, and emoji. Improve code block copying, Markdown file links, and spacing in Chinese and Japanese transcripts.
- Recover expired queued edits as local drafts. Improve handling of quoted text, file references, and skill suggestions in the composer, and keep draft recovery scoped to the original conversation.
- Retain reading positions in diff and pull request panels and remember which diff files are expanded per conversation, working directory, and comparison ref. Fix diff line offsets and stale Git and file-search results, and sort file names naturally.
- Double-click to select a word and triple-click to select a line in the terminal. Improve `Ctrl`+arrow handling and focus switching between the terminal and composer, and keep pending pastes scoped to their original terminal session.
- Improve model alias lookup, reasoning levels, and provider status messages. Show a catalog compatibility message for OpenCode 2.x servers. Improve how Claude API errors, Pi tool results, and failed Antigravity commands are displayed.
- Find configured shortcuts through Settings search and confirm before removing a provider instance. Refresh eligible imported conversation histories, and improve how interval schedules and app update notes are displayed.

## 0.1.36

### 中文

- 改进对话、输入框和侧栏：优化 Markdown 表格与公式、文件引用、会话搜索、快捷键和排队消息编辑。
- 扩展本地文件预览与终端支持，改进 Git 变更分组、暂存、工作树管理及 PR 查看。
- 改进智能体会话续接、原生引导和用量展示，并更新定时任务、应用更新及本地数据恢复。

### English

- Refine chat, composer, and sidebar behavior, including Markdown tables and math, file references, conversation search, shortcuts, and queued message editing.
- Expand local file previews and terminal support, and improve Git change grouping, staging, worktree management, and PR viewing.
- Improve native session continuation, steering, and usage display, along with scheduled tasks, app updates, and local data recovery.

## 0.1.35

### 中文

- 修复 Pi 模型列表无法加载的问题。自动搜索会跳过失效的可执行文件链接，继续查找可用的 Pi。
- 当 Pi 的 `--agent-dir` 指向文件时，设置页会提示应填写配置目录。Pi 登录和凭据检查也会使用指定的配置目录。

### English

- Fix Pi model discovery when a broken executable symlink appears before a working Pi installation in the search path.
- Explain that Pi's `--agent-dir` expects a configuration directory when it points to a file. Pi login and credential checks also use the selected configuration directory.

## 0.1.34

### 中文

- 提供方启动探测按 T3 Code 拆分：Claude、Codex、Cursor SDK、Kiro、Muse、OpenCode、FX 与 ACP 注册表各自独立探测，按工具真实能力判断可用性并生成模型目录。
- Pi CLI 提供商启动探测对齐 T3 Code，错误提示与安装引导文案同步更新。
- 将 Antigravity 健康检查与模型发现分离：健康状态不再阻塞模型列表，设置页分别显示就绪与目录状态。
- 新增 [`docs/PROVIDER_STARTUP_PARITY.md`](https://github.com/pengpercy/LiberCode/blob/v0.1.35/docs/PROVIDER_STARTUP_PARITY.md) 记录与 T3 的对照验收结果及剩余差异。

### English

- Split provider startup detection the way T3 Code does: Claude, Codex, Cursor SDK, Kiro, Muse, OpenCode, FX, and the ACP registry are detected independently, deciding availability and model catalogs from each tool's real capabilities.
- Align Pi CLI provider startup detection with T3 Code, including updated error and install guidance copy.
- Separate Antigravity health checks from model discovery so health no longer blocks the model list; settings show readiness and catalog state separately.
- Add [`docs/PROVIDER_STARTUP_PARITY.md`](https://github.com/pengpercy/LiberCode/blob/v0.1.35/docs/PROVIDER_STARTUP_PARITY.md) recording the T3 parity review and remaining differences.

## 0.1.33

### 中文

- 对话中的代码块改为原生渲染：语法高亮、行号以及自动换行开关，并可一键复制代码。
- 消息时间线、侧栏与右侧面板等所有对话界面统一使用同一套代码块渲染，样式与交互保持一致。
- 加深并加宽右键菜单的行高亮范围，长菜单项也整行高亮。
- 主窗口、设置与图片预览窗口启动时居中，并记住上次的窗口尺寸。
- 聊天中的链接悬停时显示下划线，便于辨认可点击内容。

### English

- Render chat code blocks natively with syntax highlighting, line numbers, a line-wrapping switch, and one-click copy.
- Use the same code block renderer across the message timeline, sidebar, and right panel so styling and behavior stay consistent.
- Widen context menu row highlights so long menu items highlight across the full row.
- Center the main, settings, and image preview windows on startup and remember their last sizes.
- Underline chat links on hover so clickable text is easy to spot.

## 0.1.32

### 中文

- 在账号、工作目录、模型及权限不变时，Codex 续聊可复用已加载的原生线程，避免每轮重新加载。工具授权仍按轮次授予和撤销。
- 柔化对话正文配色，不改变界面文字配色。

### English

- Reuse loaded native Codex threads across turns when the account, workspace, model, and permissions are unchanged. Tool authorization remains scoped to each turn.
- Soften conversation prose colors without changing interface text colors.

## 0.1.31

### 中文

- 继续对话时优先恢复已验证的原生会话。失败、中断或取消后可保留已确认的会话身份，避免重复发送原会话已包含的历史。
- 根据提供方实际报告的阶段显示启动或恢复状态，移除输入框中重复的引导成功提示。

### English

- Resume verified native sessions on follow-up turns. Retain confirmed session identities after failures, interruptions, or cancellations to avoid replaying history already in the session.
- Show startup and resume states based on provider events. Remove the duplicate steering confirmation from the composer.

## 0.1.30

### 中文

- 时间线新增提供方重试提示：Codex 原生轮次重试时显示尝试次数（如 3/5）、错误简述和开始时间，原生轮次结束才给出恢复或失败结论。重开会话仍可见，不会主动重试或重发提示词。
- 用量限制提示保持原有样式，与重试提示分开显示。

### English

- Show provider retry progress in the timeline: attempt counts (e.g. 3/5), a short error summary, and when it started, resolved to recovered or failed only when the native turn ends. The progress survives reopening the conversation; the app never retries on its own or resends the prompt.
- Usage-limit notices keep their existing style and stay separate from retry notices.

## 0.1.29

### 中文

- 回复进行中默认尝试引导当前轮次，仍可手动选择排队。兼容的本机 Codex 会话在未启用进程复用时也支持引导，已确认的引导消息会在时间线中单独标记。
- 调整侧栏会话标题配色，让不同会话状态更容易区分。
- 运行中显示命令名称。中断和上下文交接在时间线中独立提示，侧栏会提醒严重的主机资源压力。
- 更新主窗口的正文、辅助文字、链接和状态配色。

### English

- Follow-up messages default to steering the active turn, with an option to queue instead. Compatible local Codex sessions support steering without process reuse, and confirmed steering messages are marked in the timeline.
- Adjust sidebar conversation title colors to make conversation states easier to distinguish.
- Show the command name while it runs. Display interruptions and context handoffs as separate timeline entries, and alert users to severe host resource pressure in the sidebar.
- Update main-window colors for text, secondary information, links, and status indicators.

## 0.1.28

### 中文

- 对齐 T3 Code 用量限制与配额恢复机制：支持 Antigravity、Claude、Codex、Cursor、OpenCode 与 ACP 提供方的配额超限识别、重置时间提示、SQLite 持久化恢复策略，并在时间线与输入框增加限额恢复引导条与设置项。

### English

- Align usage-limit detection and recovery with T3 Code across Antigravity, Claude, Codex, Cursor, OpenCode, and ACP providers, including reset-time parsing, SQLite-backed recovery state, timeline/composer recovery banners, and recovery settings.

## 0.1.27

### 中文

- 底部终端抽屉去掉冗余标题栏，与右侧终端复用同一套无框交互式 PTY 画布与右上角 4 按钮悬浮胶囊，并修复底部终端分隔线 `10px` 跨线拖拽调整高度与悬停高亮细线。
- PR 详情页全面对齐 T3 Code：修复 `摘要 / 动态 / 代码` 分段选项卡垂直居中与激活态胶囊，补齐 `审查者` 与 `标签` 元数据栏，新增可折叠 `描述`、`检查`、`评论（N）` 区块（含 `筛选`、`最新在前 / 最早在前` 排序与空态提示）并接通 `动态` / `代码` 子页签。
- 「已关联项」与 PR 列表/详情接入真实 GitHub 作者头像异步拉取与缓存（兼容本机代理并支持 `curl` 兜底与离线首字母回退）。

### English

- Remove the redundant header bar from the bottom terminal drawer so it shares the same frameless interactive PTY canvas and 4-action floating pill as the right-panel terminal, and fix the `10px` bottom terminal resize handle with hover highlight line.
- Align the PR detail page with T3 Code: vertically center the `Summary / Activity / Code` segmented tabs with active pill styling, add `Reviewers` and `Labels` metadata rows, add collapsible `Description`, `Checks`, and `Comments (N)` sections with `Filter`, `Newest first / Oldest first` sorting, and empty states, and wire the `Activity` and `Code` sub-tabs.
- Load and cache real GitHub author avatars across Linked Items, PR list, and PR detail views with proxy-aware `HttpClient` + `curl` fallback and offline initial badges.

## 0.1.26

### 中文

- 右侧检查器全面对齐 T3 Code：合并顶部标签栏与 `+` 面板菜单、悬停切换左侧关闭按钮，新增毫秒级懒加载文件树（含右键菜单与三态高亮）、原生交互式 PTY + VT100 彩色终端（支持 Tab 补全、分屏与去空白首行）、可折叠文件差异视图、PR 列表/详情与已关联项、以及带常驻输入框与「添加到对话」的侧聊面板。
- 「会话详情」面板全面升级：实时读取 Git 当前分支与本地分支切换、最近 PR 展开与跳转、提交并推送/拉取、实时改动行数统计，以及直接用 VS Code / Rider / Finder 打开工作区。
- 聊天消息与输入体验打磨：对齐链接色与按文件/网页类型显示前导图标、行内代码圆角居中胶囊、无卡顿 GPU 折叠展开动画、更新卡片 Markdown 渲染，以及输入框 `64×64` 圆角图片缩略图与内置右上角深色关闭按钮。
- 跨平台与稳定性修复：修复 Windows 11 标题栏重复文字与多余按钮并补齐 Linux X11 `WmClass`、全局平化 Fluent2 悬停底边立体描边、修复全局右键菜单阴影与定位偏移，并修复切换图片预览与缩放终端时的闪退问题。

### English

- Overhaul the right-hand inspector to match T3 Code: unified top tab strip with hover-to-close pills and `+` panel launcher, instant lazy-loaded file tree with context menu and three-state row highlights, native interactive PTY + VT100 color terminal (Tab completion, split panes, clean prompt), collapsible per-file Diff viewer, rich PR & Linked views, and Side Chat with persistent composer and Add-to-Conversation.
- Upgrade the Thread Details panel with live Git branch switching, expandable recent PRs, Commit & Push / Pull actions, live diff line counters, and direct open-in-editor / Finder launch.
- Polish chat and composer UX: T3-aligned link color with type-specific leading icons, vertically centered rounded inline code pills, GPU-only smooth work-disclosure animations, Markdown changelog rendering in update cards, and `64×64` rounded image attachment thumbnails with inner top-right close pills.
- Cross-platform and stability fixes: clean up Windows 11 titlebar text and caption buttons, set Linux X11 `WmClass`, flatten Fluent2 hover bevel borders globally, restore crisp context menu shadows and cursor alignment, and fix image preview disposal and terminal resize crashes.

## 0.1.25

### 中文

- 聊天消息支持直接渲染 Markdown 本机图片与本地图片链接，统一全应用暗黑模式图片预览窗口，支持触摸板双指捏合缩放、滚轮缩放、旋转、抓手平移以及右键复制路径、保存图片和复制图片。
- 修复折叠或展开 AI 执行步骤时可能触发的布局循环崩溃。
- 统一 macOS、Windows 与 Linux 三端圆角矢量图标，优化 Linux 窗口圆角、自绘圆形窗口按钮与左右布局适配。
- 全项目右键菜单悬停高亮改为系统原生蓝色并增强立体阴影，优化模型选择按钮常态样式与弹框圆角阴影显示。

### English

- Render local Markdown images and local image links directly in chat, backed by a unified darkroom image viewer with trackpad pinch-to-zoom, wheel zoom, rotation, hand panning, and right-click copy path, save image, and copy image actions.
- Fix a layout loop crash that could occur when collapsing or expanding AI execution steps.
- Unify rounded cross-platform vector icons across macOS, Windows, and Linux, and polish Linux rounded window corners, circular caption buttons, and left/right caption layouts.
- Update context menu hover highlights to native system blue with deeper shadows, and refine the model picker trigger and popup rounded shadow framing.

## 0.1.24

### 中文

- 本机 Codex 生成的图片可在助手回复中预览，并保存在会话历史中，重新打开会话后仍可查看。
- 运行中的命令组标题保持单行，空间不足时截断长文本。

### English

- Preview images generated by local Codex in assistant replies. Images remain available when you reopen the conversation.
- Keep live command group labels on one line and truncate long text when space is limited.

## 0.1.23

### 中文

- 调整定时任务设置布局，可按项目和运行环境筛选任务。后台调度和 Webhook 选项收在「高级设置」中。
- 点击「新建任务」立即打开弹层并聚焦名称输入框。新建和编辑表单可独立滚动，底部的保存和取消按钮始终可见。

### English

- Filter scheduled tasks by project and execution environment. Find background scheduling and webhook options under Advanced settings.
- New task opens the editor immediately and focuses the name field. Create and edit forms scroll independently, keeping Save and Cancel in view.

## 0.1.22

### 中文

- 定时任务可绑定本机或已配置的 SSH 项目，并选择当前检出、新工作树或已有检出。
- macOS 可显式开启后台运行，让获准的本机 Codex 定时任务在桌面应用关闭后继续按时启动。
- 桌面应用开启时，可为符合条件的定时任务启用本机回环 Webhook。请求经过签名验证和投递去重，结果可在设置中查看。

### English

- Bind scheduled tasks to local or configured SSH projects and choose the current checkout, a new worktree, or an existing checkout.
- On macOS, opt in to background execution for eligible local Codex tasks so they can start after the desktop app closes.
- Enable authenticated loopback webhooks for eligible scheduled tasks while the desktop app is open. View delivery results in Settings.

## 0.1.21

### 中文

- 在设置中创建、编辑、筛选、启停和删除本机定时任务，可查看下次运行时间、上次结果及对应会话。
- 支持一次性、按星期定时和间隔运行，可选择新建会话或使用已有本机会话。应用运行期间会检查到期任务，也可手动立即运行。

### English

- Create, edit, filter, enable, pause, and delete local scheduled tasks in Settings. View the next run, last result, and associated conversation.
- Schedule one-time, weekly, or interval runs in a new or existing local conversation. LiberCode checks for due tasks while the app is open and supports running a task immediately.

## 0.1.20

### 中文

- 聊天中可点击网页链接。展开的工具步骤支持命令语法高亮，推理详情可查看完整原文。
- 展开大型工作记录时先显示结构和首屏内容，再逐步加载其余步骤，改善展开时的响应。
- 恢复聊天和侧栏右键菜单的主题边框与阴影，修复更新卡首次打开时尺寸不稳定的问题。

### English

- Open web links from chat. Expanded tool steps show syntax-highlighted commands, and reasoning details show the full original text.
- When expanding a large work log, show the structure and first visible steps before loading the remaining steps.
- Restore themed borders and shadows for chat and sidebar context menus, and stabilize the update card layout on first open.

## 0.1.19

### 中文

- 改进窄栏和触摸输入下的消息操作。图片、音频和文件使用不同的附件卡片，回复可引用已完成的工具步骤并跳回原处。
- 长计划可折叠、复制完整原文或另存为 Markdown。在会话内搜索时，可临时展开命中位置。改进流式洞察区块和嵌套引用的显示。
- 改进发送按钮、运行中的工具记录和审批反馈。等待回答的提供方问题可以收起再展开，保留已选选项和输入内容。

### English

- Improve message actions in narrow layouts and on touch input. Show distinct cards for images, audio, and files, and let replies cite a completed tool step and jump back to it.
- Fold long plans, copy the full plan, or save it as a Markdown file. Conversation search reveals matches inside folded plans. Improve streaming insight blocks and nested quotes.
- Improve send controls, live tool activity, and approval feedback. Collapse and reopen a pending provider question while keeping selections and typed answers.

## 0.1.18

### 中文

- 已发送消息显示发送时间，并提供复制原文和复制提示词链接的操作。消息气泡省略末尾空行，复制时保留原文。
- 展开或收起工作记录时，尽量让被点击的标题留在原来的位置。调整工作记录间距，仅在有结束状态可显示时占用空间。

### English

- Sent messages show their submission time and offer actions to copy the original text or a prompt link. Message bubbles omit trailing blank lines and preserve the original text when copied.
- Keep the clicked work log header in view when expanding or collapsing it. Tighten work log spacing and show terminal status only when there is a status to display.

## 0.1.17

### 中文

- 聊天中实时显示工作时长、提供方启动进度和首段回复。发送前可预览跨提供方的上下文交接。
- 时间线按顺序展示分段回复、工具步骤和输出。改进流式 Markdown、附件与引用跳转、历史分页、会话内搜索及滚动位置恢复。
- 改进输入法确认、草稿保存和提交校验。排队消息可单独编辑，编辑已发送消息时可另建会话并保留原历史。
- 支持在兼容的本机 Codex 会话中补充当前轮次、回答结构化问题和查看计划。停止操作限定在所选轮次，修复 ACP、Codex、Pi 和 Muse 的审批回复遇到进程退出时的竞态。

### English

- Show live elapsed time, provider startup progress, and the first reply in chat. Preview cross-provider context handoffs before sending.
- Keep multipart replies, tool steps, and their output in order. Improve streaming Markdown, attachment and reply navigation, history paging, conversation search, and scroll restoration.
- Improve IME handling, draft persistence, and submission validation. Edit queued prompts independently or branch from a sent message while preserving its original conversation.
- Follow up within an active turn, answer structured questions, and view plans in compatible local Codex sessions. Scope stop actions to the selected run and fix an approval-reply race on process exit in ACP, Codex, Pi, and Muse.

## 0.1.16

### 中文

- 重新设计侧栏的删除会话确认框。单条删除显示会话名称，批量删除显示选中数量，并提示删除后无法撤销。确认框默认聚焦「取消」，支持浅色和深色主题。
- macOS 官方 ad-hoc 签名安装包支持「安装并重启」，校验安装包和应用签名后在原位置替换。已有 Developer ID 签名的安装继续要求同团队签名的更新。
- 修复单文件打包时 Codex 启动器的 IL3000 构建警告。

### English

- The sidebar deletion confirmation shows the conversation name or selected count and warns that deletion is permanent. It focuses Cancel by default and follows the light and dark themes.
- Official ad-hoc-signed macOS builds can install and restart in place after verifying the package and app signatures. Developer ID installations still require updates signed by the same team.
- Fix the IL3000 build warning for the Codex launcher in single-file packages.

## 0.1.15

### 中文

- 修复桌面端启动时本地提供方代理未设置 `NO_PROXY` 导致回环地址（如本地 Codex 网关 `127.0.0.1`）被绕回系统代理并持续超时的阻塞问题：在代理生效且未显式配置 `NO_PROXY` 时，自动补齐 `localhost,127.0.0.1,::1` 直连兜底，同时保留显式配置的 `NO_PROXY` 语义。

### English

- Fix a hang when GUI-launched LiberCode applies local proxy settings without `NO_PROXY`, which routed loopback endpoints (such as a local Codex gateway on `127.0.0.1`) back through the system proxy and caused repeated timeouts. When a proxy is active and no explicit `NO_PROXY` is set, LiberCode now defaults `NO_PROXY` (and `no_proxy` on POSIX) to `localhost,127.0.0.1,::1` while preserving explicit `NO_PROXY` settings.

## 0.1.14

### 中文

- 修正 Git 差异测试的初始文件权限，重新验证仅权限变化，以及重命名同时变更执行权限的场景。

### English

- Fix the initial file permissions in Git diff tests for mode-only changes and renames with an executable-bit change.

## 0.1.13

### 中文

- 提供方启动与续聊：Codex 的身份、参数和超时边界，Claude 的非侵入式探测、网关状态与握手错误，ACP 版本校验，OpenCode 的 HTTP 健康检查，Muse/Pi/Kiro/FX 的预检，Antigravity 的冷启动就绪，Cursor 的状态重试，AppImage 与 Mise 的启动隔离都已对齐。探测和 RPC 输出有上限，SSH 参数正确转义。
- 会话与工作进程：Codex 会话在确认卸载后可复用真实轮次，Cursor 的 Node 工作进程可复用并为每轮重建 Agent/MCP，Claude 支持可选的动态 MCP（不是持久 SDK），ACP v2 的预览审批、模型选择和按能力放行的图片已可用，默认的 ACP v1 行为不变。
- 取消与清理：已初始化的 Claude 活跃轮次在取消时会被中断，同时保留审批和强制清理的边界；不兼容的 ACP 版本会明确拒绝，并在发送提示前校验模型选择；Cursor SDK 的工作进程清理有上限。
- 代理与网络：每个提供方实例可单独设置 HTTP_PROXY、HTTPS_PROXY、ALL_PROXY 和 NO_PROXY，代理 URL 中的凭据不会被保存。Codex 的代理变量显式传给本地 App Server，保留继承变量和 NO_PROXY 语义，SSH 场景跳过本地文件注入。
- 安全与诊断：升级 Microsoft.Data.Sqlite 到 10.0.15，修复 GHSA-2m69-gcr7-jv3q，新增校验实际加载 SQLite 版本的测试。缺少可执行文件、探测超时和输出超限都有固定且脱敏的诊断记录。
- 单元测试的 nullable、xUnit 分析器和平台警告已修复，没有屏蔽诊断；写脚本再执行的测试改用统一的辅助方法，避免 Linux 上偶发的 "Text file busy"。
- 模型选择器把独立的收藏按钮放到快捷键提示之前，有无提示的行都对齐，模型行与滚动条留出间距。

### English

- Provider startup and continuation: Codex identity, argv, and deadline boundaries, non-invasive Claude probes, gateway status and handshake errors, ACP version validation, OpenCode HTTP health and readiness, Muse/Pi/Kiro/FX preflights, Antigravity cold readiness, Cursor status retries, and AppImage/Mise startup isolation are aligned. Probe and RPC output is bounded and SSH arguments are quoted correctly.
- Sessions and workers: a Codex session can reuse actual turns after a confirmed unload, the Cursor Node worker is reused with a fresh Agent/MCP per turn, Claude supports opt-in dynamic MCP (not a persistent SDK), and ACP v2 preview approvals, model selection, and capability-gated images work while default ACP v1 is unchanged.
- Cancellation and cleanup: an initialized active Claude turn is interrupted on cancellation while approval and forced-cleanup boundaries stay intact; incompatible ACP versions are rejected explicitly and model selection is validated before the prompt is delivered; Cursor SDK worker cleanup is bounded.
- Proxy and network: HTTP_PROXY, HTTPS_PROXY, ALL_PROXY, and NO_PROXY can be set per provider instance, and credential-bearing proxy URLs are never stored. Codex proxy variables are passed explicitly to the local App Server, preserving inherited variables and NO_PROXY semantics, and local-file injection is skipped for SSH.
- Security and diagnostics: Microsoft.Data.Sqlite is upgraded to 10.0.15, fixing GHSA-2m69-gcr7-jv3q, with a new test that checks the actually loaded SQLite version. Missing executables, probe deadlines, and oversized output each have a fixed, redacted diagnostic record.
- Nullable, xUnit analyzer, and platform warnings in the unit-test job are fixed without suppressing diagnostics; tests that write a script and then exec it now go through one shared helper, avoiding intermittent "Text file busy" on Linux.
- The model picker places the independent favorite button before the keyboard hint, aligns rows with and without hints, and insets model rows from the scrollbar.

## 0.1.12

### 中文

- 修复 macOS 桌面进程收到 Git 的 `SIGHUP` 时退出的问题。本机 Codex App Server 使用独立进程组，减少子进程信号对桌面应用的影响。
- 切换模型时保留选择器行和高亮动画，改进设置侧栏的选中反馈，并在切换语言时刷新 macOS 菜单。
- 更新卡片可跨重启复用已校验的安装包。符合 Developer ID 签名要求的 macOS 安装支持「安装并重启」，其他安装可手动更新。

### English

- Keep the macOS desktop app running when it receives `SIGHUP`. Run the local Codex App Server in its own process group to contain group-directed signals.
- Keep model picker rows mounted during selection changes, improve selection feedback in Settings, and refresh the macOS menu when switching languages.
- Reuse verified update packages across restarts. Eligible Developer ID-signed macOS installs support Install and Restart, and other installs retain manual updates.

## 0.1.11

### 中文

- 真正的终端：Linux 下可通过右键菜单为当前会话创建 PTY，stdin/stdout/stderr 都是真实终端，Ctrl+C 只中断前台程序而不关闭会话。仍不宣称支持窗口 resize 和全屏终端。
- 提示暂存与推荐：输入框快捷键可原子暂存或取回同会话的文字、有效回复和附件，不发送也不抢写其他实例；离线推荐只填入匹配会话的空草稿，不会覆盖已落盘内容或自动入队。
- Git 工作流：提交准备只读既有暂存并绑定分支、父提交和索引，不重新暂存；只读回滚预检拒绝被替换的 worktree 管理目录和指向变化的 Git 文件。显式推送只允许单次非强推，PR 结果不明时保留已验证的推送，不会因为查不到 PR 就重复开。
- 多仓库与选择性暂存：多仓选择失效或共享同一底层仓库时在创建分支前拒绝；选择性暂存只写入确认的那一个本地文本文件，保留其他文件的暂存版本，非文本或外部锁拒绝。
- 侧栏与项目：同名项目按路径多选、搜索保持范围、禁止跨项目拖动、不覆盖其他项目排序，重开后可恢复；项目快捷键只在适用焦点响应。
- 计划、委派与审批：计划模式面板显示实际约束和提供方说明；深层扇出取消先标记再回调，不接受停止中迟到的子任务，终结通知只发一次；ACP 图片能力区分未知与明确否定。
- 媒体与无障碍：文件检查器在解码前验证本地范围、可读性、格式和大小；有界 PDF 经重新核验后仅在显式操作时交给系统阅读器；PNG 解码区分空文件、权限、损坏与越界。真实控件的可访问名称与 150% 缩放布局有回归覆盖（非 VoiceOver 实测）。
- 定时任务与工作流：SQLite 迁移保留已处理的排程水位，精确认领绑定定义版本、时区规则和 UTC 轮次，夏令时重复小时只认领一次；手动工作流验证依赖、失败隔离、取消和超时，迟到结果不再继续派发。
- 关停与更新：关闭时即使取消处理抛异常或递归请求关停，仍保存原草稿、保留未认领队列、等待已开始的写入，且不会开始新轮次。更新卡片支持进度、取消、校验失败、重试和下载就绪；同版本已签名缓存被改动时撤销就绪状态但不删除文件。

### English

- Real terminal: on Linux a session can now be opened as a PTY from the context menu, with stdin/stdout/stderr all attached to a terminal and Ctrl+C interrupting only the foreground program without closing the session. Window resize and full-screen terminal are still not claimed.
- Prompt stash and suggestions: composer shortcuts atomically stash and restore text, valid replies, and attachments for the same conversation without sending or seizing another instance; offline suggestions only fill an empty draft in a matching conversation and never overwrite stored content or auto-enqueue.
- Git workflows: commit preparation reads existing staging only and binds branch, parent commit, and index without re-staging; the read-only rollback precheck rejects replaced worktree admin directories and changed Git files. Explicit pushes allow a single non-force push, and an ambiguous PR result keeps the verified push instead of opening a duplicate.
- Multi-repository and selective staging: a failed multi-repo selection or two repositories sharing one underlying repo is rejected before branch creation; selective staging writes only the one confirmed local text file, keeps other files' staged versions, and refuses non-text files or external locks.
- Sidebar and projects: same-named projects are multi-selected by path, search keeps its scope, cross-project dragging is blocked, other projects' ordering is never overwritten, and the state survives a restart; project shortcuts respond only under applicable focus.
- Plan, delegation, and approvals: the plan-mode panel shows actual constraints and provider notes; deep fan-out cancellation marks before calling back, rejects subtasks arriving while stopping, and notifies exactly once; ACP image capability distinguishes unknown from an explicit no.
- Media and accessibility: the file inspector validates local scope, readability, format, and size before decoding; bounded PDFs are re-verified and only handed to the system reader on explicit action; PNG decoding separates empty files, permissions, corruption, and out-of-range input. Real controls have regression coverage for accessible names and 150% scaling layout (not a VoiceOver test).
- Scheduled tasks and workflows: SQLite migration preserves processed schedule watermarks, and claims bind precisely to definition version, timezone rule, and UTC round, with daylight-saving repeated hours claimed once; manual workflows verify dependencies, failure isolation, cancellation, and timeouts, and late results are no longer dispatched.
- Shutdown and updates: closing saves the existing draft, keeps unclaimed queue entries, and waits for started writes even when a cancellation handler throws or shutdown is requested recursively, and never begins a new turn. The update card supports progress, cancel, verification failure, retry, and download-ready; a modified signed cache for the same version revokes readiness without deleting the file.

## 0.1.10

### 中文

- 审批与委派：已被取代的旧审批卡片不再影响新的同名审批，父任务只收到一次权威结案；提供方明确不支持图片时保留文字草稿，不再清空输入。只读工作区在 Git 预检发现检出被替换时拒绝继续，不写入任何对象。
- 排队与附件：实际排队的消息在附件导入期间不会抢占草稿，导入结束才允许手动回填；同名附件按内容摘要区分持久引用，取消上传后的孤立副本会被回收。新轮次不再接收上一轮的迟到流事件。
- 搜索与分页：同一会话在多候选结果中分页稳定，当前会话切换后丢弃过期定位；超长历史从热尾部跳到远处再返回时保持高亮锚点。
- 设备与项目作用域：设备切换不再引用上一个项目的默认值，归档项目恢复时保留会话置顶顺序；相同 SSH 别名的重新注册会停止旧请求，设备删除后显式拒绝旧选择，不再悄悄落到本机。
- Git 与发布：显式拉取的仓库不会被不同推送目标改变归属，没有唯一可识别仓库时不猜 PR 归属，模拟回执严格核对源/目标仓库与完整分支；二进制重命名保留两端文件名，文件模式变化不虚构文本修改。
- 更新与诊断：ACP 更新失败或取消时保留旧版本并清理暂存，SDK 错误包元数据有上限，损坏缓存不会被当成合法版本；Git 子进程 PID 日志可跨日志轮转关联，但不会串到下一次启动。
- 工作流与离线基准：离线 DAG 汇合会等待所有必要分支，候选执行计划顺序确定；新增本机历史导入、消息解析与滚动数据的离线基准，仅记录同机样本，不作为性能承诺。

### English

- Approvals and delegation: superseded approval cards no longer affect a new approval with the same name, and a parent task receives exactly one authoritative settlement; when a provider explicitly cannot accept images the text draft is preserved instead of being cleared. Read-only workspaces refuse to continue when the Git precheck finds the checkout was replaced, writing no objects.
- Queue and attachments: a message that is actually queued no longer seizes the draft while attachments import, and manual refill is only allowed after import finishes; same-named attachments are distinguished by content digest for persistent references, and orphaned copies from cancelled uploads are reclaimed. A new turn no longer accepts late stream events from the previous one.
- Search and paging: multi-candidate results page stably within the same conversation, stale positioning is dropped after switching conversations, and jumping from the hot tail to a distant point and back keeps the highlight anchored.
- Device and project scope: switching devices no longer references the previous project's defaults, and restoring an archived project keeps pinned conversation order; re-registering the same SSH alias stops the old requests, and a deleted device rejects stale selections instead of silently falling back to local.
- Git and publishing: an explicitly fetched repository is not re-attributed by a different push target, PR ownership is never guessed when no single repository is identifiable, and simulated receipts strictly verify source/target repository and full branch; binary renames keep both filenames and file-mode changes never fabricate text edits.
- Updates and diagnostics: a failed or cancelled ACP update keeps the previous version and cleans staging, SDK error package metadata is capped, and a damaged cache is never treated as a valid version; Git child-process PID logs correlate across log rotation without leaking into the next launch.
- Workflows and offline benchmarks: an offline DAG join waits for all required branches and candidate execution plans have a deterministic order; new offline benchmarks cover local history import, message parsing, and scroll payloads, recorded as same-machine samples only, not performance promises.

## 0.1.9

### 中文

- 定时任务支持只读到期预览，不认领任务也不推进去重水位；停用的任务在定时扫描中不会被误认领。离线工作流在失败时只阻塞后继步骤，校验阶段能识别循环依赖、缺失依赖和重复 ID。
- 只读同步按版本交集协商，选最高共同版本，无交集时明确拒绝；重复重放已知版本不会改动检查点。预览地址拒绝内嵌凭据和歧义写法，不发起网络访问，并按项目隔离重开与左右切换。
- 终端把「启动失败」和「短命进程正常退出」区分开，显示实际退出码，不宣称已实现 PTY。更新检查支持取消收尾，取消后不提交临时文件，退出时停止接收新的提供方探测。
- 修复一批本机数据边界：暂存恢复遇到目标草稿竞态不覆盖，归档与过期稍后状态正确继承，损坏的只读历史行和截断尾行跳过，队列恢复或取消竞态保留正确引用，重复置顶写入保持稳定顺序。
- 精确搜索对齐重音、引号和实际显示命中，多候选结果分页稳定；附件失效区分「找不到」与「损坏」；项目改名保留稳定筛选身份；模型目录切换保留合法收藏，未知条目不误删。
- 工作区与审批：同名本机/SSH 工作区设置互不串写，worktree 清理前再次保全未提交数据，已验证分支续接遇到本地漂移时拒绝；审批过期或重复响应保持原终态，已撤销的审批不会覆盖新的同名请求。

### English

- Preview scheduled tasks read-only without claiming them or advancing the dedupe watermark; disabled tasks are no longer picked up by the scheduled scan. Offline workflows now block only downstream steps on failure and detect cycles, missing dependencies, and duplicate IDs during validation.
- Negotiate read-only sync by version intersection, choosing the highest shared version and rejecting explicitly when there is none; replaying a known version no longer moves the checkpoint. Preview addresses reject embedded credentials and ambiguous forms without any network access, and stay isolated per project across reopen and split switching.
- Distinguish terminal launch failures from short-lived processes exiting normally, showing the real exit code and not claiming PTY support. Update checks can be cancelled cleanly without committing temporary files, and exit stops accepting new provider probes.
- Fix a batch of local data boundaries: stashed-text restore no longer overwrites a racing target draft, archived and expired-snooze states inherit correctly, damaged read-only history rows and truncated tail lines are skipped, queue restore and cancel races keep the right reference, and repeated pin writes keep a stable order.
- Align exact search with accents, quotes, and what is actually displayed, and keep multi-candidate result paging stable; distinguish missing attachments from damaged ones; keep a stable filter identity across project renames; retain valid favorites when switching model catalogs and never drop unknown entries.
- Workspaces and approvals: same-named local and SSH workspace settings no longer cross-write, worktree cleanup preserves uncommitted data again before acting, and verified branch continuation refuses local drift; expired or duplicate approval responses keep their original terminal state, and a revoked approval never overrides a new request with the same name.

## 0.1.8

### 中文

- 隔离损坏的发送队列记录，避免重复保存同一投递的回复。原生续接检查点失效时，可用会话上下文继续。
- 回收和恢复前重新核验工作树归属。终端显示实际退出码，切换项目时清理预览地址。
- 应用从正式 GitHub 仓库检查更新。退出时取消下载，并保留已下载完成的文件。
- 优化本机诊断日志轮换，完整保留同一次运行的日志。用量查询失败时保留最后一次有效结果。

### English

- Isolate damaged send-queue records and prevent duplicate replies for the same delivery. Fall back to conversation context when a native resume checkpoint is invalid.
- Verify worktree ownership before cleanup or restoration. Show the shell exit code and clear the preview address when switching projects.
- Check for updates in the published GitHub repository. Cancel downloads on exit and preserve completed downloads.
- Rotate local diagnostic logs by complete app run and retain the last successful usage reading if a refresh fails.

## 0.1.7

### 中文

- 恢复新建会话的草稿、模型和工作树选项。支持从会话菜单取回当前会话或同一本机项目中其他会话的文字暂存，并记住侧栏项目筛选。
- 侧栏可以按已发送附件的文件名搜索并定位消息。输入框可插入 Markdown 代码块，撤销和重做按草稿隔离。
- 改进 Codex 历史导入的去重、项目选择器排序，以及 Git 重命名和二进制文件差异的显示。自动回收工作树时保留被 Git 忽略或隐藏的本机文件。
- 调整模型选择器的选中状态和快捷键行为，显示模型目录刷新状态，并修正 macOS 路径别名导致 Claude 工作树推理强度上限显示错误的问题。
- 新增本机启动诊断日志，在「设置 → 诊断」可查看日志目录，便于排查偶发退出。

### English

- Restore new-conversation drafts, model selections, and worktree choices. Recover stashed text from the current conversation or another conversation in the same local project, and remember the sidebar project filter.
- Search the sidebar by sent attachment filename and jump to the message. Insert Markdown code blocks in the composer and keep undo and redo scoped to each draft.
- Improve Codex history deduplication, project picker ordering, and display of Git renames and binary changes. Preserve ignored and hidden local files during automatic worktree cleanup.
- Refine model picker selection and shortcuts, show model catalog refresh status, and resolve Claude effort caps in worktrees when macOS uses alternate spellings of the same path.
- Record desktop startup diagnostics locally. Find the log directory in Settings → Diagnostics when investigating intermittent exits.

## 0.1.6

### 中文

- 对齐 T3 Code 的模型选择器搜索、收藏和排序，支持自定义快捷键以及 Codex、Claude 的更新提示。在提供方离线时保留当前选择，不自动换模型。
- 改进 Claude 推理强度、上下文窗口和速度选项，按已探测能力显示；在项目或工作树中标注适用的推理强度上限。
- 跨提供方的待选模型支持重启恢复；会话准备期间锁定目标实例，只有确认兼容的本机 Codex/Claude 会话才跨实例原生续接。
- 新建会话前也可恢复项目专属的文件、图片和文本草稿；发送前验证附件，现有会话可按名称查找已发送附件。
- 支持为不同项目和 Git 检出设置新会话默认工作区，包括已验证的 SSH 检出。

### English

- Align model picker search, favorites, and ordering with T3 Code; add configurable shortcuts and Codex and Claude update notices. Keep the current selection visible when its provider is unavailable.
- Improve capability-aware Claude effort, context window, and speed options; show the applicable effort cap for the active project or worktree.
- Restore pending cross-provider model selections after restart, lock the intended provider during run preparation, and limit cross-instance native resume to verified compatible local Codex or Claude sessions.
- Restore project starter drafts with text, files, and images before a conversation exists. Verify attachments before sending and find sent attachments by name in existing conversations.
- Set the default workspace for new conversations by project and Git checkout, including verified SSH checkouts.

## 0.1.5

### 中文

- 重构设置窗口为 macOS 15 风格，优化主窗口配色与桌面间距，并在「设置 → 用量」中展示本机工作区近 7 天的执行与耗时记录。
- 持久化客户端输入偏好（支持多行时使用修饰键 + Enter 发送）与按提供方区分的模型收藏，并改进跟进消息的中途引导路由保护。
- 新增输入框本地草稿自动恢复、提示词暂存与取回、上下键回溯历史提示词以及从时间线右键回填编辑历史提示词，均不覆盖已有草稿。
- 排队发送的提示词、附件快照与回复引用支持崩溃恢复与安全复核；跨会话投递回执改为单次认领并与回合原子落盘。
- 区分提供方执行完成与本地保存回复阶段，准确记录提供方耗时，停止操作不再丢弃已完成的回复。
- 改进会话内查找：跨历史页保留代码字面量检索，准确匹配渲染后的 Markdown 表格、链接文字和内联文件引用。

### English

- Redesign Settings with a macOS 15-style layout, refine the main window palette and desktop spacing, and display 7-day local workspace run counts and measured provider time in Settings → Usage.
- Persist composer preferences (including Modifier + Enter for multiline prompts) and per-provider model favorites locally, and safeguard follow-up steering routing.
- Add persistent local composer drafts, prompt stash and restore, arrow-key prompt history recall, and timeline refill to edit past user prompts without overwriting existing drafts.
- Recover queued prompts, attachment snapshots, and reply references across restarts with review guards, and claim thread mailbox deliveries once with atomic turn settlement.
- Separate provider execution timing and completion from local setup and reply saving so stopping only cancels follow-up work and never discards a finished reply.
- Improve in-thread find to preserve literal code across history pages and match rendered Markdown tables, link labels, and inline file references.

## 0.1.4

### 中文

- 添加项目后直接进入会话草稿，并为侧栏会话切换和模型选择器中的智能体、模型、推理等级及权限切换加入滑动动画。
- 扩充「设置 → 项目」，支持管理跟踪的仓库、项目动作和工作树，并可导入受支持的智能体会话。
- 支持在 SSH 项目中发现和跟踪远端仓库、执行项目动作，以及创建、回收和恢复工作树。
- 新建会话时可单独选择工作树所用的仓库和基准分支，项目默认值保持原样。
- 工作树回收可识别 GitHub 上经 squash 或 rebase 合并的 PR，包括 fork 场景，并保留有未提交改动的工作树。

### English

- Open a conversation draft immediately after adding a project. Animate conversation selection in the sidebar and agent, model, reasoning level, and permission selection in the model picker.
- Expand Project settings to manage tracked repositories, project actions, and worktrees, and to import supported agent sessions.
- Discover and track repositories, run project actions, and create, reclaim, and restore worktrees in SSH projects.
- Choose worktree repositories and a base branch for each new conversation while keeping project defaults.
- Recognize squash- and rebase-merged GitHub pull requests during worktree cleanup, including forks, and preserve worktrees with uncommitted changes.

## 0.1.3

### 中文

- 为回到底部、时间轴导航和会话内跳转加入平滑滚动，并对齐回复中链接与正文的文字基线。
- 悬停权限选项时高亮该选项，并同步预览权限名称和说明。
- 侧栏会话时间按最近活动自动刷新，支持已有会话。
- 为项目图片图标添加圆角，并将图标选择、文件选择等设置按钮的文字居中。

### English

- Add smooth scrolling when jumping to the bottom, navigating the timeline, or moving to a message. Align link text with the surrounding text in replies.
- Highlight permission options on hover and preview their names and descriptions together.
- Update sidebar timestamps automatically based on recent activity, including for existing conversations.
- Round the corners of project image icons and center the labels on icon, file, and other settings buttons.

## 0.1.2

### 中文

- 为已接入的智能体应用会话权限策略，并在后端支持时显示一次性工具审批；明确提示各后端的限制。
- 更新权限选择器和审批卡片，简化输入框，收紧右键菜单间距，统一下拉面板的边框与阴影。
- 改进添加本地项目、项目图标设置与默认图标识别；优化侧栏当前会话高亮和聊天时间轴对齐。

### English

- Apply conversation permission policies across integrated agents and show one-time tool approvals where supported, with provider-specific limitations surfaced in the UI.
- Refine permission controls and approval cards, simplify the composer, tighten context menus, and unify dropdown borders and shadows.
- Improve local project onboarding and project icons, soften the active conversation highlight, and align timeline minimap markers with their navigation arrows.

## 0.1.1

- Opens the model picker on press and checks provider availability in the background. Keeps the popup anchored when switching models and animates the provider rail as search text is entered or cleared.
- Shows full model names in the composer, tightens the model picker layout, and replaces Send with Stop while a conversation is running.
- Improves conversation text selection and adds an editing context menu. Uses rounded selection highlights.
- Updates activity step icons and moves disclosure arrows to the right, with room for hover timestamps.

## 0.1.0

- Initial LiberCode architecture: .NET 10 + Avalonia 12.2 + NativeAOT cross-platform desktop workbench.
- T3 Code-aligned three-pane main window, compact 40px cross-platform titlebar (macOS/Linux-Left 78px, Windows/Linux-Right 138px), left-edge timeline minimap, inline Markdown file links with hover path tooltip, and Composer with unified Provider/Model/Effort/Permissions picker.
- Multi-platform GitHub Actions CI/CD aligned with KeeDesk (macOS arm64/x64, Windows x64/arm64/win7-x64, Linux x64/arm64).
- Adds provider setup and model discovery, attachments, conversation search, and agent task history.
- Opens the model picker above its trigger and shows setup guidance for providers without available models.
