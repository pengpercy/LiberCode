using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static async Task T3ProviderRemovalReview()
    {
        var unused = Path.Combine(Path.GetTempPath(), "unused-provider-removal-review-" + Guid.NewGuid().ToString("N"));
        var first = Fixture("first");
        var second = Fixture("second");
        var settings = new SettingsViewModel([first, second], [], new ProviderSetup(unused), new ProviderSecrets(unused), []);
        settings.IsProviderInstanceOpen = true;
        settings.SelectedProvider = new SettingsProvider(first);
        var writes = 0;
        settings.ProviderConfigurationChanged += _ => writes++;
        var review = typeof(SettingsViewModel).GetMethod("ReviewProviderRemovalAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var result = review.ReturnType.GetProperty("Result")!;

        var prompts = new List<string>();
        Require(await Review(instance =>
        {
            prompts.Add(instance.InstanceId);
            return Task.FromResult(false);
        }) is null && prompts.SequenceEqual(["first"]),
            "cancelled confirmation shows exactly the scoped provider and does not return a removal review");

        var response = new TaskCompletionSource<bool>();
        var waiting = Review(instance =>
        {
            prompts.Add(instance.InstanceId);
            return response.Task;
        });
        Require(prompts.SequenceEqual(["first", "first"]) && !waiting.IsCompleted,
            "review waits for acknowledgement of the originally selected instance");
        settings.SelectedProvider = new SettingsProvider(second);
        response.SetResult(true);
        Require(await waiting is null,
            "a stale confirmation cannot be reused when another same-label instance becomes selected");

        settings.SelectedProvider = new SettingsProvider(Fixture("gone"));
        Require(await Review(_ => throw new InvalidOperationException("A missing target must not open confirmation")) is null &&
                writes == 0 && settings.VisibleProviders.Select(row => row.Instance.InstanceId).SequenceEqual(["first", "second"]),
            "a missing registration neither opens confirmation nor changes the synthetic configuration");

        async Task<object?> Review(Func<ProviderInstanceInfo, Task<bool>> confirm)
        {
            var task = (Task)review.Invoke(settings, [confirm])!;
            await task;
            return result.GetValue(task);
        }

        static ProviderInstanceInfo Fixture(string id) => new(id, ProviderDriverKind.Codex, "Same name",
            "", false, false, [], new());
    }
}
