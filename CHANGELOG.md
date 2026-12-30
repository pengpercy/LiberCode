# Changelog

## 0.1.70

### 中文

#### 流式段落展示、用量参考成本与引用评论

- 新增可选的本地段落流式呈现模式（有界 32KB、不影响原始消息与提供方状态），并在流式更新期间保留原生块级数学公式。
- 按观测周期绘制精确的本地手动参考成本图表，并在费率刷新期间保持精确的 Usage 模型筛选。
- 引用评论草稿显示精确的长度反馈。

#### SQLite 事务安全、分叉与排队保护

- 在现有分叉 SQLite 事务内对普通本地回复分叉进行分组校验（不满足约束时保持原分叉行为不产生半成品）。
- 对已归档会话的排队输入框认领新增 `OwnerArchived` 状态并在同一写事务内推迟处理。
- 拒绝从已删除的过期会话源进行内存分叉。

#### Pull Request、OpenCode 与提供方设置

- 支持将受保护的普通 PR 评论追加到本地草稿；悬停 PR 链接时展示当前已加载的本地 PR 元数据；虚拟化有界纯提交 PR 活动时间线。
- 设置列表中支持直接打开精确本地提供方状态并展示上次接受的检查时间。
- OpenCode 已完成工具详情保留字面数值 TSV 单元格、完整添加补丁空伴随项与无编辑权限的字面删除值。

#### Files、终端、侧栏、主题与命令面板

- Files 文件树在不重叠子树移除期间保留已挂载行，并在结果上限前完整排序有界本地文件名刷新叶子。
- 归属变更或所有者替换时自动退役原始终端 Meta 与 Ctrl 垂直输入。
- 快速修饰键组合期间延迟显示侧栏快捷提示；命名分组排序拖拽支持普通邻行目标；显示普通本地对等会话的未读完成状态。
- 仅画布导入接受已知字面 VS Code 主题元数据；已保存 Markdown 附件预览支持渲染普通转义硬换行；命令面板拒绝不相关的短查询标题替换。

### English

#### Paragraph streaming, reference cost chart, and citation comments

- Added opt-in local paragraph streaming presentation (bounded 32KB, leaving raw streaming text and provider state untouched) while preserving native display math.
- Chart exact local manual reference costs by observed period and preserve the exact local Usage model filter across rate refreshes.
- Show exact local citation comment draft length feedback.

#### SQLite safety, response forks, and queue protection

- Group ordinary local response forks inside their existing SQLite transaction, refusing half-groups if any invariant fails.
- Defer queued composer claims for archived thread owners under the same write reservation (`OwnerArchived`).
- Reject in-memory forks from deleted stale thread sources.

#### Pull requests, OpenCode, and provider settings

- Append guarded ordinary PR comments to local drafts, show loaded local PR metadata on authored link hover, and virtualize bounded commit-only PR activity timelines.
- Open exact local provider status directly in settings and show the accepted last-checked time.
- Preserve literal numeric TSV cells, exact empty add-patch companions, and literal deletion values without edit authority in completed OpenCode tool details.

#### Files, terminal, sidebar, themes, and command palette

- Preserve mounted Files rows across disjoint subtree removals and order complete bounded filename refresh leaves before the result cap.
- Retire raw terminal Meta and Ctrl vertical input on attachment ownership change or owner replacement.
- Delay sidebar shortcut hints during quick modifier chords, allow adjacent ordinary row targets for named group rank drag, and show unread completion for ordinary local peer conversations.
- Accept known literal VS Code theme metadata for canvas-only import, render ordinary escaped hard breaks in saved Markdown attachment previews, and reject unrelated short-query palette title substitutions.

## 0.1.69

### 中文

#### 本地用量图表、筛选与异常告警

- 新增有界本地 token 用量周期图表（按小时/按天精确 `decimal` 分桶，避免重复计入缓存子集）。
- 支持按精确原始模型 ID 筛选有界本地 token 用量。
- 当检查到无效或被拒绝的本地用量观测条目时给出明确警告提示。

#### 模型目录与 OpenCode 展示

- 在已知本地模型目录路由上拒绝隐式旧版模型默认值；首轮对话前保留显式保存的空白 Claude 选项。
- OpenCode 搜索中同名模型按来源明确区分。
- 工作日志支持严格校验并展示有界字面 OpenCode `apply_patch` simple-add 补丁输出。

#### Changes 差异审查、PR 与主题导入

- 原生 Changes 视图保留各侧文件末尾换行标记（EOF newline markers），清晰说明捕获的 diff 计数并保护只读补丁索引。
- 支持复制受保护的独立替换前/后行审查备注与原始删除行审查备注。
- 支持通过显式只读重载确认精确 PR head。
- 支持导入同系列的不同主题文件，避免覆盖已有注册表条目。

#### 会话 Find、时间线锚点与侧栏

- 在已结算的回复消息中绘制受保护的当前 Find 匹配高亮。
- 普通本地追问保持锚定在时间线末尾。
- 展开的侧栏分组排序拖拽预览避开 tooltip 重叠。

### English

#### Local usage chart, filtering, and warnings

- Display a bounded local token usage period chart (hourly/daily buckets with exact `decimal` totals without double-counting cache subsets).
- Filter bounded local token usage by exact original model ID.
- Warn about rejected inspected local usage observations.

#### Model catalogs and OpenCode presentation

- Reject implicit legacy model defaults on known local catalog routes, and preserve explicitly saved blank Claude options before the first turn.
- Distinguish same-name OpenCode search models by source.
- Display strictly validated literal OpenCode simple-add patch output in work logs.

#### Changes review, pull requests, and theme import

- Preserve side-specific EOF newline markers in native Changes, explain captured diff counts, and preserve the read-only patch index.
- Copy guarded isolated replacement before/after review notes and guarded original deleted-line review notes.
- Acknowledge exact PR heads with an explicit read-only reload.
- Import distinct same-family theme files without overwriting existing registry entries.

#### Transcript Find, timeline anchoring, and sidebar

- Draw guarded active Find match highlights in settled transcripts.
- Keep ordinary local follow-ups anchored at the timeline end.
- Preview expanded sidebar group rank reordering without tooltip overlap.

## 0.1.68

### 中文

#### 本地用量、自定义费率与参考成本估算

- 汇总本地记录的各模型 token 观测数据。
- 新增用户自定义模型参考费率编辑器（支持 `decimal` 精确数值校验与并发保存保护）。
- 支持依据已提交的手动费率估算本地 Claude 会话参考成本。

#### 会话访问历史、内置终端与系统剪贴板

- 标题栏支持在实际本地会话访问历史间前进与后退，并配套受保护的键盘快捷键。
- 聚焦的终端新增有界跟踪 SGR 滚轮上报；终端抽屉新增受管的会话选择器菜单。
- 原生输入框遵循 Linux GTK 中键主选区粘贴关闭偏好（仅读系统设置，不经 shell/PATH，超时或失败保持默认启用）。

#### 命令面板、图片压缩、PR 与主题修复

- 命令面板改善标题拼写容错，并拒绝被截断的超长查询。
- 支持将选中的有界超大静态 PNG 自动转换为 WebP 副本（严格限制像素、边长与块数并回读校验）。
- 支持将已加载的受保护本地 PR 引用拖拽至输入框；渲染有界受保护的本地 PR 活动时间线。
- 在所属本地 Files Markdown 预览中渲染静态参考式链接；修复规范选择重绑后的导入主题删除逻辑。

### English

#### Local usage, custom rates, and reference cost estimation

- Summarize locally recorded per-model token observations.
- Added a local user-defined model reference rate editor with `decimal` validation and optimistic concurrency checks.
- Estimate local Claude reference costs from committed manual rates.

#### Visit history, built-in terminal, and Linux primary paste

- Navigate actual local conversation visit history from the titlebar with guarded keyboard shortcuts.
- Support bounded native tracked SGR terminal wheel reports and a guarded native terminal drawer session chooser.
- Respect Linux GTK primary-selection paste opt-out in native text boxes (fixed read-only system probes without shell/PATH, defaulting to enabled on failure).

#### Command palette, image compression, PRs, and theme fixes

- Improve palette title typo fallback and reject clipped oversized queries.
- Convert bounded selected oversized static PNGs to validated WebP copies with strict pixel, edge, and chunk limits.
- Drag guarded loaded local PR references into the composer and render bounded guarded local PR activity timelines.
- Render inert reference-style links in owned local Files Markdown previews, and repair imported theme removal after canonical choice rebinding.

## 0.1.67

### 中文

#### 内置终端输入、鼠标与显示增强

- 聚焦的 Linux 终端新增 DEC 1016 像素鼠标上报、显式应用小键盘模式与备屏滚轮转方向键支持。
- 支持渲染终端隐藏与扩展装饰样式（下划线变体等），并拒绝有界异常链接。
- 支持以精确手势生命周期打开独立本地终端源路径；抽屉终端分屏支持循环切换焦点。

#### Files 内容/文件名搜索与忽略规则

- Files 内容搜索支持有界字面根忽略目录、正向通配符与锚定字面 `.ignore` 规则；当原生扫描拒绝某个已观测的 `.ignore` 条目时保守停用根忽略规则。
- 文件名搜索支持负向扩展名过滤、精确相对文件路径排除、隐藏项目目录前缀字面匹配与递归基名精确匹配，并拒绝递归扫描 home 目录。

#### Codex Zstd 历史导入与主题管理

- 新增从显式配置根目录导入有界本地 Codex Zstd 压缩历史（仅限 Linux x64，严格 `openat2` 隔离与体积/数量预算）。
- 导入的编辑器主题支持按规范归属编辑、无变更保存，并凭精确注册表凭证保护删除操作。

#### Markdown、表格、审查、PR 与侧栏交互

- 支持超 200 行文件的有界源码范围审查，以及复制同 hunk 右侧审查行范围。
- 缓存 Excel（`.xlsx`）网格支持键盘复制当前聚焦单元格；原生表格支持物理选区复制显式尾部单元格；分隔符预览在只读网格中保留有界不规则记录。
- 输入框有序列表支持多行散文粘贴自动退出与嵌套续号；已结算助手列表项按项独立解析双向文本；折叠的已完成工作保留最新已接纳的压缩分割线；本地 Files 预览隐藏安全重复脚注定义。
- 侧栏支持复制精确的已提交工作区路径、通过标题拖拽合并相邻展开分组、仅剩已归档本地项目时提供项目选择器，并将示例元数据严格限定在显式演示会话中。
- 原生 PR 列表被动筛选支持匹配带引号的 PR 编号；PR 摘要隐藏前导字面元数据；存在已驳回审查时保留有效 Activity 审查。
- 支持通过键盘调整原生检查器分隔条宽度；在每次后台播报区间内对带键提醒去重。

### English

#### Built-in terminal input, mouse reporting, and styles

- Added DEC 1016 pixel mouse reporting, explicit application keypad mode, and bounded alternate-screen wheel-to-arrow translation in owned local Linux terminals.
- Render concealed and extra terminal text decoration styles with bounded link refusal.
- Open standalone local terminal source paths with exact gesture lifetimes, and cycle focus across local drawer terminal splits.

#### Files content/name search and ignore rules

- Respect bounded literal root ignore directories, positive wildcard rules, and anchored literal root ignore rules in native Files content search, withholding rules when the native scan rejects an observed `.ignore` entry.
- Support bounded negative extension filters, exact relative file exclusions, literal hidden directory prefix matching, and exact recursive basename matching in local file search, while refusing recursive home directory filename scans.

#### Codex Zstd history import and theme management

- Import bounded local Codex Zstd history from explicitly configured roots (Linux x64 with strict `openat2` isolation and size/count budgets).
- Edit imported editor themes with canonical ownership and no-op save, and protect removal with exact registry receipts.

#### Markdown, tables, review, PRs, and sidebar

- Allow bounded source range review beyond 200 lines and copy owned same-hunk right-side review line ranges.
- Support keyboard copy of the focused XLSX cell, physical selection copy of explicit trailing Markdown table cells, and bounded ragged delimited records in read-only grids.
- Exit ordinary ordered lists on multiline prose paste, continue nested ordered lists with proven parent structure, resolve bidirectional prose per settled assistant list item, retain the latest admitted compaction divider in folded completed work, and hide safe duplicate footnote definitions in local Files preview.
- Copy exact committed sidebar workspace paths, join adjacent expanded sidebar groups via heading drop, offer the project chooser when only archived local projects remain, and restrict specimen metadata to explicit demo conversations.
- Match quoted PR numbers in passive list filtering, hide leading literal metadata in owned PR summaries, and preserve valid activity reviews when dismissed reviews are present.
- Resize the native inspector separator via keyboard and deduplicate keyed attention within each background announcement stretch.

## 0.1.66

### 中文

#### 侧栏分组排序、工作区缩放与快捷键

- 支持通过 rank-only SQLite CAS 事务拖拽重排已展开及已折叠的侧栏分组，并新增顶部置放目标。
- 新增原生主工作区缩放与作用域应用命令。
- 新增可选的原生输入框捕获快捷键及录制器；历史卡片支持直达所属本地定时任务作用域。
- 限制侧栏草稿预览中的超长编码引用长度。

#### 聊天历史、引用链接、PNG 与主题导入

- 支持在消息中渲染简单安全网页链接标签（保留原始地址复制与 Find 查找）、受管文件代码引用以及字面静态上下文标签。
- 在所属已结算助手历史消息中安全渲染有界字面 PNG 图像，并将预格式化历史渲染为可选择的日志块。
- 原生 Markdown 标题随聊天排版字号等比例缩放；支持严格导入有界 T3 v1 画布主题与本地项目 favicon 的百分号编码 PNG。
- 更新卡片支持展示有界最新稳定版原始变更内容及总条目数。

#### ODS、Diff、Files 与编辑器草稿

- ODS 原生网格支持有界矩形合并单元格与原生导航，并支持带类型剪贴板保护的有界缓存工作表复制。
- 原生并排 Diff 行新增变动词级高亮。
- Files 文件树在同目录分散新增、有界兄弟新增范围及受管刷新期间保持行身份与待定展开状态，并在进入内容搜索时收起已退役的空行。
- 挂起保存期间安全展示保留的编辑器草稿，并在接入时恢复外部文件监听。

#### Git、PR、工作区发现、终端与提供方

- 原生项目发现安全读取 `t3.json`、`.gitmodules` 与首个有效的 `.code-workspace` 配置（避免阻塞于特殊文件），自动排除已声明子模块，并严格保留字面工作区目录名。
- 加强本地分支切换忙碌保护（覆盖父检出与新发现检出）；克隆进行中保留精确的本地目标目录占位。
- 原生 PR 列表支持按显式观测作者登录名过滤，被动展示自首次结算读取后的 head 变更与审查事件，并在本地仓库身份变更时自动退役。
- 聚焦的 Linux 终端支持快捷键全选保留输出；手动运行项目动作时保留 setup 终端。
- 支持以受管原生行编辑提供方自定义模型，并正确定位所属本地提供方设置作用域；OpenCode 工作日志读取摘录展示更精简清晰。

### English

#### Sidebar group reorder, workspace zoom, and shortcuts

- Reorder expanded and folded sidebar groups via rank-only SQLite CAS transactions, including an exact top drop target.
- Added native main workspace zoom with scoped application commands.
- Added an opt-in native composer capture shortcut and recorder, and reveal owned local scheduled task scopes directly from history cards.
- Bound long encoded citations in native draft sidebar previews.

#### Chat history, links, PNG rendering, and theme import

- Render simple authored safe web link labels (with raw copy and Find), owned file-code references, and literal inert context labels in authored messages.
- Render bounded literal PNGs and selectable preformatted log blocks in owned settled assistant history.
- Scale native Markdown headings with chat typography, import bounded strict T3 v1 canvas themes, and render bounded percent-encoded PNGs from local project favicon declarations.
- Present bounded newest raw stable release changes and total item count in update cards.

#### ODS, Diff, Files, and editor drafts

- Support bounded rectangular ODS merges with native navigation, and copy bounded cached ODS worksheets with typed clipboard guards.
- Highlight changed words in native side-by-side diff rows.
- Preserve native Files row identity across bounded sibling additions and disjoint single-folder additions, retain pending expansions across refreshes, and collapse retired empty rows when entering content search.
- Show retained editor drafts safely while an earlier save is pending and restore external file watching when admitted.

#### Git, pull requests, discovery, terminal, and providers

- Safely discover `t3.json`, `.gitmodules`, and the first valid `.code-workspace` configuration without blocking on special files, exclude declared submodules from automatic discovery, and preserve literal workspace folder names.
- Guard local branch switching for busy parent and newly discovered checkouts, and reserve exact local clone destinations while a clone is active.
- Filter native pull requests by explicit observed author login, show passive PR head changes and review events, and retire passive review events when local repository identity changes.
- Select all retained terminal text with the owned Linux shortcut, and preserve setup terminals when running project actions manually.
- Edit provider custom models as owned native rows, reveal the owning local provider settings scope without stale selections, and present cleaner validated OpenCode read excerpts in work logs.

## 0.1.65

### 中文

#### 内置终端按键与选区交互

- 聚焦的 Linux 本地终端支持编码反向 `Shift+Tab`、常规功能键、`Insert` 键以及应用光标模式下的 `Home`/`End` 序列。
- 终端双击并拖拽选区期间保持按词选择状态。
- 终端输出更新、失焦或修饰键释放时自动注销过期的编译器位置点击手势，防止误跳转。

#### 检查器查找、输入法（IME）与快捷键隔离

- 隔离检查器文件编辑器、查找输入框以及内联审查输入框，防止误触主输入框发送快捷键。
- 输入法组合预编辑期间按 `Escape` 仅取消候选词，不丢弃已输入的源码/文件审查备注，且不误触发已渲染 Markdown 的 Find 导航。
- 只读源码预览新增 Find 上一个 / 下一个导航按钮，并在观测到文件追加写入时保持聚焦中的 Find 状态与不折行模式。

#### 光栅图弹窗、XLSX 选区与 Markdown 预览

- 支持在只读弹窗中打开已缓存的光栅图预览。
- 缓存 Excel（`.xlsx`）网格支持 `Shift+Click` 扩展选区及通过键盘快捷键复制已选单元格区域。
- 本地 Markdown 预览中的表格文本支持自动折行。

### English

#### Built-in terminal key encoding and selection

