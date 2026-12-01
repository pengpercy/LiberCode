using LiberCode.Contracts;

namespace LiberCode.ViewModels;

internal static class DemoConversation
{
    public static string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Projects", "LiberCode");

    private static readonly InlineFileReference ModelPickerFile =
        new("ProviderModelPicker.axaml", Path.Combine(Root, "src", "LiberCode", "Views", "ProviderModelPicker.axaml"), "L42", "7.1 KB", "AXAML");

    private static readonly InlineFileReference ComposerFile =
        new("Composer.axaml", Path.Combine(Root, "src", "LiberCode", "Views", "Composer.axaml"), "L9", "5.4 KB", "AXAML");

    private static readonly InlineFileReference AppIcon =
        new("app_icon_macos.png", Path.Combine(Root, "src", "LiberCode", "Assets", "Branding", "app_icon_macos.png"), null, "184 KB", "PNG");

    public static readonly InlineFileReference[] Files = [ModelPickerFile, ComposerFile, AppIcon];

    public static readonly TurnActivityItem[] Activities =
    [
        new("read", ActivityKind.ReadOrSearch, "读取 ProviderModelPicker.axaml", "检查模型列表和键盘焦点的入口。", "10:24:03"),
        new("search", ActivityKind.Command, "rg -n \"ModelSearch|PickerModels\" src/LiberCode", "搜索模型筛选和键盘导航。", "10:24:09",
            CommandOutput: "ProviderModelPicker.axaml:30: ModelSearchField\nProviderModelPicker.axaml:42: PickerModels"),
        new("reason", ActivityKind.Reasoning, "检查键盘焦点的切换顺序", "在保持提供方导航的同时，打开弹出面板后聚焦搜索框。", "10:24:12"),
        new("picker", ActivityKind.FileEdit, ModelPickerFile.FileName, "更新模型列表和焦点处理。", "10:24:17", 12, 4),
        new("composer", ActivityKind.FileEdit, ComposerFile.FileName, "从输入框恢复键盘焦点。", "10:24:21", 5, 2),
        new("test", ActivityKind.Command, "dotnet test --filter ModelPicker", "退出码 0", "10:24:33",
            CommandOutput: "Passed!  Failed: 0, Passed: 12, Skipped: 0, Total: 12.")
    ];

    public const string Markdown = """
        我更新了模型选择器，并验证了键盘导航。

        相关文件 [ProviderModelPicker.axaml:42](ProviderModelPicker.axaml:42) · [Composer.axaml:9](Composer.axaml:9)

        [app_icon_macos.png](app_icon_macos.png) · [键盘焦点文档](https://docs.avaloniaui.net/docs/concepts/input/focus)
        """;

    private const string EnglishMarkdown = """
        I updated the model picker and verified keyboard navigation.

        Related files [ProviderModelPicker.axaml:42](ProviderModelPicker.axaml:42) · [Composer.axaml:9](Composer.axaml:9)

        [app_icon_macos.png](app_icon_macos.png) · [Keyboard focus documentation](https://docs.avaloniaui.net/docs/concepts/input/focus)
        """;

    public static string TranslateMarkdown(string value) => UiText.IsEnglish && value == Markdown ? EnglishMarkdown : UiText.T(value);
}
