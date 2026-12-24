using System.Text.Json;
using Almanac.App;
using Almanac.App.ViewModels;
using Almanac.Core;
using static Almanac.Core.Tests.LocalDataStoreTests;

namespace Almanac.Core.Tests;

/// <summary>Real headless settings VM, persistence and scheduler; injected fake HTTP only.</summary>
public sealed class ThemeSettingsTests
{
    [Fact]
    public void ExternalBindingRefreshDoesNotMakeTheHexFieldDirtyOrEchoThemeDefault()
    {
        using var f = new Fixture();
        using var http = new HttpClient(new Handler((_, _) => throw new Exception("Unexpected HTTP")));
        using var store = f.Create(http);
        f.Dispatcher.Invoke(() =>
        {
            var vm = new SettingsViewModel(store);
            vm.ObserveStore();
            vm.SetSystemAppearance(true);
            Assert.Equal("#0A84FF", vm.CustomAccent);
            Assert.False(vm.HasCustomAccentDraft);
            store.SetThemeSelection(new("ocean")); // Simulate an observed remote selection.
            Assert.Equal("#3CC4E6", vm.CustomAccent);
            Assert.False(vm.HasCustomAccentDraft);
            Assert.True(vm.CommitCustomAccentDraft()); // Losing focus with no user edits.
            Assert.Null(store.ThemeSelection.AccentOverride);
            vm.SetSystemAppearance(false);
            Assert.Equal("#0E7C9B", vm.CustomAccent);
            vm.CustomAccent = "#123456";
            vm.SetSystemAppearance(true);
            Assert.Equal("#123456", vm.CustomAccent); // A real draft survives a system-mode switch.
            Assert.True(vm.CommitCustomAccentDraft());
            Assert.Equal("#123456", store.ThemeSelection.AccentOverride);
            Assert.False(vm.HasCustomAccentDraft);
            vm.StopObservingStore();
            return true;
        });
    }

    [Fact]
    public void FailedThemeSaveRollsBackAndTheSameChoiceCanBeRetried()
    {
        using var f = new Fixture();
        using var http = new HttpClient(new Handler((_, _) => throw new Exception("Unexpected HTTP")));
        using var store = f.Create(http);
        f.Dispatcher.Invoke(() =>
        {
            var vm = new SettingsViewModel(store);
            var changes = 0;
            store.Changed += (_, _) => changes++;
            var obstructedPath = Path.Combine(f.Root, "store.json");
            Directory.CreateDirectory(obstructedPath);
            vm.SelectTheme("paper");
            Assert.Equal(new ThemeSelection(), store.ThemeSelection);
            Assert.Equal("classic", vm.SelectedThemeId);
            Assert.True(vm.CanChangeAppearance);
            Assert.NotEmpty(vm.ThemeError);
            Assert.Equal(0, changes);
            Directory.Delete(obstructedPath);
            vm.SelectTheme("paper");
            Assert.Equal("paper", store.ThemeSelection.ThemeId);
            Assert.Empty(vm.ThemeError);
            Assert.Equal(1, changes);
            using var reloaded = new LocalDataStore(false, f.Root, http, f.Dispatcher, new FakeProtector(), startScheduler: false);
            Assert.Equal(store.ThemeSelection, reloaded.ThemeSelection);
            return true;
        });
    }

    [Fact]
    public void CatalogAndQuickAccentsMatchSpecificationWithoutCreatingALocalTheme()
    {
        using var f = new Fixture();
        using var http = new HttpClient(new Handler((_, _) => throw new Exception("Unexpected HTTP")));
        using var store = f.Create(http);
        f.Dispatcher.Invoke(() =>
        {
            var vm = new SettingsViewModel(store);
            Assert.Equal(new ThemeSelection(), vm.ThemeSelection);
            Assert.Equal(new[] { "classic", "midnight", "paper", "ocean", "forest", "sunset" }, vm.Themes.Select(t => t.Id));
            Assert.Equal(new[] { "#FF3B30", "#FF9500", "#FFCC00", "#34C759", "#00C7BE", "#007AFF", "#5E5CE6", "#FF2D55" }, vm.QuickAccentColors);
            Assert.Equal(new[] { "light", "dark", "auto" }, vm.AppearanceChoices);
            Assert.Equal("classic", vm.SelectedThemeId);
            Assert.Equal("auto", vm.SelectedAppearance);
            Assert.True(vm.IsThemeDefaultAccent);
            Assert.True(vm.CanChangeAppearance);
            Assert.Empty(vm.AppearanceNote);
            vm.SelectedAppearance = "auto"; // Initial two-way mode binding is not an explicit theme choice.
            vm.SelectedAppearance = "unsupported";
            vm.SelectTheme("unsupported");
            Assert.False(Directory.Exists(f.Root));
            return true;
        });
    }