- Encode reverse `Shift+Tab`, plain function keys, plain `Insert`, and application cursor mode `Home`/`End` in focused local Linux terminals.
- Preserve word-level selection during terminal double-click drag gestures.
- Retire stale terminal compiler click gestures when output changes, focus is lost, or modifiers are released.

#### Inspector Find, IME handling, and shortcut isolation

- Isolate inspector file inputs and inline review inputs from the main composer send shortcut.
- Preserve authored source/file review notes on `Escape` and ignore rendered Markdown Find navigation while IME preedit is active.
- Added previous and next source Find buttons, and retain focused Find and no-wrap mode across observed file appends.

#### Raster snapshot dialog, XLSX selection, and Markdown preview

- Open cached raster image previews in a dedicated read-only modal dialog.
- Support `Shift+Click` selection extension and keyboard range copying in cached XLSX grids.
- Wrap table cell text in local Markdown previews.

## 0.1.64

### 中文

#### 静态 HTML、电子表格与文档预览

- 静态 HTML 只读预览支持安全渲染有界字面 `data:image/png;base64,` 图像（严格校验规范 base64 往返一致性、像素/字节预算并经 PNG 净化）。
- 支持复制有界常规缓存 Excel（`.xlsx`）单元格区域；ODS 原生网格支持有界水平合并单元格导航。
- 原生富样式文档预览支持动态调节阅读字号。

#### 源码高亮、Changes 与 Files 标签页

- 原生只读源码预览新增有界 Java 语法高亮；原生 Changes 视图支持精确着色 TypeScript 替换行，且严格保持原生选区与排版几何一致。
- 阅读较长原生 diff 时保持当前文件上下文标题栏可见。
- 受管 Files 标签页支持中键关闭、复制项目相对路径、关闭其他标签页（不打扰当前编辑器），并支持通过内部文件树拖拽向输入框追加受管本地目录引用。

#### 命令面板、查找与快捷键

- 空白命令面板默认展示近期本地会话，并按所属项目对本地会话结果进行消歧。
- 命令面板新增 `Go to file` 跳转文件动作与工作区焦点循环动作路由；空输入下首次按退格键可返回上一级子菜单。
- 支持通过原生快捷键直接打开限定作用域的项目内容搜索。
- 会话 Find 查找高亮按当前主题动态解析，并在切换主题时自动重绘。

#### 侧栏安全与稳定性

- 为侧栏会话删除确认增加重入保护，防止弹窗关闭恢复焦点期间发生意外重入删除。

### English

#### Static HTML, spreadsheets, and document previews

- Render bounded literal `data:image/png;base64,` images in static HTML previews (strict canonical base64 validation, byte/pixel budgets, and PNG sanitization).
- Copy bounded ordinary cached XLSX cell ranges, and support bounded horizontal merged-cell navigation in native ODS grids.
- Adjust reading font size in native styled document previews.

#### Source highlighting, Changes, and Files tabs

- Added bounded Java syntax highlighting to read-only source previews, and exact TypeScript replacement-row coloring in native Changes while preserving native text geometry and selection.
- Keep the current file context visible while scrolling long native diffs.
- Owned Files tabs now support middle-click close, copying project-relative paths, closing other tabs without disturbing the active editor, and appending owned local folder references via private native file-tree drags.

#### Command palette, Find, and shortcuts

- Show recent local conversations in the blank command palette and disambiguate local conversation results by project.
- Added a `Go to file` action and workspace focus cycle routing to the native command palette, and return one submenu on fresh empty Backspace.
- Open scoped project content search with the native keyboard shortcut.
- Resolve Find highlights using the active theme and repaint automatically on theme changes.

#### Sidebar safety and stability

- Guard sidebar conversation deletion against focus reentry while confirmation dialogs close.

## 0.1.63

### 中文

#### 检查器、只读源码高亮与 Changes 视图

- 原生只读源码预览新增 TypeScript 与 C# 语法着色，逐字校验排版与命中几何以确保不偏移选区、查找或阅读位置。
- 只读源码预览与 Changes 差异行支持切换自动折行与水平滚动。
- Changes 跳转树支持一键展开或收起全部目录。
- 解码后的光栅图预览新增内联缩放控件；缓存 CSV/TSV 表格预览支持精确复制当前选中的单元格。

#### Files 菜单、输入框协同与剪贴板

- 原生 Files 菜单支持复制可读文件引用，并可直接追加到当前受管输入框编辑器中。
- 复制折行 Markdown 表格选区时保留相邻普通段落内容。
- 最新可见的取消置顶通知接管主输入框 Undo 快捷键。

#### Pull Request 体验增强

- PR 摘要支持解析作用域网页引用标签与普通脚注导航。
- PR Activity 评论按已知加载记录分组展示，并记忆当前会话内的阅读位置。
- PR 检查项将失败项优先展示在待定项之前，并为每项检查提供明确的状态图标与文字标签；草稿 PR 展示中性 Draft 徽章。
- 支持直接复制已验证的选中 PR 链接而不触发跳转打开。

#### 工作日志、侧栏、终端、设置与用量

- 工作日志支持识别并高亮有界字面 JSON 工具输出。
- 侧栏键盘导航包含非空树标题；受管本地终端支持路由默认的相邻会话切换快捷键。
- 账户用量设置页展示剩余额度与时间进度条；定时任务展示自然整分钟间隔摘要。
- 项目选择器支持跨 Unicode 重音符号匹配显示名，并在项目重命名时实时同步已打开的标签与搜索结果。
- 已退役的本地设置作用域在重新显式选择前保持不可用；会话 Details 读取检出期间先行展示已保存分支名。

### English

#### Inspector, read-only source highlighting, and Changes view

- Added TypeScript and C# syntax coloring to the native read-only source preview with strict per-character geometry verification so selection, Find, and reading positions never shift.
- Added word-wrap toggle and horizontal scrolling for read-only source previews and native Changes lines.
- Added expand-all and collapse-all directory actions to the native Changes jump tree.
- Added inline zoom controls for decoded raster image previews, and exact cell copy for selected cached CSV/TSV cells.

#### Files menu, composer integration, and clipboard

- Copy readable file mentions from the native Files menu and append them directly into the owned native composer editor.
- Preserve adjacent ordinary paragraphs when copying wrapped Markdown table selections.
- Let the latest visible unpin notice own the main composer Undo shortcut.

#### Pull Request experience

- Resolve scoped web reference labels and navigate ordinary footnotes inside owned pull request summaries.
- Group known loaded PR Activity comments and retain session reading position.
- Surface failed PR checks ahead of pending checks with explicit status icons and labels, and display neutral draft badges for observed draft PRs.
- Copy verified selected pull request links directly without opening them.

#### Work logs, sidebar, terminal, settings, and usage

- Recognize and highlight bounded literal JSON work log output.
- Include nonempty sidebar tree headers in keyboard navigation, and route default adjacent conversation shortcuts from owned local terminals.
- Render remaining quota and time pace on native account usage settings, and display natural whole-minute schedule interval summaries.
- Match registered project display names across Unicode accents and keep open project picker labels and search synchronized with renames.
- Keep retired local settings scopes unavailable until explicit reselection, and show the saved branch while local Details reads the checkout.

## 0.1.62

### 中文

#### 检查器、文档表格、SQLite 与媒体预览

- 支持在 Files 中只读预览有界常规本地 SQLite 快照（保守拒绝存在 `-wal`/`-shm`/`-journal` 旁路文件的活跃库，校验完整回滚头后在内存中安全解析）。
- 支持安全预览有界被动工作区 SVG 图像（严格限制字面几何令牌与变换预算），同时保留原文件源码编辑能力。
- 新增 PowerPoint（`.pptx`）幻灯片文本预览与超大常规 DOCX 文本前缀有界预览；支持完整有界 CSV/TSV 只读表格与单段完整 Markdown 表格预览。
- 增强电子表格网格：支持在原生只读网格中查看常规缓存 ODS 工作表与有界重复单元格坐标；XLSX 切换工作表时保持网格模式，并支持将选区一键扩展至可见边缘。
- 新增多种内嵌 PNG 有界只读预览：支持展示已声明的 EPUB 章节 PNG、ODT 内嵌 PNG、已保存 Notebook 图像与字面 HTML PNG 输出，以及选中的常规 ZIP 归档 PNG 成员。
- Files 文件树发生单槽位叶子节点替换时保持现有行不跳动。

#### 草稿图库、手绘笔迹、拖放与聊天体验

- 支持在受管只读图库中浏览当前草稿的缓存图片，并在附件或视觉树变动时自动失效清理。
- 草稿图片手绘笔迹改用中点二次贝塞尔曲线渲染，线条更平滑；支持将显式本地目录拖放为受管输入框路径。
- 原生 Markdown 表格单元格支持渲染字面换行；已完成回复支持导航至独立脚注。
- 侧聊支持展示持久化的忙碌排队追问并支持单项移除；停止队列后的发送下一条底栏准确反映真实忙碌状态。

#### Git、Pull Request、分支与克隆

- 克隆仓库前支持审查字面 Azure SCP 仓库地址并转换为 HTTPS。
- 读取已提交的 PR 模板时自动跳过符号链接并回退安全根模板，兼容大小写混合的 `docs` 目录模板路径。
- 会话详情页支持被动展示显式关联的本地 PR 状态与已验证的被占用本地分支检出路径（不触发跳转），并支持查看被动本地关联 PR 会话摘要。

#### 工作日志、终端、OpenCode 与用量调度

- 工作日志命令高亮支持有界字面 TypeScript 与 YAML here-document、字面 PowerShell 调用以及进程启动包装程序展示，同时保持 PowerShell 仅标准输入活动为通用标签。
- 在工作日志中保留经严格格式校验的有界原生 OpenCode 读取摘录。
- 未启动的终端启动粘贴保持与所属画布挂载状态绑定。
- 本地用量统计新增按分钟对齐的 24 小时区间；定时任务保留等效本地间隔槽位。

### English

#### Inspector, documents, spreadsheets, SQLite, and media previews

- Preview bounded ordinary local SQLite snapshots read-only in Files (conservatively rejecting databases with `-wal`/`-shm`/`-journal` sidecars and validating complete rollback headers in memory).
- Preview bounded passive workspace SVG files with strict literal geometry budgets while preserving original source editing.
- Added bounded PowerPoint (`.pptx`) slide text preview, oversized standalone DOCX text prefix preview, complete bounded CSV/TSV read-only tables, and single-section complete bounded Markdown tables.
- Enhanced spreadsheet grids: display ordinary cached ODS worksheets and bounded repeated cell coordinates in the native read-only grid, retain XLSX grid mode across sheet selection, and extend XLSX grid selection to the visible edge.
- Added bounded read-only PNG previews for declared EPUB chapter images, declared ODT inline PNGs, saved notebook PNG and literal HTML outputs, and selected ordinary ZIP archive PNG members.
- Preserve Files tree rows across single same-slot leaf replacements.

#### Draft gallery, image ink, folder drops, and chat experience

- Browse current draft cached images in an owned read-only gallery with automatic lifecycle invalidation.
- Render midpoint quadratic Bezier ink strokes on draft images, and insert explicit local folder drops as owned composer paths.
- Render literal line breaks inside native Markdown table cells, and navigate standalone footnotes in settled chat replies.
- Display durable busy follow-ups in their own side chat with single-item removal, and reflect exact stopped-queue busy state in the send-next footer.

#### Git, pull requests, branches, and cloning

- Review literal Azure SCP repository addresses as HTTPS before cloning.
- Skip symlinked committed PR templates with safe root template fallback, and read bounded mixed-case `docs` PR templates.
- Show passive explicit linked PR status, verified occupied local branch checkout paths (without navigation) in conversation Details, and passive local linked PR conversation summaries.

#### Work logs, terminal, OpenCode, and usage scheduling

- Highlight bounded literal TypeScript and YAML here-documents, recognize literal PowerShell calls, show literal process-launch wrapper programs in work logs, and keep PowerShell stdin-only activity generic.
- Retain strictly validated bounded native OpenCode read excerpts in work logs.
- Keep unstarted terminal startup pastes bound to their canvas attachment.
- Added a minute-aligned 24-hour local usage interval and preserved equivalent local scheduled interval slots.

## 0.1.61

### 中文

#### 检查器、XLSX 网格与静态 HTML 预览

- 本地 Excel（`.xlsx`）只读预览支持读取精确字面工作表名，并新增有界只读单元格选区、水平扩展选区与合并矩形选区。
- 支持安全预览有界静态 HTML 表格（纯静态白名单解析，自动剥离脚本、样式、框架与图片等活动内容，不支持的片段回退源码显示）。
- 确认 Codex 直接文件编辑后自动刷新所属本地 Files 列表。

#### Git、Pull Request、工作树与克隆

- 克隆仓库前支持审查已知 Git 托管页 URL，并自动建议字面常规本地仓库目标目录名。
- 扫描导入本地项目时在不访问任何远端的前提下按本地 origin 分组展示。
- 支持精确恢复最近关闭的本地 Pull Request 详情；读取常规已提交的 PR 目录模板；主操作支持直接审查干净的已跟踪默认分支提交。
- 删除会话前提示已保存的同路径托管工作树引用；支持选择所属本地会话关联议题。

#### 会话、侧栏、命令面板与详情布局

- 新建会话快捷键支持直接打开本地项目选择器。
- 侧栏发生微小被动行位移后仍准确响应用户的静止点击；原生会话详情面板支持直接拖拽重排各区段顺序。
- 原生历史消息支持折叠单行 `<details>` 标记；按观测时间戳在原生会话内准确选取已记录的上下文窗口统计。
- 命令面板消息搜索对相邻匹配词加权排序，并保留更准确的上下文摘录。

#### 审批安全、ACP、Pi 与 Claude 导入

- 审批卡片明确区分隐藏控制字符与普通字面文本，提升命令与操作审查安全性。
- 将可选单选 ACP 伴随项折叠合并为单个交互问题。
- 保留精确的所属 Pi 提供方重试生命周期；支持发现有界的 Claude 多图初始会话历史。

### English

#### Inspector, XLSX grid, and static HTML preview

- Read exact literal worksheet names in local XLSX previews, and added bounded read-only cell selection, horizontal range extension, and merged rectangular selection.
- Preview bounded static HTML tables safely without active content (strict allowlist parser stripping scripts, styles, iframes, and images, falling back to source otherwise).
- Refresh the owned local Files listing automatically after confirmed direct Codex edits.

#### Git, pull requests, worktrees, and cloning

- Review known Git hosting page URLs before cloning and suggest literal ordinary local repository destination names.
- Group scanned local project origins during import without contacting remotes.
- Restore exact recently closed local pull request detail views, read conventional committed PR directory templates, and review existing clean tracked default commits from the primary action.
- Show saved same-path managed worktree references before conversation deletion, and choose an owned local conversation for issue associations.

#### Conversations, sidebar, command palette, and thread details

- Open the local project chooser directly from the new conversation shortcut.
- Accept stationary sidebar clicks after small passive row shifts, and allow direct drag reordering of native thread details sections.
- Fold plain single-line `<details>` blocks in native history, and select recorded context window metrics by observed timestamp within the native session.
- Rank nearby palette message search terms higher and retain qualified snippets.

#### Approval safety, ACP, Pi, and Claude import

- Visually distinguish hidden control characters from literal text in approval cards.
- Fold optional single ACP choice companions into one unified question.
- Preserve the exact owned Pi retry lifecycle, and discover bounded Claude image-rich initial conversation history.

## 0.1.60

### 中文

#### 侧栏分组、时间线与历史导航

- 支持从侧栏命名分组直接发起限定作用域的本地会话。
- 会话时间线已滚动到顶部时，继续向上滚轮可自动加载更早的本地历史记录。
- 支持中键点击在主窗格中直接打开精确对应的本地历史子会话。
- 通过无障碍通道播报所属前台运行的启动与完成状态，并向自动化/无障碍工具暴露已收到会话折叠控件的展开与收起操作。
- 项目选择器按可见菜单顺序移动键盘焦点。

#### 检查器、EPUB 预览、Files 搜索与克隆

- 只读 EPUB 预览支持按章节选择单个 spine 章节阅读。
- Files 文件名搜索支持按精确本地目录前缀过滤，并支持按 `Tab` 键补全目录前缀。
- Files 内容搜索按「路径 + 行号」清晰命名结果项，支持按主查找快捷键聚焦当前活动搜索框，并在结果过期后重试当前查询。
- 显式请求定位的本地 diff 新增行自动居中展示；原生目录选择器支持自动建议克隆目标路径。

#### Markdown 渲染、输入框与模型选择器

- 已完成回复支持渲染纯文本多行 Setext 标题与独立 Markdown 分割线，并向无障碍工具暴露渲染后的原生 Markdown 标题。
- 复制折行的纯文本 Markdown 表格选区时保持各列单元格对齐。
- 在输入框中键入带语言标识的代码块围栏后按 `Enter` 自动补全闭合围栏。
- 在输入框中明确说明不兼容的已保存 Claude 与 Codex 模型版本原因；模型选择器支持在推理强度与速度控件间顺畅切换焦点。

#### 内置终端

- 内置终端跨自动折行与文本选区保持宽字符表情符号完整不撕裂。
- 切换回会话时自动恢复其所属的检查器终端状态。

### English

#### Sidebar groups, timeline, and history navigation

- Start scoped local conversations directly from sidebar named groups.
- Load earlier local conversation history on an upward mouse wheel scroll when already at the top of the timeline.
- Open an exact local historical child conversation in the main pane with middle click.
- Announce owned foreground run start and completion accessibly, and expose expand/collapse automation on received conversation disclosures.
- Move project picker keyboard focus in visible menu order.

#### Inspector, EPUB preview, Files search, and clone

- Select individual spine chapters in read-only EPUB previews.
- Filter Files names under an exact local directory prefix and complete scoped directory prefixes with `Tab`.
- Name Files content search results by path and line, focus the active Files search field on the primary Find shortcut, and retry the current query after its result becomes stale.
- Center explicitly requested local diff additions in view, and suggest a clone destination path from the native folder chooser.

#### Markdown rendering, composer, and model picker

- Render plain multiline Setext headings and standalone Markdown dividers in completed replies, and expose rendered Markdown headings to accessibility tools.
- Copy wrapped plain Markdown table selections with aligned cells.
- Complete typed language code fences automatically on composer `Enter`.
- Explain incompatible saved Claude and Codex model versions in the composer, and move model picker focus cleanly between reasoning and speed controls.

