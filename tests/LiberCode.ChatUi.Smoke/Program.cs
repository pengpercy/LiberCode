using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using LiberCode;
using LiberCode.ChatUi.Smoke;

// Deliberately separate from the solution and release workflow. This exercises
// compiled controls on the headless desktop, not macOS or signed-in providers.
AppBuilder.Configure<App>().UseSkia().WithInterFont()
    .With(new FontManagerOptions { DefaultFamilyName = "DejaVu Sans" })
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();

Application.Current!.RequestedThemeVariant = args.Contains("--dark", StringComparer.Ordinal)
    ? ThemeVariant.Dark : ThemeVariant.Light;
var onlyIndex = Array.IndexOf(args, "--only");
var only = onlyIndex < 0 ? null : args.ElementAtOrDefault(onlyIndex + 1);
if (onlyIndex >= 0 && only is not ("messages" or "work" or "composer" or "provider" or "find" or "markdown" or "plan-find"))
    throw new ArgumentException("--only expects messages, work, composer, provider, find, plan-find, or markdown.");

if (only is null or "messages") await ChatControlChecks.SentMessageActions();
if (only is null or "work") ChatControlChecks.WorkDisclosure();
if (only is null or "composer") ChatControlChecks.ComposerSend();
if (only is null or "provider") ChatControlChecks.ProviderPanels();
if (only is null or "find") ChatControlChecks.FindFeedback();
if (only is null or "plan-find")
{
    ChatControlChecks.PlanDisclosure();
    ChatControlChecks.PlanFind();
}
if (only is null or "markdown") ChatControlChecks.StreamedInsights();
Console.WriteLine("Chat controls passed (" + Application.Current.RequestedThemeVariant + ").");
