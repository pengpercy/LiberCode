# Changelog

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