#### Integrated terminal

- Keep wide terminal emoticons intact across automatic line wraps and text selection.
- Restore the owned inspector terminal when returning to a conversation.

## 0.1.59

### 中文

#### 办公文档（XLSX / DOCX）、Mermaid 与检查器预览

- 新增本地 Excel（`.xlsx`）只读预览：支持读取并安全切换多张工作表，无时区偏移展示缓存日期，内置 ZIP、XML、行列与字符数安全上限。
- 深度增强本地 Word（`.docx`）只读预览：支持表格密集型报告按区段只读展示、十进制列表编号标记、安全白名单内部段解析、遇超长段落截断保留完整前序正文块。
- 独立的 Mermaid 标记文件支持切换查看只读源码；Files 图片预览展示原始像素尺寸。
- 检查器 Files Markdown 预览新增标题导航、单行/多行脚注导航，以及渲染态 Find 的鼠标点击导航。
- 检查器源码预览支持跨行精确选区复制与鼠标拖拽自动滚屏；临时文件标签页仅在物理重排时转为常驻，支持按原记录行号重开最近关闭的标签页，并在标签页溢出时分页而不移动新建按钮。
- Files 标题菜单支持显示外部文件位置；复制 Files 树路径失败时给出明确剪贴板错误提示；删除非活动导入主题时可从本地主题库移除。

#### Files 搜索、文件树与 Changes 变更审查

- 项目内容搜索全面升级：先应用本地 Git ignore 规则再匹配、按返回文件路径分组展示、高亮已验证命中片段、支持方向键导航、显示精确或下界总数，并检索完整有界源码行与裁剪预览。
- 文件名搜索支持扩展名筛选、花括号扩展名组、排除目录及刷新时保留先前目录；文件树在局部新增与无变化刷新时保持行挂载与状态，切换缓存目录仅更新可见子孙节点。
- Changes 面板支持单独查看已提交分支变更、按比较基准分别记录阅读位置、一键恢复默认比较基准、复制可见行精确 Review 评论、方向键操作文件跳转菜单、仅对当前显示文件批量展开/折叠，并在未追踪文件扫描完成前标记总数为未知、保留重复补丁片段折叠状态。

#### 侧栏命名分组、撤销体系与导航

- 侧栏「活跃」会话新增可选自定义命名分组：支持创建、重命名、解散分组（不删除会话）、记忆分组折叠状态（不持久化临时展开）以及方向键导航。
- 补全侧栏撤销（Undo）体系：支持批量结案（Settle）、普通休眠（Snooze）、被动与批量取消置顶、取消置顶休眠会话的精确受保护撤销（取消置顶撤销 5 秒后自动过期）。
- 支持将首个本地会话拖到空置顶架完成置顶；重排置顶拖拽预览时自动重新测量行高；原子持久化显式侧栏重开时间，并按最后一次人工输入排序「最近」会话及解决平局。
- 符号与字母项目图标支持自定义精确 RGB 颜色；命令面板更新时保持行稳定，对话起始页项目选择器支持过滤已注册项目并优先按前缀与模糊匹配排序项目目录。

#### 内置终端

- 每个终端窗格新增原生滚回滚动条滑块，支持按整页翻页滚动、带修饰键 `Home`/`End` 跳至历史首尾、全选已保留终端输出，以及从历史右键菜单跳转至终端输出。
- 改进终端渲染与编码：支持组合变音符保留在前序显示格中、按各自屏幕缓冲区应用默认前景色/背景色、CSI 解析期间正确执行 CR/LF。
- 增强终端多窗格与交互：支持按可见标题聚焦分屏终端窗格、在检查器终端分屏内循环焦点、关闭底部终端前确认、退出或关闭标签页后优先选中最近存活终端、支持恢复保留的辅助检查器终端。
- 改进 Linux/Windows 终端快捷键与路径识别：支持 Linux `Shift+Insert` 粘贴与 `Alt` 上下方向键、跨自动折行解析有界检出诊断、识别精确 Windows Node ESM 编译器栈帧、复制打印路径而不扩大文件访问权限。

#### 输入框、会话时间线、Markdown 与剪贴板

- 输入框与草稿体验：支持重开时恢复居中草稿工作区、新增独立无项目会话操作与快捷键、支持重映射新建会话快捷键与 `Mod+Alt+Space` 录入模型选择器、输入框显示当前 Plan 模式标签、`Tab`/右方向键采纳原生提示建议、防止长按 `Enter` 误发重复草稿、已关闭触发菜单打字时保持关闭、本地草稿编辑路径后退役旧提交。
- 输入框粘贴与列表编辑：支持显式快捷键及右键菜单粘贴纯文本、普通文本不再误粘为伴随 PNG、保留重复命名网页链接、支持 `Shift+Enter` 延续普通列表与有序列表、普通列表后粘贴多行正文，以及 `Tab` 补全字面 Unicode 目录前缀。
- 语音听写（Linux）：支持选择并记住本地 Linux 听写麦克风，按普通 `Escape` 取消所属听写。
- 会话时间线与 Markdown 渲染：支持渲染安全网页引用、按句子与排除代码的正文自动判定 RTL/LTR 方向、渲染删除线标记且不影响 Find 与原文复制、支持从选区复制完整标题与网页链接为 Markdown、复制相邻聊天表格单元格为富文本行及保留完整拖拽表格选区。
- 改进时间线交互与状态：支持浏览单条已发送消息中的已加载图片、点击修饰键在主窗格打开已完成子会话、展开实时工作日志时保持尾部跟随、回复结案后保持已展开 `<details>`、追踪嵌套引用保留两处本地历史间隙、展示独立可控的已记录会话诊断、仅在后续运行开始后折叠中断的工作日志、队列编辑暂存仅保留有效附件快照。

#### Pull Request、会话详情与提供方（OpenCode / ACP）

- Pull Request 列表支持保存、恢复、重命名、删除及无覆盖更新本地筛选视图，支持标签查询分组或语法（OR）与活动评论独立排序，在详情指示器中仅显示匹配的未关联开放分支 PR，折叠 PR 备注保留字面代码注释。
- 会话详情面板支持不重建控件直接重排各区段，并可一键恢复默认布局与找回缺失区段。
- OpenCode 与 ACP 改进：已确认 OpenCode 跟进消息显示显式排队操作、保留已停止问题的未发送自定义回答、保留仅含状态的 ACP 工具进度、优雅拒绝不支持的 ACP 表单；跨会话视图共享已关闭的本地提供方提示；支持在关联检出上禁用所选项目提供方；支持 `monospace` 界面字体别名、方向键切换已安装界面字体、对齐 Linux 侧栏与设置图标，以及禁用/恢复侧栏切换快捷键。

### English

#### Office documents (XLSX / DOCX), Mermaid, and Inspector previews

- Added bounded read-only local Excel (`.xlsx`) previews: switch across worksheets and display cached dates without timezone conversion, protected by strict ZIP, XML, row/column, and character limits.
- Enhanced local Word (`.docx`) previews: read-only section previews for table-heavy reports, decimal list markers, allowlisted internal section resolution, and clean prefix truncation before overlong paragraphs.
- Added read-only source view for standalone Mermaid markup, and display original pixel dimensions in Files image previews.
- Added heading navigation, single/multiline footnote navigation, and pointer navigation for rendered Markdown Find in Files previews.
- Support exact cross-line selection copy and drag autoscroll in source previews; promote temporary Files tabs only on physical reorder, reopen closed tabs at their captured source line, and page clipped inspector tabs without shifting the Add button.
- Show external file locations in the Files title menu, explain clipboard copy failures clearly, and allow removing inactive imported editor themes from the local library.

#### Files search, file tree, and Changes review

- Upgraded project content search: apply local Git ignore rules before matching, group hits by file path, highlight verified matches, navigate results with arrow keys, show exact or lower-bound totals, and search full bounded source lines with clipped previews.
- Enhanced filename search with extension filters, brace extension groups, literal excluded folders, and retained directories across refreshes; keep Files rows mounted across unchanged refreshes and localized additions, updating only visible descendants when toggling cached folders.
- Enhanced Changes review: show committed branch changes separately, maintain per-baseline reading positions with one-click default reset, copy exact visible line reviews, navigate the file jump menu with arrow keys, toggle disclosures only for shown files, mark totals unknown until untracked discovery finishes, and keep disclosures across repeated patch occurrences.

#### Sidebar named groups, Undo, and navigation

- Added opt-in named groups for local Active conversations: create, rename, dissolve without deleting conversations, remember fold states without persisting temporary reveals, and navigate with arrow keys.
- Added guarded Undo for bulk sidebar settle, ordinary snooze, passive and batch unpin (expiring after 5 seconds), and unpinning snoozed conversations.
- Pin the first local conversation by dropping onto the empty shelf, remeasure drag previews on row resize, persist explicit sidebar reopen timestamps atomically, and rank eligible Recent conversations by last human input.
- Support custom exact RGB colors for symbol and monogram project icons, keep command palette rows stable during updates, filter registered projects in the conversation start picker, and rank project folder suggestions by prefix and fuzzy match.

#### Integrated terminal

- Added a native scrollback thumb per terminal pane, full-page scrollback paging, modified `Home`/`End` endpoint jumps, select-all retained output, and jumping to output from the history context menu.
- Improved terminal emulation: keep combining accents in the preceding display cell, apply program default colors per screen buffer, and execute CR/LF during CSI parsing.
- Improved multi-pane workflows: focus split panes by visible title, cycle focus within inspector terminal splits, confirm closing the bottom terminal from its toolbar, select the nearest live terminal on exit/close, and reveal retained secondary inspector terminals.
- Improved Linux/Windows terminal input and links: Linux `Shift+Insert` paste and `Alt` vertical arrows, soft-wrapped checkout diagnostics, Windows Node ESM compiler frame recognition, and copying printed paths without widening file access.

#### Composer, timeline, Markdown, and clipboard

- Composer and draft workflows: restore centered draft workspace on reopen, independent no-project conversation action/shortcut, remappable new-conversation shortcut and `Mod+Alt+Space` model picker binding, active Plan mode label, `Tab`/Right prompt suggestion fill, held-Enter duplicate send guard, staying closed on dismissed triggers, and retiring submissions after path edits.
- Paste and Markdown editing: explicit plain-text paste shortcut and context menu, pasting prose instead of companion PNGs, retaining repeated named web links, `Shift+Enter` ordinary bullet and ordered list continuation, multiline prose paste after list items, and `Tab` completion for literal Unicode folder prefixes.
- Linux dictation: choose and remember a local Linux microphone, and cancel owned dictation on plain `Escape`.
- Timeline and Markdown rendering: render safe web references in completed replies, sentence/prose-based RTL/LTR direction, authored strikethrough without affecting Find or raw copy, copy whole assistant headings and rendered links as Markdown, and copy complete adjacent/dragged chat table selections as rich rows.
- Timeline stability: browse loaded images from a sent message, open completed child conversations in the main pane with modified click, preserve tail follow when expanding live work logs, keep expanded `<details>` open on settle, keep two local history gaps across nested citations, display independently controlled thread diagnostics, fold interrupted work logs only after a later run starts, and stash queued edits with retained attachment snapshots.

#### Pull requests, thread details, and providers (OpenCode / ACP)

- Save, restore, rename, remove, and safely update local pull request filter views; match grouped OR alternatives in PR label queries, sort PR activity comments independently, show only matching unlinked open branch PRs in details, and preserve literal code comments in collapsed PR remarks.
- Reorder native thread details sections without rebuilding controls and restore defaults or missing sections in one action.
- OpenCode and ACP improvements: explicit queue action for confirmed OpenCode follow-ups, preserve unsent custom answers from stopped questions, retain status-only ACP tool progress, decline unsupported ACP forms; share dismissed provider notices across views, disable providers on owned linked checkouts, support the `monospace` interface font alias with arrow-key font navigation, align Linux sidebar/settings glyphs, and allow disabling/restoring the sidebar toggle shortcut.

## 0.1.58

### 中文

#### 检查器、主题导入与计划预览

- 支持在单次有序操作中批量关闭所有干净的所属检查器标签页，并按顺序记录到可重开关闭历史中。
- 本地 VS Code 编辑器画布主题导入支持经过严格白名单校验的 `type` 与 `editor.foreground` 元数据字段。
- 仅在折叠态计划预览（Plan Preview）中显示惰性匹配的代码块围栏闭合行。
- 精确支持打开文件名本身包含 `:数字` 后缀的已记录 Linux 文件芯片，避免被误判为行号引用。

#### 工作日志与命令高亮

- 仅对完整闭合的字面 Python here-document 正文应用 Python 语法高亮。
- 跳过支持的前导字面重定向，准确标注工作日志中的实际运行命令。
- 在工作日志中展示 Windows 命令包装器的字面正文内容。

#### 内置终端

- macOS 内置终端根据实际主屏与备屏（alt-screen）模式精确选择 `Option` / `Command` 水平方向键的发送字节序列。

### English

#### Inspector, theme import, and plan preview

- Close all clean owned inspector tabs in one ordered operation while recording them in reopen history.
- Accept narrowly validated VS Code `type` and `editor.foreground` canvas appearance metadata when importing local editor themes.
- Show an inert matching fence closer only inside collapsed plan previews.
- Open exact recorded Linux file chip names containing a numeric `:digits` suffix without confusing them with line references.

#### Work logs and command highlighting

- Highlight only closed literal Python here-document bodies in shell command work logs.
- Label running commands accurately after supported leading literal redirections.
- Display literal Windows command wrapper bodies in work logs.

#### Integrated terminal

- Select macOS `Option` / `Command` horizontal cursor key byte sequences according to the actual primary or alternate terminal screen mode.

## 0.1.57

### 中文

#### 输入框历史与提供方探测

- 本地 OpenCode CLI 检测补充上报 CLI 版本号（不触发额外远程 SSH 调用，探测失败或超时不影响已就绪状态）。
- 回溯已发送的输入框提示词历史时恢复尾随 token 空格，便于继续输入。
- 从输入框提示词历史中排除定时任务触发的轮次（兼容新旧记录格式）。

#### 内置终端与文件预览

- 仅在终端选中文本内容未发生变化时保留当前选区，避免重绘或滚屏后选区错位。
- Linux 内置终端分离 `Insert` 复制操作与带修饰键的 `Insert` 终端输入路由。
- 分隔符文件预览统一匹配并显示文件字节大小标签。

#### 后台通知与审批

- 休眠会话完成时静音完成提示，同时不隐藏新到达的审批请求。
- 不再重放更早的后台会话完成无障碍播报。

### English

#### Composer history and provider detection

- Report the local OpenCode CLI version during detection without adding remote SSH calls or demoting readiness on timeout/failure.
- Restore trailing token spacing when recalling a sent prompt from composer history.
- Exclude scheduled task turns (both current and legacy records) from composer prompt history.

#### Integrated terminal and file preview

- Preserve terminal selection only while the selected text remains unchanged across redraws.
- Route Linux terminal `Insert` copy and modified `Insert` input separately.
- Match standard file byte size labels in delimited file previews.

#### Background notifications and approvals

- Mute completion notifications for snoozed conversations without hiding new approval requests.
- Avoid replaying older background completion accessibility announcements.

## 0.1.56

### 中文

#### OpenCode ACP 表单与搜索预览

- 全面增强 OpenCode ACP 原生表单：支持 `number`/`integer` 数值输入字段，允许跳过带正最小项数的可选数组，精确区分省略与显式选择并保留归一化空文本回答，同时使相同标题的单选与多选项各自独立绑定原始值。
- OpenCode grep 工具完成后在工作日志中展示有界、惰性的匹配分组与高亮预览。

#### 命令面板、文件浏览、引用与快捷键

- 实时切换命令面板模式时不携带上一模式的陈旧选项；忽略长按快捷键重复触发并正确注销已卸载的命令面板。
- 在检查器「文件」预览中支持直接浏览已加载的同目录工作区兄弟文件。
- 支持将所属的字面差异（diff）文件行范围附加到审查草稿中；同一草稿内自动对新增本地会话引用去重。
- 通过所属引用跳转导航后精确聚焦对应的已挂载回复；输入框内支持使用已配置的会话导航快捷键。

#### 本地项目与 Claude 会话导入

- 项目会话导入自动过滤不存在的本地工作目录以及常规 T3 worktree 沙箱目录，并默认预选近期项目而不覆盖用户已有勾选。
- 增强 Claude 本地会话导入：保留已回答的裸命令、规范化输入命令历史，并在有界导入中始终保留初始用户请求。

#### 剪贴板、Pull Request 关联与 Windows 终端

- 输入框粘贴时准确区分剪贴板中的单个本地 PDF 文件与普通文本内容。
- 将裸 `#issue` 引用准确关联到当前观测到的 Pull Request 所属仓库。
- 修复 Windows 内置终端相对路径诊断信息的精确跨度识别。

### English

#### OpenCode ACP forms and search output

- Enhanced OpenCode ACP native forms: accept `number`/`integer` fields, allow skipping optional arrays with positive `minItems`, preserve omitted vs. explicit choices and normalized empty text answers, and keep same-title single and multi-select choices independently bound to their raw values.
- Display bounded inert match groups with highlights in completed OpenCode grep work logs.

#### Command palette, file browsing, citations, and shortcuts

- Replace live command palette intent without carrying over stale choices; ignore held palette shortcut repeats and cleanly retire detached palettes.
- Browse loaded workspace sibling files directly from Files previews.
- Attach owned literal diff file line ranges to review drafts, and deduplicate fresh native local thread references within the same draft.
- Focus the exact mounted reply after owned citation navigation, and honor configured thread navigation shortcuts inside the owned composer.

#### Local project and Claude session import

- Omit missing local working directories and exclude conventional T3 worktree sandboxes from local project session import, while preselecting eligible recent projects without overwriting user choices.
- Improved Claude local session import: preserve answered bare commands, normalize typed command history, and keep the initial Claude request in capped imports.

#### Clipboard, pull request links, and Windows terminal

- Distinguish a sole local PDF file on the clipboard from ordinary composer text paste.
- Link bare `#issue` references to the observed pull request repository.
- Keep Windows relative terminal diagnostic spans exact.

## 0.1.55

### 中文

#### 检查器、DOCX 预览、文件树与变更审查