    [Theory]
    [InlineData("classic", null, "")]
    [InlineData("midnight", "dark", "Midnight is always dark")]
    [InlineData("paper", "light", "Paper is always light")]
    [InlineData("ocean", null, "")]
    [InlineData("forest", null, "")]
    [InlineData("sunset", null, "")]
    public void ForcedModeDisablesControlAndPreservesTheUsersModePreference(string id, string? forced, string note)
    {
        using var f = new Fixture();
        using var http = new HttpClient(new Handler((_, _) => throw new Exception("Unexpected HTTP")));
        using var store = f.Create(http);
        f.Dispatcher.Invoke(() =>
        {
            var vm = new SettingsViewModel(store) { SelectedAppearance = "auto" };
            vm.SelectTheme(id);
            Assert.Equal(forced is null, vm.CanChangeAppearance);
            Assert.Equal(note, vm.AppearanceNote);
            Assert.Equal(forced ?? "auto", vm.SelectedAppearance);
            vm.SelectedAppearance = "dark";
            Assert.Equal(forced is null ? "dark" : "auto", store.ThemeSelection.Appearance);
            Assert.Equal(forced ?? "dark", vm.SelectedAppearance);
            vm.SelectTheme("classic");
            Assert.True(vm.CanChangeAppearance);
            Assert.Empty(vm.AppearanceNote);
            Assert.Equal(forced is null ? "dark" : "auto", vm.SelectedAppearance);
            return true;
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("#123")]
    [InlineData("112233")]
    [InlineData("#12345678")]
    [InlineData("#GG1234")]
    [InlineData(" #123456")]
    [InlineData("#123456 ")]
    [InlineData("red")]
    [InlineData(null)]
    public void InvalidCustomAccentDoesNotMutatePersistOrNotify(string? value)
    {
        using var f = new Fixture();
        using var http = new HttpClient(new Handler((_, _) => throw new Exception("Unexpected HTTP")));
        using var store = f.Create(http);
        f.Dispatcher.Invoke(() =>
        {
            var vm = new SettingsViewModel(store);
            vm.SelectTheme("ocean");
            var before = store.ThemeSelection;
            var path = Path.Combine(f.Root, "store.json");
            var disk = File.ReadAllBytes(path);
            var changes = 0;
            store.Changed += (_, _) => changes++;
            vm.Changed += (_, _) => changes++;
            Assert.False(vm.TrySetCustomAccent(value));
            Assert.Contains("#RRGGBB", vm.ThemeError);
            Assert.Equal(before, store.ThemeSelection);
            Assert.Equal(disk, File.ReadAllBytes(path));
            Assert.Equal(0, changes);
            return true;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CustomQuickAndDefaultAccentsApplyImmediatelyWithoutSavingOtherDrafts(bool demo)
    {
        using var f = new Fixture();
        using var http = new HttpClient(new Handler((_, _) => throw new Exception("Unexpected HTTP")));
        using var store = f.Create(http, demo: demo);
        f.Dispatcher.Invoke(() =>
        {
            var vm = new SettingsViewModel(store);
            var home = store.HomeAddress;
            vm.HomeAddress = "Uncommitted general/travel draft";
            vm.SelectTheme("paper");
            Assert.True(vm.TrySetCustomAccent("#abcdef"));
            Assert.Equal("#ABCDEF", vm.AccentOverride);
            Assert.Equal("#ABCDEF", vm.CustomAccent);
            Assert.Equal(new ThemeSelection("paper", "#ABCDEF", "auto"), store.ThemeSelection);
            Assert.False(vm.IsThemeDefaultAccent);
            Assert.Empty(vm.ThemeError);
            foreach (var color in vm.QuickAccentColors)
            {
                Assert.True(vm.SetAccent(color));
                Assert.Equal(color, store.ThemeSelection.AccentOverride);
            }
            Assert.True(vm.SetAccent(null));
            Assert.Null(store.ThemeSelection.AccentOverride);
            Assert.True(vm.IsThemeDefaultAccent);
            Assert.Equal(home, store.HomeAddress);
            if (demo) Assert.False(Directory.Exists(f.Root));
            else
            {
                using var loaded = new LocalDataStore(false, f.Root, http, f.Dispatcher, new FakeProtector(), startScheduler: false);
                Assert.Equal(store.ThemeSelection, loaded.ThemeSelection);
            }
            return true;
        });
    }

    [Fact]
    public void ObservedExternalSelectionRefreshesControlsWithoutOverwritingIt()
    {
        using var f = new Fixture();
        using var http = new HttpClient(new Handler((_, _) => throw new Exception("Unexpected HTTP")));
        using var store = f.Create(http);
        f.Dispatcher.Invoke(() =>
        {
            var vm = new SettingsViewModel(store);
            var properties = new List<string?>();
            vm.PropertyChanged += (_, e) => properties.Add(e.PropertyName);
            vm.ObserveStore();
            store.SetThemeSelection(new("midnight", "#abcdef", "light"));
            Assert.Equal("midnight", vm.SelectedThemeId);
            Assert.Equal("dark", vm.SelectedAppearance);
            Assert.Equal("Midnight is always dark", vm.AppearanceNote);
            Assert.False(vm.CanChangeAppearance);
            Assert.Equal("#ABCDEF", vm.CustomAccent);
            Assert.Equal("light", store.ThemeSelection.Appearance);
            Assert.Contains(nameof(vm.ThemeSelection), properties);
            Assert.Contains(nameof(vm.CanChangeAppearance), properties);
            Assert.Contains(nameof(vm.SelectedAppearance), properties);
            vm.StopObservingStore();
            properties.Clear();
            store.SetThemeSelection(new("paper"));
            Assert.Empty(properties);
            return true;
        });
    }

    [Theory]
    [InlineData("theme")]
    [InlineData("accent")]
    [InlineData("mode")]
    public async Task SelectionChangePersistsNotifiesAndSchedulesDebouncedSync(string control)
    {
        using var f = new Fixture();
        var clock = new SyncSchedulerTests.ManualClock();
        var pushed = new TaskCompletionSource<SyncRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new FakeServer();
        using var responder = server.Client();
        using var http = new HttpClient(new Handler(async (request, ct) =>
        {
            Assert.Equal("fake.invalid", request.RequestUri!.Host);
            if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath == "/v1/changes")
            {
                var body = await request.Content!.ReadAsStringAsync(ct);
                var batch = JsonSerializer.Deserialize<PushRequest>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                foreach (var record in batch.Records.Where(r => r.Type == "theme")) pushed.TrySetResult(record);
                request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            }
            var copy = new HttpRequestMessage(request.Method, request.RequestUri) { Content = request.Content };
            foreach (var header in request.Headers) copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
            return await responder.SendAsync(copy, ct);
        }));
        using var store = f.Create(http, clock: clock);
        await store.PairAsync("http://fake.invalid", "ABCDEFGH");
        store.ErrorChanged += (_, _) => { if (!store.SyncBusy && pushed.Task.IsCompleted) finished.TrySetResult(); };
        var expected = control switch
        {
            "theme" => new ThemeSelection("ocean"),
            "accent" => new ThemeSelection("classic", "#ABCDEF"),
            _ => new ThemeSelection("classic", null, "dark")
        };
        f.Dispatcher.Invoke(() =>
        {
            var vm = new SettingsViewModel(store);
            var changes = 0;
            vm.Changed += (_, _) => changes++;
            if (control == "theme") vm.SelectedThemeId = "ocean";
            else if (control == "accent") Assert.True(vm.TrySetCustomAccent("#abcdef"));
            else vm.SelectedAppearance = "dark";
            Assert.Equal(expected, store.ThemeSelection);
            Assert.Equal(1, changes);
            using var saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(f.Root, "store.json")));
            Assert.Equal(expected, saved.RootElement.GetProperty("Preferences").GetProperty("ThemeSelection").Deserialize<ThemeSelection>());
            return true;
        });
        clock.Advance(TimeSpan.FromMilliseconds(1499));
        Assert.False(pushed.Task.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        var record = await pushed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("prefs:theme", record.Id);
        Assert.Equal(expected, JsonSerializer.Deserialize<ThemeSelection>(record.Payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Single(server.Pushed.Where(r => r.Type == "theme"));
    }
}
