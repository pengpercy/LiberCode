# Avalonia 12 跨平台避坑与开发习惯备忘（同步自 PostDesk 实机联调）

> 本文是平台经验参考，不是 LiberCode 平台验收记录。现行更新行为见 [应用更新](APPLICATION_UPDATES.md)，待验项见 [当前差距总账](CURRENT_GAP_AUDIT.md)。

> 来源：PostDesk（`.NET 10 + Avalonia 12.2 + Fluent2Theme + NativeAOT`）在 macOS / Windows 11 / Linux (Ubuntu X11) 实机联调验证总结，供 LiberCode 后续跨平台打磨与自查使用。

## 1. Windows 11 样式与标题栏
- **`WindowDrawnDecorations` 最大化/还原按钮**：Fluent2 `Button#PART_MaximizeButton` 内部 `Path` 为 LocalValue，不能通过普通 `Style` 覆写 `Content`/`Data`。需直接覆写 `chrome|WindowDrawnDecorations /template/ Button#PART_MaximizeButton` 的 `Template`，保留 `Height="40"` 与 `Background="Transparent"`，两个 `10×10` 圆角 `Path` 不写本地 `IsVisible`，通过 `:maximized` 样式切换；内部容器避免命名为 `PART_ContentPresenter`（防 `AVLN2207`）。
- **混排等宽字体基线对齐**：Windows 下 `Consolas 10px` 与 `Segoe UI 12px` 同设固定 `LineHeight` 时小号等宽字形偏上，需去掉固定 `LineHeight` 并在 Windows 专属样式中按像素微调 `Margin`。
- **`ToggleSwitch` 自定义 `ControlTheme`**：去掉左右 `OffContent`/`OnContent` 占位实现右对齐时，滑块必须包在 `<Canvas x:Name="PART_SwitchKnobBounds"><Panel x:Name="PART_MovingKnobs">...</Panel></Canvas>` 中以防 `AVLN2205`。

## 2. Linux (X11 / CSD) 桌面适配
- **左侧窗口按钮安全宽度**：Linux 自绘 3 枚圆形按钮约占 `98px`（高于 macOS 红绿灯 `78px`），需提供分平台 `LeftCaptionInset`（macOS `78px`，Linux 3 按钮 `105px`；2 按钮弹窗约 `80px`）。
- **`CanMaximize="False"` 隐藏最大化按钮**：在 Linux 标题栏模板的 `Button#PART_MaximizeButton` 上直接绑定 `IsVisible="{Binding $parent[Window].CanMaximize, FallbackValue=True}"`，不可最大化弹窗显式设 `CanMaximize="False"`。
- **圆角与合成器**：无合成器 X11 下自动退化直角防黑角；远端无头截图建议起 `Xvfb ... +extension Composite +extension RENDER` + `xfwm4 --compositor=on`。
- **单实例互斥**：Windows 使用命名 `Mutex`，Linux / macOS 改用独占 `FileStream`（`FileShare.None` 内核级 `flock`）锁定 `{ApplicationData}/{AppId}/instance.lock`，Unix `NamedPipe` 名称拼上用户名，检测逻辑放在 `Program.Main` 启动 Avalonia 之前。

## 3. 通用 UI 与本地化
- 非毛玻璃弹层需加 `.solid` 覆写避免误用 `MenuGlass` 半透明背景；`FlyoutPresenter` 显式指定 `FontFamily` / `FontSize` / `Foreground`。
- 语言设置支持「跟随系统（Match System）」，所有下拉项与 macOS `NativeMenu` 统一走实时本地化集合。

## 4. 日常调试与跨平台测试习惯
- 日常调试、构建和测试均使用托管 .NET，包括 Release 配置。仅 `dotnet publish -c Release -r <RID>` 启用 Native AOT，可用 `-p:DisableAOT=true` 发布托管版本。
- 在 macOS 上执行跨平台 `-r win-x64` / `-r linux-x64` publish 后，运行一次本地 `dotnet build` 恢复 macOS 的 `project.assets.json`。
- 远端真机测试完成后清理本地 `/tmp` 截图及远端临时目录/日志。

---

## 5. 应用内自动更新架构与非打扰式交互设计（同步自 PostDesk / KeeDesk）