- 原生 DOCX 预览支持按可见态安全渲染内嵌 PNG 图片；当文档暂时不可用时标记状态而不丢弃上次有效渲染结果。
- 本地只读源文件发生安全追加写入后自动刷新可见源码预览。
- 支持通过键盘快捷键按顺序重新打开已关闭的本地检查器标签页；侧聊重开快捷键自动跳过已明确拒绝的侧聊。
- 「文件」树刷新期间保持已加载目录的上限预算，不重置超预算目录。
- 重新展示「变更」视图后恢复未保存的本地差异块（hunk）备注；选中提交的差异审查严格限定在所选文件范围内。

#### 项目搜索、文件名搜索与消息搜索

- 防止单个高密度匹配文件独占项目内容搜索结果；字面项目内容搜索新增前导扩展名过滤，并准确匹配输入的 Unicode 大写字符。
- 有界非 UTF-8 遗留编码源码搜索保留原始字节偏移量。
- 支持使用键盘导航挂起中的文件名搜索结果；已保存消息搜索支持识别驼峰命名（camelCase）词首边界。

#### Git、Pull Request、工作树与终端

- 在已验证仓库范围内解析 Pull Request 编号；展开所属缺失 PR 评论时不抢占当前焦点。
- Git 索引被锁定时给出清晰提示且不暴露本地路径；内置终端成对引号路径识别不扩大文件访问边界。
- 未批准工作树发送保持可取消；定时任务保留工作树引用并解析默认值；移除单个本地检出前预览影响范围；工作区关闭时撤销托管目录创建。

#### 会话、侧栏、审批、休眠与快捷键

- 支持选择所属助手消息段落添加引用评论；侧栏新建会话按钮支持选择目标项目。
- 新增可选快捷键从输入框直接打开用量（Usage）面板。
- 通过无障碍通道播报后台会话活动，并对不同的委派子代理审批请求去重播报一次；支持休眠仍处于挂起状态的本地输入请求。

### English

#### Inspector, DOCX preview, Files tree, and Changes review

- Render bounded embedded PNGs in native DOCX previews with visibility-scoped bitmap ownership, and mark unavailable DOCX previews without discarding the last good render.
- Refresh visible read-only source previews automatically after safe local appends.
- Reopen closed local inspector tabs from the keyboard in order, and skip definitively denied side chats on the reopen shortcut.
- Preserve the loaded folder limit during Files tree refreshes.
- Restore unsaved local hunk notes after revealing Changes, and keep selected-commit review scoped to the selected file.

#### Project search, file-name search, and message search

- Keep dense files from monopolizing project content search, support leading extension filters in literal project searches, and match typed Unicode capitals accurately.
- Search bounded legacy non-UTF-8 source bytes without losing raw offsets.
- Navigate pending file-name search results via keyboard, and recognize camelCase word starts in saved message search.

#### Git, pull requests, worktrees, and terminal

- Resolve pull request numbers within the verified repository, and reveal owned missing PR comments without stealing focus.
- Explain locked Git index errors without exposing local paths, and pair terminal path quotes without widening file access.
- Keep unapproved worktree sends cancellable, preserve scheduled worktree refs and resolve their defaults, preview single checkout removal scope, and revoke managed folder creation when the workspace closes.

#### Conversations, sidebar, approvals, snooze, and shortcuts

- Choose an owned assistant passage for a citation comment, and pick the target project from the sidebar new-conversation button.
- Added an opt-in shortcut to open Usage from the composer.
- Announce background conversation activity accessibly and announce distinct delegated-child approval requests once; allow snoozing an exact still-pending local input request.

## 0.1.54

### 中文

#### 检查器、预览、搜索、主题与工作流

- 项目文件内容搜索新增有界正则表达式模式，并支持 IME 安全的 `Enter` 打开首条匹配结果。
- 已挂载的本地 DOCX 文档发生有界替换后支持安全自动刷新。
- 检查器「文件」中的 PNG 图片预览自动适应检查器视口宽度；从已查看图片卡片可按顺序打开只读图片画廊。
- 渲染后的本地 Markdown 预览支持全选并精确复制完整源码；渲染态代码块选区复制保留常规引用标记。
- 支持导入本地 JSONC 编辑器画布配色主题。
- 聚焦本地工作流草稿时支持按 `Cmd/Ctrl+S` 保存。
- 折叠态 Pull Request 摘要评论展示惰性纯文本摘录。

#### 输入框、排队编辑、引用评论与语音听写

- 排队消息编辑显式保存时正确移除已删除的所属附件，并在保存后恢复原主输入框焦点。
- 回溯历史提示词时仅还原原始撰写文本，不再附带已脱离的上下文标签。
- 原生引用评论支持按普通 `Enter` 或点击外部区域保存，并支持在空评论框中直接发送已有引用草稿。
- 正确处理本地语音听写启动过程中的重复长按操作。

#### 会话时间线、工作日志与查找

- 展开态工作日志支持展示字面 Bash 与完整脱敏 Zsh 命令正文，将 shell 查找命令从运行程序标签中过滤，并精确标注预览浏览器别名。
- 会话内查找（Find）自动重锚定至当前可见匹配项。
- 支持关闭当前所属的失败轮次提示条，且不遮挡后续新的失败通知。
- 终端 grep 路径点击优先打开完整路径再进行前缀回退。

#### 侧栏、命令面板、项目与 Git 操作

- 支持根据项目标题创建私有本地托管项目目录（Linux x64）。
- 项目快捷操作输出支持按字节有界截断并明确报告截断状态。
- 选中文件提交被本地安全检查拒绝后保留已填写的提交说明与输入。
- 持久化桌面侧栏显式显隐状态；侧栏会话标题原生双击重命名后保持输入框焦点。
- 宽屏新建会话草稿页面展示项目详情；命令面板支持从项目结果直接打开最新会话、展示完整本地项目路径（不索引主目录前缀），并为显式关联的 Pull Request 展示被动状态。

### English

#### Inspector, previews, search, themes, and workflows

- Added bounded regex mode to project content search and IME-safe `Enter` to open the first result.
- Refresh mounted DOCX previews automatically after bounded safe local replacements.
- Fit native Files PNG previews to the inspector viewport, and open ordered read-only image galleries from viewed image cards.
- Support copying the exact whole source from rendered local Markdown previews, and preserve ordinary quote markers across rendered code selections.
- Added importing local JSONC editor canvas themes.
- Save focused local workflow drafts with `Cmd/Ctrl+S`.
- Display inert plain-text excerpts for collapsed Pull Request summary comments.

#### Composer, queued edits, citation comments, and dictation

- Remove owned attachments from queued edits on explicit Save and restore focus to the owning main composer afterward.
- Recall authored prompt history without detached context chips.
- Save native citation comments on plain `Enter` or a plain outside press, and allow sending an existing owned citation draft from an empty comment field.
- Handle repeated hold events cleanly during local dictation startup.

#### Timeline, work logs, and conversation Find

- Display literal Bash and intact redacted Zsh bodies in expanded work logs, keep shell lookups out of running program labels, and label exact preview browser aliases.
- Reanchor open conversation Find to the currently visible occurrence.
- Dismiss owned failed turn notices without hiding subsequent failures.
- Open complete terminal grep paths before falling back to prefix matches.

#### Sidebar, command palette, projects, and Git actions

- Create a private managed local project folder from a title (Linux x64).
- Report byte-bounded truncation for project action output.
- Retain reviewed selected-file commit inputs after safe local rejections.
- Persist explicit desktop sidebar visibility across remounts, and keep sidebar title edit focus after native double-click.
- Show project details on wide new conversation drafts; in the command palette, open the latest listed conversation from project results, display full local project paths without indexing home prefixes, and show passive status for explicitly linked pull requests.

## 0.1.53

### 中文

#### 检查器、文档预览、文件树与 Git 详情

- 支持在检查器中将常见 Word（`.docx`）文档预览为有界只读文本（复用安全 ZIP 解析并禁用 XML DTD 与外部解析器，严格限制体积、节点数与字符数）。
- 支持在设置中开启后自动渲染大体积 Markdown 预览。
- 「文件」树读取目录时显示所属加载状态；再次主动展开先前不可用的目录时自动重试读取。
- 「文件」树中已有的路径提示支持直接选中与复制。
- Git 详情面板改用轻量工作区变更摘要，降低大仓库刷新开销。

#### 内置终端

- 支持按需启用并对重复事件去重的本地终端鼠标报告。
- 响应终端 OSC 背景色查询时准确回报当前实际绘制的终端背景色。
- 识别终端输出中被强调符号包裹的 `http(s)` 网页链接。

#### 侧栏、Pull Request 与会话评论

- 被动结案（Settle）后执行撤销时，精确恢复会话原有的置顶排序位置与休眠设置。
- 跨本地窗口持久保存并复用侧栏最近会话搜索历史；重新打开侧栏时自动定位当前活跃会话。
- 已加载的 Pull Request 列表支持按带引号标签与排除标签语法过滤。
- 源消息视图卸载后仍保留待提交的助手引用评论草稿。

### English

#### Inspector, document preview, Files tree, and Git Details

- Preview ordinary Word (`.docx`) documents as bounded read-only text (reusing strict ZIP validation with DTD/resolver disabled and explicit archive, XML node, and character limits).
- Automatically render opted-in large Markdown previews via Settings.
- Show an owned loading state while the Files tree reads a folder, and retry unavailable folders on deliberate re-expansion.
- Make the existing Files path hint selectable and copyable.
- Keep Git Details on a lightweight workspace change summary to reduce refresh overhead.

#### Integrated terminal

- Deduplicate opt-in local terminal mouse reports.
- Report the actual painted terminal background color to OSC background queries.
- Recognize emphasis-wrapped `http(s)` web URLs in terminal output.

#### Sidebar, pull requests, and conversation comments

- Restore exact pinned placement and snooze state when undoing a passive Settle.
- Persist recent sidebar conversation searches across local windows, and reveal the active conversation after reopening the sidebar.
- Filter loaded pull requests by quoted and excluded labels.
- Keep pending assistant quote comments intact across source view unmount.

## 0.1.52

### 中文

#### 检查器、文件树、搜索与变更审查

- 前序内容发生编辑后自动重定位源码行范围 Review，使其持续附着在原目标代码范围上。
- 观测磁盘上的干净文本文件修订并自动刷新，同时不保留多余的撤销历史。
- 当单个目录子树被删除时，原地裁剪「文件」树中的已移除分支，不重置其余存活行的展开与选中状态。
- 在「文件」树模糊搜索结果中高亮匹配的文件名与路径字符。
- 「变更」面板跳转列表（Changes Jump）支持可选目录折叠。

#### 会话时间线、语法高亮、选择与剪贴板

- TypeScript 代码块流式输出时复用已稳定前缀的词法分析结果，减少长代码块实时高亮的重复计算。
- 跨列表项选中复制时同时保留纯文本列表标记与语义化 HTML。
- 支持从行内代码（inline code）中精确复制局部选中文本。
- 同块会话内查找（Find）在包含原始 CRLF 换行的文本中准确高亮匹配位置。
- 轮次执行失败时保持未决的尾随命令条目可见，便于定位失败原因。

#### 输入框、侧栏、Git 与语音词典

- 支持在设置中为输入框提交快捷键配置作用域重映射。
- 语音词典的术语与别名完整保留标点符号。
- 侧栏支持将「活跃（Active）」会话拖入「已结案（Settled）」分组。
- 新建本地特性分支时自动建议防命名冲突的分支名称；精确展示上游仓库与独立 Fork 仓库身份。

### English

#### Inspector, Files tree, search, and Changes review

- Automatically relocate scoped source range reviews after preceding edits so notes stay attached to their target lines.
- Observe clean external inspector text revisions without retaining stale undo history.
- Prune a single removed Files subtree in place without resetting surviving rows.
- Highlight fuzzy file name and path matches in Files search results.
- Added optional folder collapse to the Changes Jump list.

#### Timeline, syntax highlighting, selection, and clipboard

- Reuse exact lexical work for stable prefixes during TypeScript streaming syntax highlights.
- Preserve plain list markers and semantic HTML when copying across Markdown list selections.
- Support copying exact partial selections from inline code spans.
- Highlight same-block Find matches accurately across original CRLF line endings.
- Keep unresolved trailing commands visible on failed turns.

#### Composer, sidebar, Git, and voice dictionary

- Allow scoped composer submission shortcut remaps in Settings.
- Preserve punctuation in voice dictionary terms and aliases.
- Insert Active conversations into the Settled shelf via drag-and-drop in the sidebar.
- Suggest collision-safe local feature branch names, and display exact upstream and distinct fork repository identities.

## 0.1.51

### 中文

#### 检查器、文件树、搜索与变更审查

- 检查器「文件」面板新增项目级文件内容搜索（Linux 原生句柄相对安全扫描器，严格校验挂载边界、路径安全及扫描体积上限）。
- 检查器支持保持临时文件标签页打开，并在保存挂起的文本编辑后可靠完成标签页关闭。
- 源码预览支持按选定行范围添加行级 Review 备注。
- 支持在「文件」树中一键定位当前预览的源文件，并对截断的已记录编辑保留只读预览。
- 「变更」面板将差异正文延迟渲染至可见视口，显著改善大变更集的渲染与滚动流畅度。

#### 会话、草稿派发、时间线与侧栏

- 支持使用 `Cmd/Ctrl+Alt+Enter` 后台原子派发本地项目草稿，在单次本地事务内完成草稿消费、会话创建与消息入队。
- 支持将显式审查确认后的会话文本附加到当前草稿中。
- 侧栏支持将已结案（Settled）会话直接拖入「活跃」区域以恢复活跃。
- 在当前时间线中通过无障碍实时区域播报已完成的所属助手回复；被动滚动预算重置时自动重试计划卡片锚点定位。
- 从关联工作树返回主分支时复用已有的主工作区上下文。

#### 外观排版、内置终端与项目设置

- 聊天代码块与内置终端的字号支持跟随设置中选择的基准字号联动缩放。
- 内置终端中因行宽自动折行的打印 `http(s)` 网页链接保持完整可识别与可点击。
- 为新建的项目快捷操作自动分配可读 ID。

### English

#### Inspector, Files tree, search, and Changes review

- Added project file content search in the Files panel (backed on Linux by a handle-relative native scanner with strict mount-boundary, path, and size limits).
- Keep temporary inspector file tabs open and reliably finish closing tabs after saving pending text edits.
- Added scoped line review notes to read-only source previews.
- Reveal the currently previewed source file in the Files tree, and preserve read-only previews of truncated recorded edits.
- Defer Changes diff bodies to the visible viewport to improve rendering performance on large diffs.

#### Conversations, draft dispatch, timeline, and sidebar

- Dispatch local project drafts in the background with `Cmd/Ctrl+Alt+Enter`, atomically consuming the draft, creating the thread, and queuing the prompt.
- Attach explicitly reviewed conversation text to an active composer draft.
- Restore settled conversations in the sidebar by dragging them into Active.
- Announce completed owned assistant replies in the current timeline via an accessibility live region, and retry plan-card anchoring when the passive scroll budget resets.
- Reuse the existing main workspace when returning from a linked worktree.

#### Typography, integrated terminal, and project settings

- Let chat code blocks and integrated terminal typography scale with the chosen base font size in Settings.
- Keep printed terminal `http(s)` URLs clickable across automatic soft wraps.
- Assign human-readable IDs to newly created project actions.

## 0.1.50

### 中文

#### 检查器、ZIP 归档预览与文件树

- 支持在检查器中以紧凑、可搜索的目录树浏览本地 ZIP 归档文件（支持单链目录折叠、实时过滤，并内置中央目录结构、CRC32、路径与重叠区间安全校验）。
- 合并本地文件树刷新期间保留用户已展开的目录状态，避免频繁刷新导致目录折叠。
- 检查器「文件」搜索对有界非 UTF-8 编码文本文件保留准确的行号与匹配范围。

#### 输入框、附件与草稿 PNG 标注

- 草稿 PNG 图片标注支持使用 `Cmd/Ctrl+Z` 撤销上一笔，并完善绘制指针追踪与撤销清空后的按钮焦点恢复。
- 草稿 PNG 图片标注新增文本标签绘制，支持在输入过程中实时切换标签颜色。
- 附加超大本地文件时提供插入本地路径引用的选项，避免直接被体积上限阻断。
- 纯图片首条消息自动生成会话标题，同时保持原始消息载荷不变。

#### 内置终端、工作区焦点与执行环境

- 内置终端支持在源码诊断位置旁识别并打开精确打印的 `http(s)` 网页链接，自动排除含凭据或可能被行尾折断的链接。
- 支持置顶已配置的执行环境设备，并在操作时不移动当前已打开的菜单。
- 关闭检查器面板时自动恢复原所属输入框焦点；当当前聚焦的工作区操作控件消失时自动回收工作区键盘焦点。

### English

#### Inspector, ZIP archive preview, and Files tree

- Browse local ZIP archives in a compact, searchable archive tree in the Inspector (with single-child path folding, live filtering, and strict central directory, CRC32, path, and overlap validation).
- Retain expanded Files directories across coalesced local file tree refreshes.
- Preserve Files search match ranges for bounded non-UTF-8 text files.

#### Composer, attachments, and draft PNG annotations

- Undo the last draft PNG annotation stroke with `Cmd/Ctrl+Z`, with improved pointer tracking and toolbar focus restoration.
- Added text labels to draft PNG annotations with live recoloring while typing.
- Offer local path references when importing oversized composer attachments.
- Automatically title an image-only first message without altering its payload.

#### Integrated terminal, workspace focus, and execution environments

- Open exact printed `http(s)` web links alongside source locations in the native terminal, rejecting links with embedded credentials or ambiguous line-end wraps.
- Pin configured execution devices in the menu without shifting an already-open menu.
- Restore the originating composer focus when closing the Inspector, and recover workspace focus when an owned action control disappears.

## 0.1.49

### 中文

#### 输入框、附件标注、@ 引用与侧聊

- 发送前支持在图片预览窗口中对草稿 PNG 附件进行涂鸦绘制与擦除标注（带像素尺寸、笔画数与文件大小安全上限）。
- 输入框 `@` 补全菜单新增模型引用与已注册本地项目目录引用；在输入框与会话记录中完整保留带方括号的模型变体名称。
- 输入框选中文本后支持一键包裹行内代码并保持原选区；手写闭合代码块围栏后按回车直接开始正文而非误提交消息。
- 本地语音听写结果精确插入到原所属输入框光标位置；支持将 Codex 模板内容追加到当前所属输入框草稿。
- 侧聊（Side Chat）的模型与推理强度选择器保持独立；打开侧聊时自动聚焦到侧聊输入框，并将 `F6` 焦点循环保持在侧聊控件范围内。

