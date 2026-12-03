# Changelog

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