### 底层架构（纯托管 · 100% NativeAOT 兼容）
- **AOT 安全版本读取 (`AppVersionProvider`)**：优先读取 `AssemblyInformationalVersionAttribute`（去除 `+commitHash` 与 `v` 前缀后 `Version.TryParse`），降级读取 `Assembly.GetName().Version`。
- **GitHub Releases API 检查与流式下载 (`UpdateService`)**：
  - 使用 `System.Text.Json` 源生成 (`JsonSerializerContext`) 反序列化 Releases JSON，过滤 `draft` / `prerelease`，按 `Version` 倒序对比。
  - 列表拉取 15s 超时，流式下载用独立 `HttpClient`（10min 超时、`HttpCompletionOption.ResponseHeadersRead` + 16KB buffer + `IProgress<double>` 实时回调百分比），启用系统代理与自动解压。
- **跨平台资产匹配与原地替换**：按 `OSPlatform` + `RuntimeInformation.ProcessArchitecture` 匹配对应资产（macOS `osx-arm64/x64` `.zip`/`.dmg`、Windows `win-x64/arm64` `.zip`、Linux `.AppImage`/`.deb`/`.rpm`）；可自覆盖形态通过退出后平台脚本原地替换并重启，`.deb`/`.rpm` 等包管理器形态降级打开下载/发布页。

### 非打扰式更新指示交互
- **顶栏/侧栏常驻升级胶囊 (Update Pill)**：仅在 `HasUpdateAvailable` 时显示，默认紧凑展示 `↑ 0.2.0`，下载中原地变为实时百分比 `42%`；点击展开非模态 `Flyout`（新版本 Badge、可滚动双语 Release Notes、`ProgressBar`、查看发布页 & 立即更新并重启按钮）。
- **首次发现轻量可关闭 Toast 横幅**：启动静默检查首次发现新版本时非阻塞提示；关闭横幅后升级胶囊仍常驻。
- **设置 → 关于统一联动**：与升级胶囊共享同一份 ViewModel 状态（自动检查开关、手动检查按钮、下载进度、更新日志）。
- **CHANGELOG 联动**：`CHANGELOG.md` 采用 `## <version>` 分节中英双语格式，由 `.github/workflows/release.yml` 自动提取写入 GitHub Release `body`。

---

## 6. 自定义标题栏双击最大化竞态避坑
- 在带有 `chrome:WindowDecorationProperties.ElementRole="TitleBar"` 的标题栏中，**不要**在 `PointerPressed` 手动切换 `WindowState`；仅在 `e.ClickCount == 1` 时调用 `BeginMoveDrag(e)` 并标记 `e.Handled = true`，双击直接放行给系统原生标题栏处理。

---

## 7. 输入类控件（TextBox / ComboBox / NumericUpDown）Fluent 样式统一规范
- **`TextBox`**：基础设 `MinHeight="0"`、`CornerRadius="6"`、`BorderThickness="1"`，覆盖 `TextBox:not(:disabled) /template/ Border#PART_BorderElement` 绑定 `{TemplateBinding}` 防止 Fluent 强加 2px 粗底边；焦点态统一 1px 强调边框；内嵌单元格输入框（`.cell`）用透明背景与边框防框套框。
- **`NumericUpDown`**：重写 `Template` 为单一外层 `Border#NumericFrame`（`:focus-within` 高亮）+ 右侧 20px 紧凑微调器，内部 `PART_TextBox` 零边框透明背景。
- **`ComboBox`**：隐藏默认 `Rectangle#Pill` 与 `Border#HighlightBackground`；`:dropdownopen /template/ Border#PopupBorder` 统一不透明底色、1px 描边、`CornerRadius="7"`、`Padding="3"`。
- **`ComboBoxItem` / `ListBoxItem` 去左侧 3px 强调色竖条**：替换默认模板并设 `FocusAdorner="{x:Null}"`，统一采用柔和圆角整行选中底色（`SelectedRowBrush`）。

---

## 8. 标准 4-Workflow CI/Release 流水线
- `ci.yml` 在打包前增加 `ubuntu-latest` 的 `dotnet test` 门禁，`build.yml` + `macos.yml` 保持与 KeeDesk/PostDesk 一致的 13 产物全平台 NativeAOT 矩阵，`release.yml` 自动提取双语 `CHANGELOG.md` 幂等发布。

---

## 9. 跨平台应用图标规范
- **macOS (`app_icon_macos.png` → `App.icns`)**：1024×1024 四周留约 10%（100px）透明安全边距，由 `package.osx-app.sh` 生成 `.icns`。
- **Windows (`app_ico.ico`)**：满铺画布，包含 `16/24/32/48/64/128/256` 七种分辨率，供可执行文件和窗口使用。
- **Linux (`app_icon.png`)**：满铺画布，供窗口及软件包使用。DEB 和 RPM 的启动器读取 `/usr/share/icons/LiberCode.png`，AppImage 的启动器读取包内的 `dev.libercode.app.png`。