#### 会话时间线、引用与文本选择

- 助手流式输出更新时，在文本无歧义变化的情况下保持当前已聚焦的文本选区。
- 支持带上下文复制助手回复引用，并仅在对应已加载回复中重新选中定位；在可拖拽的本地文件引用芯片旁保持整行聊天文本选择能力。
- 复制聊天表格为 PNG 时按可见区域宽度自动换行单元格内容。
- 仅在当前活动的本地检查器中打开已记录的编辑器文件链接；仅在已授权的本地会话记录中打开托管的 T3 会话链接。

#### Changes 变更审查、文件树与 Git

- 源码优先的「变更」列表按文件 import 依赖关系及对应测试文件智能排序。
- 「变更」视图支持在差异块（hunks）之间内联展开已校验的未改动上下文行，并对超长差异行进行有界截断展示同时保留完整原文与精确复制。
- 支持独立审查已记录的编辑步骤并仅打开其精确引用的项目文件；在 Codex 实时编辑期间保持「变更」中已选中文件项直至写入完成。
- 本地重命名文件的「变更」视图支持分别打开精确的旧版与新版完整文件内容，并补全未暂存重命名的工作区差异。
- 文件树异步遵循所属本地仓库的 Git ignore 归属规则，准确置灰被忽略文件。
- 合并排队中的 Git 详情刷新请求且避免复用陈旧结果；选择已检出分支时直接打开对应已有会话，无需切换 Git 分支。

#### 侧栏、工作区导航、快捷键与提供方配置

- 侧栏支持批量休眠所选本地会话（撤销时仅还原各自唤醒时间），并支持保存与复用自定义休眠预设；支持将置顶本地会话拖入「活跃」区域以取消置顶。
- 同一侧栏搜索刷新期间保持消息搜索结果的顺序与目标稳定。
- 支持按 `F6` 在原生工作区各主要区域间循环切换键盘焦点；从侧栏键盘导航进入 Pull Request 面板后自动聚焦 PR 列表。
- 在 macOS 上聚焦内置终端时仍保留 `Cmd+B` 切换侧栏快捷键；命令面板快捷键支持尊重可编辑焦点；「新增面板」快捷键兼容拉丁与非拉丁键盘布局。
- 新建会话选择执行环境时默认采用目标工作区的默认环境；支持为每个 Claude 实例单独配置自动压缩窗口（`CLAUDE_CODE_AUTO_COMPACT_WINDOW`）。

### English

#### Composer, image annotations, @ mentions, and side chat

- Draw and erase annotations on owned draft PNG attachments inside the image preview window before sending (with pixel, stroke, and output size bounds).
- Offer model references and registered local project folders in the composer `@` menu, and keep bracketed model variants intact across the composer and transcript.
- Wrap selected composer text in inline code without losing the selection, and start prose instead of submitting after a handwritten code fence.
- Insert local dictation at the original owned composer caret, and append Codex templates to the owned composer draft.
- Keep the side chat model and reasoning picker independent; focus owned side chat on open and keep `F6` focus cycling within its controls.

#### Timeline, citations, and text selection

- Preserve a focused live assistant text selection across unambiguous streaming updates.
- Copy assistant quotes with context and reselect them only within their loaded reply, and preserve whole-line chat selection beside draggable local citation chips.
- Wrap native chat table cells within the visible lane when copying tables as PNG.
- Follow recorded editor file links only in the active local Inspector, and open hosted T3 thread links only in authorized local transcripts.

#### Changes review, Files tree, and Git

- Order source-first Changes by imports and the tests covering them.
- Expand verified unchanged context inline between Changes hunks, and bound long hunk lines for display while preserving exact source and copy.
- Review recorded edits separately while opening only their exact referenced project file, and keep the selected live Codex edit in Changes until its file item completes.
- Open exact old and new full file versions for local renamed Changes files, and complete native workspace diffs with exact unstaged renames.
- Respect Git ignore ownership asynchronously in the Files tree.
- Coalesce queued Git Details reads without reusing stale results, and open the existing conversation for an already checked-out branch without switching Git.

#### Sidebar, workspace navigation, shortcuts, and provider settings

- Bulk-snooze selected local conversations with per-conversation wake-time undo, save and reuse custom snooze presets from the sidebar, and unpin local conversations by dragging them into Active.
- Keep sidebar message search targets stable while the same search refreshes.
- Cycle keyboard focus through the native workspace with `F6`, and focus the pull request list after keyboard navigation from the sidebar.
- Keep `Cmd+B` sidebar toggling in a focused macOS terminal, allow the command palette shortcut to respect editable focus, and honor advertised Add Panel shortcuts on Latin and non-Latin keyboard layouts.
- Use the destination workspace default when choosing a new thread environment, and configure a per-instance Claude auto-compact window (`CLAUDE_CODE_AUTO_COMPACT_WINDOW`).

## 0.1.48

### 中文

#### 输入框、待发送队列与 Markdown

- 在输入框上方展示可操作的待发送队列消息，支持对队列中的消息直接引导发送、编辑或删除，并在本地持久化事务中校验发送顺序与当前运行状态。
- 队列引导被智能体拒绝时明确提示且不改动当前草稿；重试引导成功后自动清除先前的拒绝提示。
- 在 Markdown 未勾选任务列表项的文本开头按回车拆分时，自动延续生成未勾选任务项。
- 流式输出 Markdown `<details>` 折叠块时，在闭合标签到达之前即可折叠渲染，避免流式过程中大段内容闪现。

#### 检查器、文件树、搜索与预览

- 只读源码预览的页内查找支持 `Enter` / `Shift+Enter` 在全部匹配项间循环跳转，同时显示匹配序号与总数（含 IME 预编辑守卫与无障碍播报）。
- 文件标题右键复制 Review 评论改为限制**选中行跨度**（最多 200 行）而非限制整文件总行数，大文件同样可用并在弹窗内提示最大可选行数。
- 文件树刷新或切换搜索结果时自动保持匹配节点的选中状态；聚焦文件名筛选框时按 `Escape` 可快速清空筛选。
- 完善原生文件树搜索反馈：结果达到上限被截断时提示缩小范围；明确区分「正在搜索文件…」与「没有匹配的文件。」；当搜索根目录不可用时提供一键重试按钮。
- 检查器文件正则搜索完整支持「区分大小写」与「全词匹配」选项，并正确处理标点符号与 Unicode 词边界。

#### 侧栏、项目与分支选择器

- 侧栏将已休眠（Snoozed）的会话按唤醒时间分组展示。
- 在数据库写事务层拦截跨窗口重复注册同一本地项目目录，同时保留远程项目同名路径的合法性。
- 忽略对侧栏当前已激活会话的重复激活操作，减少不必要的状态重置。
- 分支选择器支持使用含空格的查询词匹配已有的本地和远程分支。

#### 内置终端

- 终端括号粘贴（Bracketed Paste）在写入前等待已持有的启动输入排空，严格保持启动输入与粘贴内容的先后顺序。
- 当终端括号粘贴的起始序列已发出但未正常闭合时，准确报告投递状态不确定，避免误判为未写入。

### English

#### Composer, pending message queue, and Markdown

- Display actionable pending queued messages above the composer, supporting direct steering/sending, editing, and removal with transactional ordering and startup-fence checks.
- Report rejected queued follow-up steers clearly without touching active drafts, and clear stale rejection notices after a successful retry.
- Continue unchecked Markdown task items when splitting at the start of a task item's text.
- Fold streamed Markdown `<details>` disclosures before the closing tag arrives.

#### Inspector, file tree, search, and preview

- Navigate across all read-only source Find matches with `Enter` / `Shift+Enter`, displaying match index and total count (with IME preedit guard and accessibility announcements).
- Cap file Review comments by selected row span (up to 200 lines) rather than whole-file length, allowing large files to use Review copy with an inline range hint.
- Keep file tree selection on matching replacement rows during refreshes and searches, and clear the focused file-name filter on `Escape`.
- Improved native file-name search states: indicate when results are truncated, distinguish pending searches from empty results, and offer a one-click retry when the search root is unavailable.
- Honor case-sensitivity and whole-word options in native file regex search, respecting punctuation and Unicode word boundaries.

#### Sidebar, projects, and branch picker

- Group snoozed conversations by wake time in the native sidebar.
- Reject duplicate local project registration across windows inside the SQLite writer transaction while still permitting remote projects with matching paths.
- Ignore repeated activation of the currently active sidebar conversation.
- Match existing local and remote branches from space-separated branch picker queries.

#### Integrated terminal

- Wait for owned startup input to drain before sending bracketed paste so startup input and paste order are preserved.
- Report uncertain terminal paste delivery when a bracketed paste opener was acknowledged without a matching closer.

## 0.1.47

### 中文

#### 检查器、文件搜索、预览与 Pull Request

- 只读源码预览支持页内文本查找与区分大小写切换，并高亮定位匹配行。
- 右键点击检查器源码文件标题栏可复制带相对路径、行号范围与动态代码块围栏的字面 Review 评论，复制前自动校验磁盘文件未发生变更。
- 当新的剪贴板写入开始时自动取消挂起中的文件复制任务，避免旧内容延迟覆盖剪贴板。
- 检查器可见文件搜索新增「区分大小写」与「全词匹配」选项，并在不扩大可见搜索范围的前提下显示各文件的匹配计数。
- 文件预览刷新后自动重新绑定可见的 Markdown 任务复选框；在工作区外创建文件被拒绝时给出明确原因说明，且不丢失当前编辑草稿。
- 支持使用 `Cmd/Ctrl+L` 快速聚焦内置预览地址栏；应用更新重启前保护处于活动状态的检查器文件编辑，防止未落盘或冲突草稿丢失。
- 当前 Pull Request 列表支持多关键词组合过滤，并按匹配相关性进行排序。

#### Git、工作树与分支管理

- 本地分支重命名在遇到名称冲突或重试时保留用户显式输入的分支名，并在改名前后执行工作树、占用状态与引用安全校验。
- 「变更」面板提交操作仅提交当前勾选的字面路径。
- 分支变更预览使用已记录的基准分支，提供稳定的差异统计结果；本地 Git 诊断输出严格遵守显式字节预算上限。
- 将后台 Git 读取与前台分支选择器操作隔离到独立读取通道，避免界面交互被后台刷新阻塞。
- 当分支被其他工作树占用时展示已记录的占用工作树名称；跨本地目录别名（如符号链接）同步刷新已注册工作树的分支标签。
- 克隆仓库输入框支持将 GitHub `owner/repo` 简写实时预览为显式 HTTPS 克隆地址。

#### 输入框、Markdown 与会话展示

- 输入框 `@` 文件引用与当前本地文件搜索结果保持一致解析。
- 增强输入框 Markdown 列表与代码块编辑：支持有序与无序列表缩进往返编辑；在有序列表项后续段落开头按 `Backspace` 可合并回该列表项；在代码块内连续第三次按回车自动退出代码块。
- 纯阿拉伯语草稿换行后保持下一行右对齐。
- 将安全的双行 Markdown 折叠标记渲染为原生折叠控件；在已展开可见的紧凑推理摘要中支持渲染行内数学公式。
- 截断超长已记录 Codex 命令输出时保留末尾有效内容，避免丢失关键结果。

#### 内置终端

- 优化原生终端光标闪烁与反色块渲染，消除光标切换时的残影像素。
- 终端剪贴板粘贴时自动清洗 C0/DEL 控制字节（保留制表符与回车），防止异常控制序列注入。
- 降低空闲状态下 Linux 原生终端前景进程轮询频率，减少不必要的 CPU 唤醒。
- 为终端子进程补充 UTF-8 locale 默认环境变量，改善从桌面启动器启动时的本地化与字符编码表现。

#### 侧栏、命令面板、快捷键与系统集成

- 命令面板本地保留有界的标题打开历史，在同级匹配结果中优化排序权重。
- 侧栏可见会话相对时间按每行各自的真实跳变边界精确刷新，侧栏隐藏或无可见行时自动停止计时器。
- 窗口重新激活时仅在通过鼠标选中会话后恢复输入框焦点，避免意外抢占焦点。
- 支持在设置中重新绑定原生会话详情面板快捷键（`Cmd/Ctrl+Shift+B` 备选槽位）。
- 在原生外部编辑器选择器中识别已安装的版本化 WebStorm 应用包；在缓存窗口内复用仍然有效的 Linux 外部编辑器发现结果。
- 扫描导入本地项目时自动排除主目录、临时目录及应用配置根目录；本地定时任务编辑器保留小数分钟间隔；界面字体枚举自动跳过无法读取原生字体表的异常字体。

### English

#### Inspector, file search, preview, and pull requests

- Added in-page text find with case-sensitivity toggle to loaded read-only source previews.
- Added copying literal file review comments (path, line range, note, and fenced source excerpt) from the native file title context menu with on-disk revalidation.
- Cancel pending file copy operations when a newer clipboard write begins so stale reads cannot overwrite the clipboard.
- Added case-sensitive and whole-word options to visible file search, and display per-file match counts without expanding the visible search scope.
- Rebind visible Markdown task checkboxes after file preview refreshes, and explain rejected file creation outside the workspace without losing edits.
- Focus the native preview address bar on `Cmd/Ctrl+L`, and guard active inspector file edits before application update restarts.
- Support multi-term filtering and relevance ranking for the current pull request list.

#### Git, worktrees, and branches

- Keep explicit local branch rename targets on conflict and retry, with preflight and lease-backed worktree/ref safety checks.
- Commit only the explicitly selected literal change paths.
- Use the recorded base branch for stable branch changes previews, and honor explicit byte budgets for local Git diagnostics.
- Separate background Git reads from foreground branch picker reads to avoid contention.
- Display recorded worktree names occupying a branch, and refresh registered worktree branch labels across local directory aliases.
- Preview GitHub `owner/repo` clone shorthand as an explicit HTTPS URL.

#### Composer, Markdown, and conversation display

- Resolve composer `@` file mentions against the current local search.
- Improved composer Markdown editing: round-trip ordered and bullet list indentation, join a following paragraph back to its ordered list item on `Backspace`, and exit code fences on a third `Enter`.
- Keep the next line of a pure Arabic draft right-aligned.
- Render safe two-line Markdown disclosure markers as native controls, and render inline math formulas in already-visible compact reasoning summaries.
- Retain the useful tail of recorded Codex command output when truncating long outputs.

#### Integrated terminal

- Render native terminal cursor blinking and inverse block glyphs without stale pixels.
- Sanitize C0/DEL control bytes (while keeping tabs and carriage returns) during native terminal clipboard paste.
- Reduce idle polling of the native terminal foreground process on Linux.
- Supply UTF-8 terminal locale defaults to child processes when launched without a locale.

#### Sidebar, command palette, shortcuts, and system integration

- Retain bounded local title-open history to refine command palette tie-breaking.
- Refresh visible sidebar session ages at their own elapsed-time boundaries and stop timers when hidden.
- Restore composer focus on window reactivation only after a mouse-selected conversation.
- Allow rebinding the native conversation details shortcut in Settings.
- Detect installed versioned WebStorm bundles in the native editor chooser, and reuse still-valid Linux editor discovery results within their cache window.
- Exclude home, temporary, and configuration roots from scanned local projects, preserve fractional minutes in the local scheduled task editor, and skip interface fonts whose native tables cannot be read.

## 0.1.46

### 中文

#### 外观、快捷键与设置

- 支持在设置中选择并应用本机已安装的界面字体（代码编辑器与终端字体保持独立）：提供已安装字体候选列表，自动过滤不可渲染的系统字体并在已保存字体失效时提示可重置，同时在所有附属子窗口与对话框中自动继承界面字体。
- 新增可选的备选模型选择器快捷键槽位。
- 新增可选的内置终端抽屉左右分屏与新建终端快捷键，且已有快捷键优先。

#### 会话、侧栏、命令面板与智能体

- 命令面板支持按项目切换会话，并在返回父级时恢复各自的搜索查询。
- 支持将侧栏中的本地会话安全拖放到当前输入框作为草稿引用；侧栏休眠或归档后自动导航到同项目活跃会话，且不覆盖用户后续意图；重开本地侧聊时仅精确恢复目标侧聊而不误刷无关草稿。
- 语音口述输入结束后，若草稿未变动则恢复原有输入框光标位置；修复停止按钮的悬停提示遮挡按钮点击的问题；剪贴板位图超出配额时在保存附件快照前提前拒绝；延迟到达的项目默认模型种子仅在原始未编辑访问中恢复。
- 增强 Codex 与流式回复展示：在工具步骤中渲染已记录的本地文件新增、删除以及 Codex 更新/重命名差异片段；仅从同轮次已授权缓存附件中展示 Codex 查看的图片；确认后台维护监听期间保留实质性 Codex 回复；提供方流未正常确认结束时给出明确说明且不丢弃已收到的部分回复。

#### 检查器、文件搜索与 Markdown 预览

- 检查器「文件」搜索新增有界正则表达式模式（非回溯匹配与超时保护），语法错误时明确回退为字面文本搜索，并区分不支持的正则语法与超时状态。
- 虚拟化 Markdown 预览支持查找源码匹配项。
- 正常关闭桌面窗口前自动落盘处于活动状态的本地文件编辑；当 Git 托管路径拒绝写入时保留当前文件草稿。
- 识别 Linear 议题的工作区身份而不改动原文链接；支持按软换行方式展示已授权的 GitLab 说明内容。

#### Git、变更审查与工作树

- 「变更」面板待显示的变更文件会自动定位展示，若用户已先滚动则保持用户的阅读位置。
- 同步后的默认分支发布审查严格绑定到当前观测的检出目录；项目工作树不可用时保留当前草稿。
- 克隆到本地仓库时，为显式选择的目标路径自动创建缺失的父目录，且不覆盖已有文件。
- 仅在实际发生独占锁冲突时重试 Git 配置写入；取消操作先于回调解绑时仍可靠终止所属 Git 子进程，避免残留进程。

#### 内置终端与发布打包

- 显式进入已打开的终端抽屉时自动聚焦，避免平时状态变化抢占焦点。
- 支持从终端诊断信息打开所属本地 Node ESM 源码位置，并将终端文件引用与纯 URL、歧义换行文本清晰区分。
- macOS DMG 打包流程为 `hdiutil create` 增加有限次退避重试，避免 CI 环境偶发 `Resource busy` 中断发布。

### English

#### Appearance, shortcuts, and settings

- Added an optional interface font setting using installed system fonts (while keeping editor, code, and terminal fonts independent): lists installed renderable system fonts, rejects unusable fonts with clear reset support if a saved font disappears, and inherits the interface font in owned child windows and dialogs.
- Added an optional alternate shortcut slot for the model picker.
- Added opt-in split and new shortcuts for the terminal drawer while keeping existing shortcuts at higher priority.

#### Conversations, sidebar, command palette, and agents

- Switch conversations by project in the command palette and restore each parent palette query.
- Safely drop local sidebar conversation references into the active composer draft; navigate to an awake same-project peer after sidebar park/archive without overriding user intent; reopen only the exact local side conversation without flushing an unrelated draft.
- Restore an unchanged composer caret after dictation; keep the Stop button clickable under its hover tooltip; reject clipboard bitmaps before saving a full draft attachment snapshot; restore a late project model seed only on its original unedited visit.
- Enhanced Codex and streaming presentation: render recorded local file additions, deletions, and Codex update/rename hunks in tool steps; show viewed Codex images only from authorized same-turn cached attachments; preserve substantive Codex replies across confirmed housekeeping watches; explain unconfirmed provider stream endings without discarding partial replies.

#### Inspector, file search, and Markdown preview

- Added bounded regex search (non-backtracking with timeout) to visible local file search in the inspector, with explicit fallback to literal search on syntax errors and distinct messages for unsupported syntax or timeouts.
- Added source match finding in the virtualized Markdown preview.
- Flush active local file edits before normal desktop window close, and preserve file drafts when Git-managed paths refuse writes.
- Recognize Linear issue workspace identity without altering authored links, and render authorized GitLab descriptions with soft breaks.

#### Git, change review, and worktrees

- Reveal pending Changes files automatically unless the user has already scrolled first.
- Bind synchronized default-branch publication review to the observed checkout, and preserve drafts when project worktrees are unavailable.
- Create missing parent directories for explicitly chosen local clone destinations without replacing existing files.
- Retry Git config writes only after an actual exclusive lock conflict, and terminate owned Git child processes even when cancellation unwinds before the callback runs.

#### Integrated terminal and packaging

- Focus an already-open terminal on explicit entry without stealing focus during passive updates.
- Open owned local Node ESM source locations from terminal diagnostics, and separate terminal file references from inert URLs and ambiguous wrapped text.
- Retry transient `hdiutil create` failures when packaging macOS DMGs in CI.

## 0.1.45

### 中文

#### 会话、侧栏与命令面板

- 新增 T3 风格会话起始页，支持独立的无项目草稿，并记住最近可用的新建会话目标位置；也可在带编号的命令面板中直接创建指向特定项目的草稿。
- 侧栏支持使用上下方向键切换会话、左右方向键浏览会话分组；输入框无选区时可按 `Cmd/Ctrl+B` 切换侧栏。忽略被动行位移引发的误点击，确认删除后自动选中同项目可见会话，并在显式路由指向仅被项目范围隐藏的会话时将其显示；仅在选中行已挂载后才执行定位，并在确认本地移除工作树后隐藏残留操作。
- 支持折叠收到的会话消息，并在搜索命中时自动展开；新增可选隐藏成功工具活动的选项；后台窗口中完成的轮次会保留未读状态；脱离实时跟随的时间线滚动接近边界时自动预取下一页记录。
- 支持恢复最近关闭的可用检查器面板；详情面板关闭后自动还原输入框键盘焦点；可见的归档撤销提示可接管一次 `Cmd/Ctrl+Z`。
- 命令面板新增多项快捷能力：查找当前可见会话消息、按关联 Pull Request 查找显式关联的本地会话、逐步切换可用的推理强度档位；支持快捷键打开项目面板启动器，并将未被认领的输入退回原草稿。
- 发送轮次时保留所属审查备注；取消未发出的「继续」不再记录失败的空轮次；已明确停止的 Codex 轮次支持在空输入框按回车恢复执行；Codex 上下文压缩统一为单一活动指示器；回复详情中格式化显示实测的 Claude 上下文 Token 数；已知侧聊链接保持在所属父会话内，主发送快捷键不再误触侧聊输入框。

#### 输入框、Markdown 渲染与列表编辑

- 增强 Markdown 列表与代码块编辑：有序列表按回车自动拆分并重编号，支持按父级内容列嵌套编号列表；空列表项按回车退出列表并提升嵌套项；在代码块内选中多行可按 `Tab` 缩进。
- 改进草稿与拖放体验：拖放纯文本时插入到实际落点；拖拽文件引用时保持文件树稳定；保留终端引用在草稿中的原始位置；未发送草稿变动时自动取消进行中的附件发送；复制草稿提示词链接时仅携带可见上下文标签。
- 细化排队与问答交互：模型选择器快捷键自动路由到当前正在编辑的排队消息；引导快捷键仅保留给队列头部条目；未提交的自定义问题回答与预设回复相互隔离。
- 丰富聊天内容渲染与复制：支持安全渲染可交互的 Markdown `<details>` 折叠块、在正文与表格中渲染已知模型引用、为所属 Mermaid 附件提供有界流程图预览；支持将渲染后的 Markdown 表格复制为有界剪贴板 PNG；同时复制正文与代码时保留列表缩进；按已登记轮次引用解析唯一的包文件链接。

#### 检查器、文件预览与查找

- 检查器「文件」视图支持在可见本地文件条目中搜索全文；源码编辑器拥有独立的查找焦点与查询词；支持在渲染后的 Markdown 文件预览中直接查找，无需离开预览。
- 增强 Markdown 文件预览：支持在不启用写入的情况下读取有界的完整 Markdown 预览；按被编辑文件相对路径解析本地图片；支持在渲染后的 Markdown（包括带缩进续行文本的任务项与受保护可编辑预览）中直接勾选任务项。
- 源码预览装订线支持一键选中并复制完整的安全源文件；将明确的修改前后编辑展示为只读差异；按权重与最近使用时间限制代码高亮缓存占用。

#### Git、变更审查与 Pull Request

- 「变更」面板支持按源码优先顺序审查本地改动、按首次出现目录对审查文件分组、将跳转列表归类为紧凑目录树并支持直接跳转到指定变更文件。
- 改进差异展示与并发稳定性：区分未知差异计数与零改动；忽略不等缩进的纯缩进差异行且不偏移源码坐标；获取独占 Git 比较锁时遇到刚释放的锁会自动重试。
- 完善分支与 PR 审查流程：本地有未提交改动且落后上游时优先提供本地提交审查；工作区干净、领先上游且已有打开 PR 的分支提供仅推送审查；为已同步的特性分支提供离线 PR 草稿；PR 列表支持按检查通过或未知状态筛选；支持将仅含正文的已提交 PR 审查意见加入未发送草稿，以及按链接定位已加载的 PR 议题评论。

#### 内置终端

- 增强终端诊断与路径链接识别：仅在确认本地源码路径有效后才显示链接手型光标；避免把终端文本中的裸 IPv4 地址误判为源码文件；支持识别带引号的文件位置、Unix TypeScript/C# 编译器行列位置、不丢失行边界的嵌入式 Windows 编译器位置以及 Python traceback 源码行。
- 改进终端快捷键与粘贴反馈：俄语键盘布局下支持用物理 `C` 键复制终端选区；纯 `Alt` + 左右方向键按词移动光标；载荷投递后若粘贴被中断会明确报告；等待请求的终端抽屉目标挂载完成后再定位。

#### 设置、工作流与可靠性

- 记住自定义模型 ID 的本地显示名称；当项目默认模型被隐藏时自动保持可用模型；保存项目设置时保留较新版本的不透明选项，且不再覆盖无法读取的本地项目设置。
- 项目操作快捷键捕获遵循原生编辑键与输入法（IME）归属；编辑器对话框绑定到打开它的设备访问会话；并发编辑工作流定义时保留草稿；每个本地驱动仅扫描一次共享原生历史目录。

### English

#### Conversations, sidebar, and command palette

- Added a T3-style conversation start page with isolated no-project drafts and memory of the last eligible new-conversation destination; create project-targeted drafts directly from the numbered command palette.
- Navigate sidebar conversations with Up/Down arrows and conversation groups with Left/Right arrows, and toggle the sidebar with `Cmd/Ctrl+B` when composer selection is empty. Ignored accidental clicks after passive row shifts, selected a visible same-project thread after confirmed deletion, revealed explicitly routed threads hidden only by project scope, waited for mounted rows before revealing sidebar routes, and hid stale worktree actions after confirmed local removal.
- Collapse received conversation messages and automatically reveal search matches; optionally hide successful tool activity; preserve unread state for turns completed in a background window; prefetch the next page near a detached timeline boundary.
- Restore the most recent eligible closed inspector panel, return keyboard focus to the composer when the details pane closes, and let visible archive undo notices own one `Cmd/Ctrl+Z`.
- Added command palette actions to search visible conversation messages, find explicitly linked local conversations by pull request, and step through available reasoning tiers; open the project panel launcher with keyboard shortcuts and return unclaimed typing to the original draft.
- Preserved owned review comments on sent turns, canceled unsent Continue without recording a failed empty turn, resumed explicitly stopped owned Codex turns with empty Enter, unified Codex context compaction under one activity indicator, formatted measured Claude context tokens in reply details, kept known side-chat links in their parent conversation, and kept the main send shortcut out of the side-chat composer.

#### Composer, Markdown rendering, and list editing

- Enhanced Markdown list and code editing: split and renumber ordered list items on Enter, nest numbered items at the parent content column, exit empty list items and lift nested items on Enter, and indent selected lines inside code blocks with `Tab`.
- Improved drafts and drag-and-drop: insert plain text at the exact drop point, keep the file tree stable while dragging file mentions, preserve terminal references at their draft positions, cancel in-flight attachment sends when the unsent draft changes, and copy draft prompt links with only visible context labels.
- Refined queue and question handling: route model-picker shortcuts to the active queued edit, reserve the guide shortcut for the exact queued head, and keep unsubmitted custom question answers separate from preset replies.
- Expanded chat rendering and copy support: render safe interactive Markdown `<details>` disclosures, render known model mentions in text and tables, show bounded flowchart previews for owned Mermaid attachments, copy rendered Markdown tables as bounded clipboard PNGs, preserve list indentation when copying prose and code together, and resolve unique package-file links against registered turn citations.

#### Inspector, file preview, and find

- Search text across visible local Files entries from the inspector, give the Files source editor its own Find focus and query, and find rendered Markdown without leaving the file preview.
- Enhanced Markdown preview: read bounded full Markdown previews without enabling writes, resolve local Markdown images relative to the edited file, and toggle Markdown task items (including items with indented continuation text and protected editable previews) directly in rendered preview.
- Select and copy a complete safe source file from its preview gutter, display explicit before-and-after edits as read-only diffs, and bound the code highlighting cache by weight and recency.

#### Git, change review, and pull requests

- Added source-first review order for local changes, grouped review files by first-seen directories, organized Changes jumps into compact directory trees, and enabled jumping directly to a changed file.
- Improved diff accuracy and concurrency: distinguished unknown diff counts from zero changes, ignored unequal indentation-only diff lines without shifting source coordinates, and retried exclusive Git comparison locks released during acquisition.
- Streamlined branch and PR workflows: preferred local commit review when dirty and behind upstream, offered push-only review for a clean ahead branch with an open PR, offered an offline PR draft for a synced feature branch, filtered PRs by passing or unknown checks, added body-only submitted PR review findings to the unsent draft, and revealed already loaded PR issue comments by link.

#### Integrated terminal

- Improved terminal diagnostic and link detection: show the link hand cursor only after confirming a valid local source path, avoid treating bare IPv4 endpoints in prose as source files, and recognize quoted file locations, Unix TypeScript/C# compiler positions, embedded Windows compiler locations without losing row boundaries, and Python traceback paths.
- Improved terminal shortcuts and paste reporting: copy terminal selection with physical `C` on the Russian layout, move by word with pure `Alt` + horizontal arrows, report pastes interrupted after payload delivery, and wait for the requested terminal drawer target to mount.

#### Settings, workflows, and reliability

- Remember local display names for custom model IDs, keep a usable model when the project default is hidden, preserve newer opaque options when saving project settings, and avoid overwriting unreadable local project settings.
- Captured project-action shortcuts with native edit-key and IME ownership, bound editor dialogs to the device visit that opened them, preserved workflow drafts across concurrent definition edits, and scanned shared native history directories only once per local driver.

## 0.1.44

### 中文

#### Git、分支与工作树

- 「变更」面板在未跟踪文件扫描完成前保留上一轮的未跟踪文件行，避免刷新时短暂消失。
- 新增「忽略空白」开关，只影响差异展示。展开原版与当前文件的完整对照时会核对内容是否仍对应原差异，文件已变更时提示刷新。
- 子模块差异直接显示 Git 记录的前后提交 ID，即使子模块检出目录有未提交改动也能查看。
- 自动比较基准可以使用本地缓存的远端默认分支。会话详情分别显示相对默认分支和上游分支的领先、落后提交数。
- 新建工作树时可搜索并选择精确基准引用。保存工作树比较基准遇到短暂的 Git 配置锁时会重试。
- 在会话详情中可创建本地分支并留在当前检出。分支列表会折叠有对应本地分支的重复 `origin` 选项，同时保留不同的远程引用。
- 分支列表标记当前会话占用的分支。也会指出会话记录的分支与共享检出实际分支不一致的情况。窄栏优先保留分支名末段。

#### 检查器、差异审查与预览

- 单条差异审查备注可以加入当前输入框，保存为可编辑、可恢复的草稿引用。发送时在所属会话内展开为带差异片段的引用内容。
- 编写差异备注时按 `Escape` 会先取消备注编辑，让检查器继续保持打开。
- 文件搜索保留命中项的祖先目录和正确层级。点击源码行链接时，只读查看器会尽量将目标行放在视口中央。
- 手动从磁盘重载文件后开始新的撤销记录，防止撤销操作把重载前的草稿带回编辑器。
- 检查器会恢复用户设置的宽度，窗口变窄造成的临时限制不会覆盖保存值。
- TAR 预览支持按目录浏览规范化的条目名称和返回上一级，无需把归档条目解压到磁盘。
- 输入框中的静态 SVG 附件预览失败后可以重试，预览结果仍绑定到原草稿和附件。

#### 会话、输入框与模型设置

- 向上滚动聊天记录时提前读取更早的轮次。手动离开实时跟随后，需滚离底部再返回，才会重新启用跟随。
- 侧栏的运行中会话显示实际运行的子智能体数量。恢复归档会话时，用户随后选中的其他会话保持焦点。
- 输入框可继续 Markdown 无序列表。光标处没有选区时，按 `Cmd/Ctrl+I` 可以开始输入斜体。代码围栏正文首行也可直接退出围栏。
- 从聊天记录复制 Markdown 表格时，剪贴板会带上经过转义并保留对齐方式的 HTML 表格，便于粘贴到支持富文本的应用。
- 可按提供方实例隐藏模型。当前选择被隐藏时，选择器会回退到可见模型。录制模型选择器快捷键时，单独按修饰键不会保存。
- 删除项目操作前会展示当前保存的操作供确认。

#### 终端与智能体

- 触控板和高精度滚轮产生的小幅滚动会累积成整行，终端回看可以响应这些滚动输入。
- 取消大段纯文本粘贴时会停止发送剩余分块。终端应用请求焦点事件后，内置终端才会报告真实的焦点进入和离开。
- ACP v1 在同一命令记录上展示逐步到达的类型化输出。ACP v2 将已受理的终端快照放入对应命令的工作记录。
- 提供方返回不可重试的 HTTP 413 时，聊天记录会提示请求过大，省略网关的原始响应。

#### 更新与测试

- 应用更新卡片可将受支持的 HTML 发布说明显示为纯文本，保留可读内容且不会加载外部资源。
- 新增无窗口定时任务进程的启动集成测试，覆盖当前桌面应用使用的入口。

### English

#### Git, branches, and worktrees

- Changes keeps the previous untracked rows visible while the next untracked scan completes.
- The new Ignore Whitespace switch affects the displayed diff. Opening the full before-and-after view verifies that the source still matches the diff and prompts for a refresh when the file has changed.
- Submodule diffs show the before-and-after commit IDs recorded by Git, including when the submodule checkout has uncommitted changes.
- Automatic comparison can use the locally cached remote default branch. Conversation details show separate ahead and behind counts for the default and upstream branches.
- Search for and select the exact base ref when drafting a worktree. Saving the comparison base retries a briefly locked Git config.
- Create a local branch from conversation details and stay in the current checkout. The branch picker hides redundant `origin` entries with matching local counterparts and keeps distinct remote refs.
- The branch picker marks checkouts owned by the current conversation. It also indicates when the recorded branch differs from the branch in the shared checkout. Narrow labels prioritize the final component of the name.

#### Inspector, diff review, and previews

- Add an individual diff review comment to the composer as an editable reference that persists with the draft. Sending expands the reference into a quote with the relevant diff in the owning conversation.
- Pressing `Escape` while writing a diff comment cancels the comment editor and keeps the inspector open.
- File search keeps ancestor folders and their correct nesting level. Linked source lines are centered in the read-only viewer where possible.
- Reloading a file from disk starts a new undo history so Undo cannot restore the pre-reload draft.
- The inspector restores the width you set. Temporary limits in narrow windows do not overwrite the saved width.
- Browse normalized TAR entries by folder and go back up a level without extracting archive members to disk.
- Retry a failed static SVG attachment preview in the composer. The preview stays scoped to its original draft and attachment.

#### Conversations, composer, and model settings

- Scrolling up prefetches earlier turns. After manual navigation pauses live following, scroll away from the bottom and return to re-enable it.
- Working conversations show the number of running subagents in the sidebar. Restoring an archived conversation preserves any later conversation selection.
- Continue Markdown bullet lists in the composer, press `Cmd/Ctrl+I` at the caret to start typing in italics, and exit a code fence from its first body line.
- Copying a Markdown table from the conversation includes an escaped HTML table with its alignment preserved for pasting into rich-text apps.
- Hide models per provider instance. The picker falls back to a visible model if its current selection is hidden. Recording a model-picker shortcut requires a key in addition to any modifiers.
- Review the currently saved project action before confirming deletion.

#### Terminal and agents

- Small trackpad and high-resolution wheel deltas accumulate into whole rows in terminal scrollback.
- Canceling a large plain-text paste stops the unsent chunks. The integrated terminal reports real focus changes after the running terminal application requests focus events.
- ACP v1 shows incremental typed output on the same command. ACP v2 adds accepted terminal snapshots to the corresponding command's work log.
- When a provider returns a terminal HTTP 413, the conversation explains that the request is too large and omits the raw gateway response.

#### Updates and testing

- The update card presents supported HTML release notes as readable plain text without loading external resources.
- Added an integration test for the current windowless scheduled-task worker entry point.

## 0.1.43

### 中文

#### 输入框与斜杠菜单

- 重做斜杠菜单，命令和说明同行显示，弹层随输入框宽度调整。支持鼠标和键盘选择，提供方命令加载完成后保留手动选中的条目。长列表支持滚动浏览。
- `/model` 直接打开当前会话的模型选择器，保留命令之外的草稿内容。输入框底部也简化了 Codex 模型和推理强度的显示。
- `/plan` 由当前智能体提供。支持切换计划模式的会话仍可使用输入框上的计划模式控件。
- 技能在斜杠菜单中显示 `/skill:` 前缀和来源，选中后插入对应的 `$技能名`。可在聊天设置里关闭斜杠菜单中的技能，仍可使用 `$` 补全。执行 `/reload-skills` 或 `/reload-plugins` 成功后会刷新对应提供方的命令和技能列表。

#### 新上下文、侧聊与压缩

- 选择 `/clear` 后立即在输入框上方显示可关闭的提示条。历史消息仍可阅读，下一条消息会交给全新的智能体上下文。关闭提示条即可继续当前上下文并保留草稿。
- 生成期间也可以为下一条消息启用新上下文。该消息会进入队列，等待当前轮次结束。新上下文标记随排队消息保存，重启应用后仍然有效。
- 在支持侧聊的本机会话中，可从菜单插入 `/side` 或 `/btw`，在写好问题并确认后创建独立侧聊。已有排队消息不能通过编辑改发到侧聊。
- `/compact` 根据当前提供方和原生会话状态出现。仍在生成的会话可以将压缩请求加入队列，支持实时压缩的 Pi 会话可继续在当前轮次执行。

#### Codex 原生目标与账户用量

- 支持原生目标的空闲本机 Codex 会话可以使用 `/goal <目标>` 设定目标。使用 `/goal` 查看，使用 `/goal pause`、`/goal resume` 和 `/goal clear` 管理目标。执行前会核对目标会话归属。
- `/usage-limits` 在输入框上方显示受支持的本机 Codex 账户用量窗口和读取时间。关闭提示或切换会话会取消尚未完成的读取。

### English

#### Composer and slash menu

- The slash menu now fits the composer width and puts each command and description on one row. Mouse and keyboard selection are supported. When provider commands finish loading, the menu keeps the highlighted item if it is still available. Long lists are scrollable.
- `/model` opens the model picker for the current conversation and preserves the rest of the draft. The composer footer also simplifies how it displays the Codex model and reasoning level.
- `/plan` is supplied by the selected agent. The composer still provides a plan mode control for conversations that support it.
- Skills appear with the `/skill:` prefix and a source label. Selecting one inserts its `$skill-name` reference. Chat settings can hide skills from the slash menu while keeping `$` completion available. A successful `/reload-skills` or `/reload-plugins` refreshes that provider's commands and skills.

#### Fresh context, side chats, and compaction

- Selecting `/clear` immediately opens a dismissible notice above the composer. Earlier messages stay visible and the next message starts with fresh agent context. Dismiss the notice to keep the current context and draft.
- You can prepare a fresh-context message while a response is running. The message queues behind the active turn, and the fresh-context choice is saved with the queued message across app restarts.
- In eligible local conversations, select `/side` or `/btw` from the menu, write the question, and confirm to start a separate side chat. Editing a queued message cannot redirect it to a side chat.
- `/compact` is offered according to the provider and native session state. Compaction can queue behind a running turn, while Pi sessions with live compaction support can compact within the current turn.

#### Native Codex goals and account usage

- In an idle local Codex session with native goal support, use `/goal <objective>` to set a goal. Use `/goal` to view it, and `/goal pause`, `/goal resume`, or `/goal clear` to manage it. LiberCode checks native session ownership before executing the command.
- `/usage-limits` shows the supported local Codex account's usage windows and the reading time above the composer. Dismissing the notice or switching conversations cancels any pending read.

## 0.1.42

### 中文

#### Git、PR / MR 审查与工作树协作
- **拉取请求草稿与失败检查联动**：支持在本地基于上游分支预览拉取请求草稿而无需立即发布，支持一键将失败的 PR 检查结果加入当前未发送的输入框草稿；普通推送未重配上游时仍能正确关联并展示对应特性分支的 PR。
- **PR 审查与 GitLab 增强**：在拉取请求摘要中展示每位审阅者的最新裁决结论；支持读取并搜索选中 GitLab 项目的审阅人名单、分别展示项目合并策略与查看者权限，以及对显式选中的已合并 GitLab 请求正确展示作用域权限。
- **无损打开已有 PR 分支与脏工作树**：支持直接打开已有本地 PR 分支而不丢弃未发布提交，支持借用/打开已存在的脏 PR 工作树而不切换或重写其分支（且不接管管理），重启后持久保留仅远程存在的工作树审查基准。
- **更快、更稳的变更面板与远端引用刷新**：支持独立刷新远程追踪引用而不触发本地拉取；在 Git 扫描未跟踪文件期间优先展示已跟踪的工作区变更；延迟加载变更并先检查检出目录是否存在；通过受限 Git 引用快照安全观测游离提交与共享祖先。
- **委托工作树分支继承**：在显式注册的委托检出与受管多仓库目录中，为隔离委托自动继承父会话分支。

#### 输入框、暂存、搜索与侧栏体验
- **输入框 Markdown 快捷编辑与文件拖拽**：支持将文件树中的文件行直接拖拽到输入框生成 Markdown 引用、对选中文本一键包裹 Markdown 强调格式，并在代码块内换行时自动延续缩进；支持显式重试本地语音听写时保留所选语言与单次私有录音。
- **暂存区键盘流与排队编辑恢复**：支持全键盘恢复和删除暂存提示词（含 `Ctrl/Cmd + Backspace` 删除高亮项）；重新回到会话时自动恢复未保存的排队消息编辑，若原排队项已被提供方接受则将挂起编辑保留为未发送草稿。
- **侧栏、命令面板与计划状态**：支持自定义并重置可选侧栏导航快捷键、在侧栏展示受限长度的项目草稿预览并隐藏待提升占位；命令面板记住按查询词选中的会话偏好；为已收尾的原生计划提案展示「Plan Ready」标记；本地关联 Issue 会话检索自动排除私有侧聊；定时任务提示词支持折叠展示并定位原任务。

#### 右侧检查器与附件预览
- **记住每个文件的源码阅读位置**：在检查器中切换不同文件时，按文件记忆并恢复源码预览滚动位置。
- **只读 SQLite 与 Markdown 围栏预览**：支持在原生会话中安全预览受限只读 SQLite 附件；支持直接预览已稳定的 Markdown 代码围栏而不改动原始内容。

#### 内置终端与远程编辑器
- **Windows / MSBuild 编译路径识别与远程跳转**：终端编译诊断链接新增对 Windows 反斜杠路径及 MSBuild/dotnet `path(line,col)` 格式的识别；支持在绑定的 SSH 远程编辑器中按已校验源码坐标精准打开项目文件。
- **终端选区拖拽与启动稳定性**：终端文本选区拖拽滚动时牢牢锚定原始起始行；在 Linux 规范 shell 启动阶段保护超长输入不被截断，并在探测 Linux 终端代理能力前清理 AppImage 环境变量。

#### Claude、Codex 与 ACP 编排增强
- **Claude 生命周期与标题同步**：会话标题修改后自动同步至对应的原生 Claude 会话；在所属会话多轮次间自动迭代替换 Claude 任务清单；停止前若 Claude 未确认读取 Guide 则明确提示；在实时引导中过滤 Claude 技能展开同时保留字面文本。
- **Codex 审批、续接与 MCP 诊断**：在重排后的 Codex 审批卡片中逐项展示精确文件操作；支持在确认用户停止后继续同一精确 Codex 会话、保留已收尾的 Codex 选择题以供显式回复草稿、在另一客户端持有写入者时保留原续接信息、在预写兼容重试期间保持本地轮次启动状态，并单独暴露作用域内的 Codex MCP 启动失败而不误触发重新登录。
- **ACP 压缩与休眠容错**：仅允许从精确恢复的会话授权 ACP 压缩；在确认预受理繁忙拒绝后对单次手动跟进自动重试一次；ACP 提示词空闲计时绑定系统唤醒时间，避免主机休眠导致误超时。

### English

#### Git, PR / MR Review & Worktree Collaboration
- **Local PR draft preview & failed-check follow-up**: Preview an upstream-based pull request draft locally without publishing, add failed PR checks directly into the current unsent composer draft, and still match feature PRs when a plain push did not reconfigure upstream.
- **PR verdicts & GitLab parity**: Show each reviewer's latest verdict in the pull request summary, read and search the selected GitLab reviewer roster, display GitLab project merge strategies separately from viewer permissions, and show scoped permissions for explicitly selected merged requests.
- **Safe opening of existing PR branches & dirty worktrees**: Open an existing local PR branch without discarding unpublished commits, borrow/open an existing dirty PR worktree without switching, rewriting, or taking management ownership of its branch, and persist remote-only worktree review bases across reopens.
- **Faster Changes panel & remote-tracking refresh**: Refresh remote-tracking refs independently of pulling, show tracked workspace changes immediately while Git scans untracked files, defer Changes loading with missing-checkout checks before reading refs, and observe detached commits and shared ancestry via bounded ref snapshots.
- **Delegation branch inheritance**: Carry the parent branch into explicitly registered delegation checkouts and isolated delegates in managed multi-repository folders.

#### Composer, Stash, Search & Sidebar Ergonomics
- **Composer Markdown editing & drag-to-mention**: Drag owned file-tree rows into the Composer as Markdown mentions, wrap selected prose in Markdown emphasis, carry code indentation across newline insertions, and retain dictation language and one private capture across explicit retries.
- **Keyboard stash management & queued edit recovery**: Restore and delete saved prompts from the stash via keyboard (including `Ctrl/Cmd+Backspace` on the highlighted item); restore unsaved queued edits when revisiting a conversation and keep a parked queued edit as an unsent draft if the provider already accepted the turn.
- **Sidebar, palette & plan readiness**: Customize and reset optional native sidebar shortcuts, show bounded project draft previews while hiding pending promotions, remember query-specific conversation picks in the command palette, show `Plan Ready` for owned settled native proposals, exclude private side chats from linked issue searches, and fold scheduled prompts while revealing their originating task.

#### Inspector & Attachment Previews
- **Per-file source viewport memory**: Remember and restore each file's source preview scroll position when switching files in the inspector.
- **Read-only SQLite & Markdown fence previews**: Preview bounded read-only SQLite attachments in native conversations, and preview settled Markdown fences without altering original source text.

#### Integrated Terminal & Remote Editors
- **Windows / MSBuild links & verified SSH jumps**: Recognize Windows backslash paths and MSBuild `path(line,col)` coordinates in terminal compiler links, and open project files at verified source locations in bound SSH remote editors.
- **Selection drag anchoring & Linux startup hardening**: Anchor in-progress terminal selection drags to the original scrolling row, keep overlong Linux terminal input intact during canonical shell startup, and sanitize AppImage variables before probing Linux terminal broker capabilities.

#### Claude, Codex & ACP Orchestration
- **Claude lifecycle & title sync**: Sync renamed titles to the exact native Claude session, supersede Claude task checklists across owned turns, show when Claude did not confirm reading a Guide before Stop, and keep Claude skills out of live guides while preserving literal text.
- **Codex approvals, continuation & MCP diagnostics**: Show exact per-item file operations in reordered Codex approval cards, continue the exact Codex session after an acknowledged user Stop, keep settled Codex choice questions available for explicit reply drafts, preserve continuation when another client owns its writer, keep turns starting across pre-write compatibility retries, and surface scoped Codex MCP startup failures without triggering sign-in.
- **ACP compaction & sleep-aware inactivity**: Authorize ACP compaction only from the exact resumed session, retry one manual follow-up after confirmed pre-accept busy refusal, and tie ACP prompt inactivity to awake time across host sleep.

## 0.1.41

### 中文

#### Git 提交审查、选择性提交与工作树管理
- **无切换审查指定 Git 提交**：支持在右侧检查器直接浏览并审查任意已选 Git 提交（含初始根提交）的变更文件列表并按需延迟加载补丁，无需切换当前工作树。
- **选择性文件提交与首次提交**：支持在本地仅提交勾选的文件而不影响无关冲突，并支持在空仓库中直接创建勾选文件的首次提交。
- **真实 Git Clone 进度与原子注册**：克隆远程仓库时实时显示真实进度，仅在原子提升检出目录成功后注册为项目，支持将本地会话目录及其任务直接提升为项目。
- **差异与分支管理增强**：支持在「变更」面板查看从固定合并基准出发的受限历史、显示可执行权限位变更、正确呈现传统编码（如非 UTF-8）差异与双侧文件版本、仅对比新增/删除文件的存在侧、明确区分远端拒绝与非快进推送失败；支持向配置的 fork 显式推送而不修改拉取上游、切换显式远端分支不覆盖冲突本地分支、对无上游分支按真实默认分支比较、展示精确 squash-merge 状态、为 Windows 本地 Git 启用长路径且不丢失继承配置。
- **工作树安全与旧版 Git 兼容**：创建前拦截分支名冲突与斜杠前缀冲突、支持无歧义短引用名解析基准、跨仓库创建保留较新本地默认值、项目工作树列表仅显示当前有效检出根、自动清理前校验所有权并跳过索引锁定中的目录，同时兼容不支持 `-z` 选项的旧版 Git 与 `unborn` 注册。
- **GitLab / GitHub PR 与 Issue 体验**：重启后离线恢复本地 PR 列表、仅显示选中分支的精确 PR（不继承默认分支）、仅对显式选中的 GitLab MR 读取权限、无需离开会话即可打开绑定的仓库 Issue，并支持按精确 Issue 标识查找显式关联的本地会话。

#### 右侧检查器、文件编辑与预览
- **新建文件、标签恢复与聚焦查找**：支持在选中的本地工作区中直接新建文本文件、支持恢复右侧检查器已关闭的标签页、按当前聚焦的检查器子面板智能路由查找（`Cmd/Ctrl+F`），并在拥有权限的本地 Markdown 附件预览中支持查找渲染文本。
- **归档文件只读预览**：支持在不解压的情况下安全预览受限大小的 TAR 和 GZIP 归档成员。
- **保存交互优化**：支持关闭检查器保存错误提示而不丢弃当前草稿、保存反馈在最新草稿落盘前保持等待态，并在切换会话时合并为单次受保护保存、始终以最新点击的目标会话为准。

#### 会话、输入框、侧栏与侧聊
- **顶部标题栏内联重命名**：支持在主窗口标题栏直接内联重命名会话标题，并发修改时不会覆盖未触及的其他标题。
- **侧聊与草稿流转**：支持显式创建并发送独立侧聊而不干扰父会话、维持本地侧聊与父会话的权限一致性；支持将完整富项目草稿移动到已知空的本地目标并等待目标工作区就绪后首次发送、将未发送项目草稿按快捷键顺序显示在侧栏、支持把编辑中的排队消息移入暂存、在提供方停止期间允许显式排队发送，以及在项目禁用原提供方或工作树就绪前稳妥保留排队消息。
- **侧栏与交互细节**：程序化选中的会话自动滚动揭示到可见侧栏、历史已收尾标题匹配超出侧栏配额后仍可被搜索发现、按 `Escape` 清除侧栏多选且不抢占弹窗焦点、活跃提问面板优先接收数字键输入、计划卡片在布局重排时保持锚定，并将审查后的提示词应用到当前打开的空会话草稿。

#### 内置终端与外部编辑器集成
- **终端编译诊断点击跳转源码**：点击内置终端中的编译器诊断文件路径与行列号，直接定位并打开对应的本地源码精确坐标。
- **选中终端输出转为草稿引用**：支持将终端中选中的输出保存为作用域受限的本地草稿引用。
- **可配置终端与跨平台优化**：macOS、Linux 和 Windows 原生终端均支持通过 `LIBERCODE_TERMINAL_SHELL` 优先启动配置的本地可执行程序（仅对已知 Unix Shell 附加 `-l`）；修复终端附件取消释放并让空闲击键走同步零分配路径；支持在所属会话内中断正在进行的粘贴、退出的默认终端仅从所属会话回收、返回会话后恢复终端抽屉焦点、关闭记住的终端后焦点回到编辑器，以及回到输入框时取消延迟的终端聚焦。
- **Linux Zed 与远程 SSH 编辑器**：新增 Linux 下 Zed 编辑器打开支持，支持在原生远程编辑器中直接打开已绑定的 SSH 工作区，并将保存的 SSH 登录名与 IntelliJ 工作区主机配置隔离；排除子进程搜索路径中过期的 LiberCode AppImage 挂载条目。

#### Claude、Codex、Pi、ACP 与 MCP 编排
- **Claude 深度对齐**：新增原生 Claude 历史压缩且不消耗当前草稿、支持 Claude 任务清单解析/恢复以及受确认本地子任务的清单同步、在引导同一活跃会话前先应用所选 Claude 模型、跨拆分用户输入保留显式技能与文件上下文、冷恢复拒绝时不改动源会话，并仅向精确当前输入框提示过期上下文指引。
- **Codex、Pi 与 ACP 增强**：支持精确停止已确认启动的 Codex 轮次、精确 Fast-steer 准入、按显式请求续接已确认的 Codex 会话、回收空闲驻留连接并隔离旧实例租约、独立去重上下文容量修正；支持展开已记录的本地 Pi 技能而不改动原提示词；支持 ACP 保留可信终端退出码、清理静默提示并允许显式恢复；识别 Antigravity 版本输出前缀。
- **MCP 能力目录与错误安全**：对外公开的 MCP 错误按 1000 字符安全截断且隐藏目录内部诊断、未过滤的 `orchestrator_capabilities` 精简展示并保留收藏与当前固定模型、只读目录显式暴露模型 Fast 模式，以及 `t3_thread_list` 仅对调用方拥有的子会话返回状态回执。

#### 桌面启动恢复、定时任务与自动更新
- **非破坏性启动恢复与存储优化**：复用单次只读连接完成桌面数据库初始化预检；遇到预期本地启动存储故障时提供非破坏性恢复入口，在存在不可读条目旁仍可恢复有效本地历史，避免损坏时间戳阻断侧栏加载。
- **定时任务与更新体验**：在同模型上创建定时任务时保留显式推理强度、仅清理仍绑定到永久删除会话的定时任务；对相同下载摘要保留更新提示、准确报告取消下载进度、保持旧版发布说明可识别，以及将附件快照名规范为跨平台可移植格式。

### English

#### Git Commit Review, Selective Commits & Worktree Management
- **Review selected Git commits without switching checkouts**: Inspect any selected Git commit (including genuine root commits) in the inspector with on-demand file patch loading while leaving the working tree untouched.
- **Selective local commits & initial commits**: Commit only selected files locally without disturbing unrelated conflicts, and create selective first commits in unborn repositories.
- **Live Git clone progress & atomic promotion**: Display real clone progress and register cloned checkouts only after atomic promotion; support promoting a local session folder and its tasks into a project.
- **Diff, branch, and publication improvements**: Show bounded Changes history from a pinned merge base, surface executable mode changes, render legacy-encoded diffs with both file versions, compare only the present side of added/deleted files, distinguish remote refusals from non-fast-forward rejections, push explicitly to a configured fork without altering the pull upstream, switch explicit remote branches without overwriting conflicting local branches, compare branches without upstreams against the true default, show squash-merged shipping status, and enable Windows Git `core.longpaths` without dropping inherited config.
- **Worktree safety & legacy Git support**: Reject branch and slash-prefix collisions before allocating checkouts, resolve unambiguous short ref bases, preserve newer local defaults across multi-repo worktrees, show only current checkout roots in project worktree lists, verify ownership and skip locked indices during cleanup, and read checkout registrations on older Git without `-z` while keeping `unborn` entries.
- **GitLab / GitHub PR & Issue integration**: Restore local PR lists offline after restart, show only the selected branch's exact PR, read permissions only for the explicitly selected GitLab MR, open bound repository issues in-place, and find linked local conversations by exact Issue identity.

#### Inspector, File Editing & Previews
- **Create files, reopen closed tabs & focused Find**: Create new text files directly in the selected workspace, reopen closed inspector tabs, route `Cmd/Ctrl+F` by the focused inspector surface, and find rendered text in owned local Markdown attachment previews.
- **Bounded archive previews**: Preview bounded TAR and GZIP archive members without extracting them to disk.
- **Guarded save ergonomics**: Dismiss inspector save errors without discarding drafts, keep save feedback pending until the newest draft lands, and coalesce concurrent conversation switches onto one guarded save honoring the latest selection.

#### Conversations, Composer, Sidebar & Side Chats
- **Inline conversation title rename**: Rename conversations directly in the main window title bar without overwriting concurrent untouched titles.
- **Side chats & draft mobility**: Create and send explicit side conversations without touching the parent while keeping local side-chat authority bound to an eligible parent; move rich project drafts to known-empty local destinations, list unsent project drafts in sidebar shortcut order, move edited queued messages into the stash, allow explicit queued sends while a provider is stopping, and preserve queued messages while worktrees initialize or providers are disabled.
- **Sidebar & timeline polish**: Reveal programmatically selected conversations in the visible sidebar, keep older settled title matches discoverable beyond the sidebar quota, clear sidebar multi-selection with `Escape` without stealing modal focus, route active question digits before timeline typing, keep plan cards anchored across layout reflows, and apply reviewed prompts to the open empty draft.

#### Integrated Terminal & External Editors
- **Click terminal compiler diagnostics to open source**: Click file paths with line/column coordinates in terminal output to open the exact local source location in the inspector.
- **Selected terminal output as draft references**: Send selected terminal output directly as scoped local composer draft references.
- **Configurable shell & focus reliability**: Honor `LIBERCODE_TERMINAL_SHELL` on macOS, Linux, and Windows (applying `-l` only to known Unix shells on macOS), dispose terminal attachment cancellation tokens while sending idle typing synchronously, interrupt in-progress pastes on their own session, retire exited default terminals only from their owning conversation, restore drawer focus when revisiting conversations, return focus to the editor after closing remembered terminals, and cancel delayed terminal focus when returning to the Composer.
- **Linux Zed & remote SSH editors**: Support opening workspaces in Zed on Linux, open bound SSH workspaces in native remote editors while keeping saved SSH logins separate from IntelliJ hosts, and exclude stale LiberCode AppImage entries from child search paths.

#### Claude, Codex, Pi, ACP & MCP Orchestration
- **Claude parity upgrades**: Compact native Claude history without consuming the composer draft, parse/restore Claude task checklists and sync updates from confirmed local child tasks, apply a selected Claude model before guiding an active session, carry explicit skill and file context across split inputs, show cold resume refusals without altering the source thread, and scope stale-context guidance to the exact current composer.
- **Codex, Pi & ACP improvements**: Stop the exact acknowledged Codex turn once started, enforce exact Fast-steer admission, continue confirmed Codex sessions only on explicit request, retire parked connections and fence older instance leases, decouple context-window capacity corrections from counter deduplication, expand local Pi skills without mutating authored prompts, retain trusted ACP terminal exit codes with silent prompt retirement/resume, and recognize Antigravity version prefixes.
- **MCP catalog & error hardening**: Bound public MCP errors to 1,000 runes while keeping catalog diagnostics internal, summarize unfiltered `orchestrator_capabilities` without dropping favorites or pinned choices, expose explicit model fast mode in the read-only catalog, and return status receipts on `t3_thread_list` only for caller-owned children.

#### Startup Recovery, Schedules & Auto-Updater
- **Non-destructive startup recovery & storage preflight**: Reuse a single read connection for desktop database initialization preflight, offer non-destructive recovery for expected local startup storage failures, recover valid local history beside unreadable entries, and tolerate unreadable `SettledAt` timestamps.
- **Schedules & update UX**: Preserve explicit reasoning effort when authoring schedules on the same model, clean only schedules still bound to permanently deleted conversations, retain update notices for the same download digest, report cancel progress accurately, keep legacy release notes identifiable, and make sent attachment snapshot names portable.

## 0.1.40

### 中文

#### 右侧检查器内置文件编辑与保存保护
- 支持在右侧检查器内直接编辑并原子保存已有本地文本文件。
- 为本地文本编辑增加防抖自动保存，保存发生冲突时完整保留本地草稿，并在重新打开已提交草稿时不触发误报冲突。
- 原子保存时尊重只读文件权限，写权限恢复后自动续存挂起的编辑内容。
- 在切换会话、关闭检查器、关闭文件面板、切换检查器标签页、打开其他文件或返回文件树之前，自动等待进行中的自动保存并完成草稿刷盘。
- 取消后续编辑时重新加载磁盘已提交预览；较早保存落盘后重新打开文件仍保留最新编辑内容。

#### Git 差异面板与比较基准
- 差异面板支持搜索并选择本地分支及远程追踪分支作为比较基准，并以实际比较基准标注工作区差异、在会话详情中显示真实追踪引用。
- 支持从差异面板点击文件名直接打开工作区内变更文件（含嵌套检出文件），并支持按活动项目复制相对差异路径。
- 恢复差异面板阅读位置到同一文件行，修复差异首次展开内容晚到导致不可用的问题，并将展开状态绑定到对应文件作用域。
- 隐藏差异面板或切换会话时自动取消正在执行的差异读取与比较基准查询，展示等待中与空状态，并在检出目录消失时清理过期差异行。
- 支持空仓库首次提交前显示暂存区变更、读取符号 `HEAD`，并在提交后自动刷新已打开的差异视图。
- 改进结构化差异准确性：保留空行上下文与精确行号、保留字面源码标记、正确显示重命名路径、对二进制变更给出说明而不提供文本块暂存、过滤超大未跟踪文件与未初始化嵌套仓库、区分差异不可用与干净工作区，以及为截断预览标注未完整提示。

#### 分支管理、工作树与 GitLab 集成
- 本地分支选择器支持精确搜索并在打开时自动刷新，分支列表严格绑定到当前选中的本地检出目录。
- 同一检出目录的分支切换与拉取操作互斥，拉取始终绑定原检出分支且反馈归属原目录；切换分支时不再误恢复同名文件。
- 仅在可验证上游配置时执行拉取，完善拉取失败、本地变更阻塞切换及过期推送（标明已评审分支）的可操作诊断；推送前验证远端分支状态并在发布结果中展示本地与远端分支。
- 受管工作树按配置的仓库目录分组，支持通过 Git 解析已跟踪工作树别名、保留分支名中的字面引用命名空间与自定义名称并拦截冲突；基准缺失时提前报错，创建前响应取消请求，仅清理精确的过期注册，并在多仓库任务或自动清理授权过期时保护共享工作树与检出目录。
- GitLab 集成遵循 `Retry-After` 响应头限流与重试指引、无需额外请求即可标记来自 fork 的合并请求，并保留精确的本地 Issue 引用。

#### 搜索、命令面板与会话体验
- 命令面板支持跨会话标题、项目名与分支名联合搜索，支持连写相邻词匹配并逐段高亮命中部分。
- 持久化搜索索引支持助手渲染后的链接文本、保留字面代码片段，与附件卡片共享展示索引；在分页截断前忽略损坏记录，排除隐藏输入与未完成回复，并将仅包含无人值守唤醒输出的会话排在同等相关会话之后。
- 恢复已有会话分叉的继承历史标识，并将继承历史排除在“编辑并分叉”目标之外。
- 已发送图片展示自动去重且不改动底层附件回执；输入框在边界位置将翻页键平滑交还时间线；键盘唤起的侧栏会话菜单锚定到对应行并支持空格键触发。

#### 内置终端与 Linux 桌面集成
- 内置终端串行化剪贴板粘贴与后续击键顺序，同时保证 `Ctrl+C` 在等待剪贴板时仍可立即中断；修复 Linux 下 `Ctrl+Space` 和 `Ctrl+@` 发送 NUL 字节。
- 独立终端脱离继承的终端复用器（如 tmux/screen）会话，Linux 下按精确配置路径启动 Bash/Zsh 并使用匹配启动参数；默认终端仅在所属会话内复用，打开前自动恢复受管检出目录且不隐式回退到其他目录。
- Linux 桌面支持在系统文件管理器中定位选中文件、在新窗口打开 VS Code 工作区、从检查器文件引用按精确行号和列号跳转 VS Code、保留带锚点文件 URI 的字面路径，并在启动子应用时剥离 AppImage 运行时与 Electron Node 模式环境变量。

#### 应用自动更新可靠性
- 更新下载改用 60 秒无进度空闲超时，不再限制慢速但持续推进的传输；断流后支持对已校验安装包断点续传并限制最大重试次数，传输超时重试不丢失已下载范围。
- 支持在满页预发布版本之后继续查找正式版更新；在发布源过期时保留已校验且完好的新版本地包；拒绝完整下载中未经请求的局部响应，并在下载失败时展示安全的 HTTP 状态信息。
- 官方更新下载期间拒绝并发切换其他版本，将建议安装操作绑定到已校验资产及其生命周期、复检同一更新时保留安全拒绝状态；严格响应取消信号，后台更新轮询失败时自动重试一次而不移除已有更新提示。

#### MCP 编排工具、Codex 与能力目录
- `t3_thread_read` 支持 30 KB 整页 UTF-8 字节预算、按需读取本地历史窗口、`beforePosition` 向前翻页与 `afterPosition`/`beforePosition` 双排他游标边界，空页不再继续返回分页游标；`t3_thread_wait` 截断回复时保护 Unicode 字符边界。
- `t3_thread_list` 支持字节预算分页且不漏行/不丢游标，遵循延后（snooze）与实时活跃状态过滤，并在拉取快照前拦截非法过滤参数；未预期的 MCP 工具内部异常统一收敛为通用错误，不泄露内部堆栈或路径。
- 只读能力目录支持忽略重音组合匹配已配置模型名、按提供方限制模型搜索返回条数并明确返回省略数量，并暴露精确的推理选项 ID 与默认值。
- Codex 集成改进：断开的事件流安全回收并给出重试指引、路由精确原生上下文压缩并展示压缩开始/完成活动、无关会话失败后保留热 Codex 进程，以及仅在所属轮次中说明 Hook 停止原因。

#### 桌面启动、项目配置与本地预览
- 桌面 SQLite 数据库已就绪且 schema/WAL/索引校验一致时跳过启动写初始化，加快桌面端启动速度。
- 本地预览归属判定忽略过期的子进程时间戳；保存项目动作时正确转移独占自动角色；提供方 `PATH` 回退仅追加真实存在的目录。

### English

#### Inspector In-Place File Editing & Guarded Saves
- Edit and atomically save existing local text files directly inside the right-hand inspector.
- Add debounced autosave with conflicted draft retention, read-only file protection, automatic retry when write access returns, and conflict-free rejoining of already committed drafts.
- Automatically await in-flight autosaves and flush pending text edits before switching conversations, closing the inspector or Files pane, switching inspector tabs, opening another file, or returning to the file tree.
- Reload the committed file preview when cancelling later edits, and keep the newest reopened edit after an earlier save lands on disk.

#### Git Diff Panel & Comparison Bases
- Search and select local and remote-tracking branches as comparison bases, label working diffs with their actual comparison base, and show actual tracking refs in thread details.
- Open in-scope changed files (including nested checkouts) directly from the Diff panel, copy project-relative diff paths, and restore the exact diff reading line.
- Cancel hidden or stale diff and comparison-ref queries on hide or conversation switch, show waiting/empty states, keep the first diff expansion usable when content arrives late, and clear stale rows when a checkout disappears.
- Show staged changes before a repository's first commit, read symbolic `HEAD`, and refresh the open Diff view after committing.
- Improve structured diff accuracy: preserve blank context lines, exact line numbers, literal source markers, and renamed paths; explain binary changes without text hunk staging; omit oversized untracked files and unborn nested repos; mark truncated previews as incomplete; and separate repo-relative vs. project-relative scopes.

#### Branch Management, Worktrees & GitLab Integration
- Search exact local Git branches and refresh branch choices on picker open, keeping branch lists bound to the selected local checkout.
- Make branch selection and pull mutually exclusive per checkout, keep in-flight pulls and feedback scoped to their owning checkout, and switch branches without restoring same-named files.
- Pull only verified upstreams with actionable failure diagnostics, verify remote branches before reporting an earlier push as current, show local and remote branches in publication results, and name the reviewed branch when refusing stale pushes.
- Group managed worktrees under their configured repository directory, preserve custom branch names and literal ref namespaces, fail early on missing bases or collisions, honor cancellation before claiming worktrees, clear only exact stale registrations, and protect shared active checkouts across multi-repo tasks.
- Honor GitLab `Retry-After` headers and retry guidance, mark merge requests from forks without extra reads, and preserve exact local issue references.

#### Search, Command Palette & Conversation Experience
- Search conversation palette entries across title, project, and branch with adjacent-word matching and segmented highlights.
- Index rendered assistant link labels while preserving literal code, share displayed attachment indices between cards and sidebar search, filter out hidden inputs, unfinished replies, and malformed records before limiting, and rank unattended wake-only output below equally relevant conversations.
- Restore inherited history identity for existing conversation forks and keep inherited history out of edit-to-fork targets.
- Deduplicate sent image display without mutating attachment receipts, hand composer page keys to the timeline at scroll boundaries, and anchor keyboard thread menus to their row with Space activation.

#### Integrated Terminal & Linux Desktop Integration
- Preserve clipboard paste and keystroke ordering in the native terminal (while letting `Ctrl+C` interrupt immediately) and send NUL bytes for `Ctrl+Space` and `Ctrl+@` on Linux.
- Isolate standalone terminals from inherited multiplexer sessions, launch configured Linux Bash/Zsh paths with matching startup options, scope default terminal reuse to the owning conversation, and restore managed checkouts without falling back to an implicit directory.
- Reveal selected files in Linux file managers, open Linux VS Code workspaces in a new window, open inspector citations at their exact VS Code line and column, preserve literal paths in anchored file URIs, and strip AppImage runtime and Electron Node variables from child launches.

#### Application Updater Reliability
- Replace hard download caps with a 60-second idle watchdog so slow active transfers finish cleanly, resume verified downloads after midstream stalls with bounded retries, and preserve download ranges across transport timeouts.
- Find stable updates hidden behind full prerelease pages, retain intact newer local packages across stale feeds, reject unsolicited partial responses, and show safe HTTP status codes on failure.
- Prevent concurrent downloads while an official update is in progress, bind advisory install attempts to the verified asset lifetime, retain safe install refusals on recheck, respect cancellation after late failures, and retry a failed background poll once without dropping the update offer.

#### MCP Orchestration Tools, Codex & Model Catalog
- Enforce a 30 KB UTF-8 response byte budget in `t3_thread_read` and `t3_thread_list`, read only the requested history window, support `beforePosition` backward paging and dual exclusive cursors, stop advertising pagination on empty pages, and preserve Unicode boundaries when clipping `t3_thread_wait` replies.
- Reject invalid thread list filters early, honor snooze and live-activity states in `t3_thread_list`, and keep unexpected MCP handler errors private.
- Match configured model names regardless of accent composition in the read-only catalog, bound per-provider model search results with explicit omitted counts, and expose exact reasoning option IDs and defaults.
- Improve Codex disconnected stream retirement and retry guidance, native compaction routing and activity display, warm process preservation after unrelated failures, and owning-turn hook stop explanations.

#### Desktop Startup, Project Config & Local Preview
- Skip write initialization on startup when the desktop SQLite database already has a verified schema, WAL mode, and search index receipt.
- Ignore stale child process stamps in local preview ownership, transfer exclusive automatic roles when saving project actions, and append only existing provider `PATH` fallback directories.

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
