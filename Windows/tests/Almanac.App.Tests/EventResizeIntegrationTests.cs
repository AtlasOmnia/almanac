using Almanac.App.ViewModels;
using Almanac.Core;
using Almanac.Core.Tests;

namespace Almanac.App.Tests;

/// <summary>Real source-linked VM/store, no WinUI, no HTTP and temporary data.</summary>
public class EventResizeIntegrationTests
{
    private static DateTimeOffset At(int hour, int minute = 0, int second = 0) =>
        CalendarMath.Local(new DateTime(2030, 3, 4, hour, minute, second));

    [Theory]
    [InlineData(15)]
    [InlineData(-500)]
    [InlineData(500)]
    public void EndOnlyCommitMatchesPreviewAndPersists(int delta)
    {
        using var fixture = new LocalDataStoreTests.Fixture();
        using var http = new HttpClient(new LocalDataStoreTests.Handler((_, _) => throw new Exception("Unexpected HTTP")));
        using (var store = fixture.Create(http))
        {
            fixture.Dispatcher.Invoke(() =>
            {
                var item = new CalEvent { ItemID = "resize-test", CalendarID = "personal", Start = At(9, 5, 23), End = At(10, 7, 23) };
                store.Events.Add(item);
                var session = new EventResizeSession(item.Start, item.End);
                var expected = session.Preview(delta, At(0).AddDays(1));
                using var model = new MainViewModel(store);
                model.MoveOrResize(item, session.CommitMinutes, 0, true);
                session.Complete();
                Assert.Equal(At(9, 5, 23), item.Start);
                Assert.Equal(expected, item.End);
                Assert.True(item.End - item.Start >= TimeSpan.FromMinutes(15));
                Assert.False(model.HasError);
                return true;
            });
        }
        using var restarted = fixture.Create(http);
        var persisted = Assert.Single(restarted.Events.Where(e => e.ItemID == "resize-test"));
        var preview = new EventResizeSession(At(9, 5, 23), At(10, 7, 23)).Preview(delta, At(0).AddDays(1));
        Assert.Equal(At(9, 5, 23), persisted.Start);
        Assert.Equal(preview, persisted.End);
    }

    [Fact]
    public void FailedPersistenceRollsBackBothEndpoints()
    {
        using var fixture = new LocalDataStoreTests.Fixture();
        Directory.CreateDirectory(fixture.Root);
        var path = Path.Combine(fixture.Root, "store.json");
        File.WriteAllText(path, "invalid json");
        using var http = new HttpClient(new LocalDataStoreTests.Handler((_, _) => throw new Exception("Unexpected HTTP")));
        using var store = fixture.Create(http);
        fixture.Dispatcher.Invoke(() =>
        {
            var item = new CalEvent { CalendarID = "personal", Start = At(9, 5, 23), End = At(10, 7, 23) };
            store.Events.Add(item);
            var session = new EventResizeSession(item.Start, item.End);
            session.Preview(30);
            using var model = new MainViewModel(store);
            model.MoveOrResize(item, session.CommitMinutes, 0, true);
            Assert.Equal(At(9, 5, 23), item.Start);
            Assert.Equal(At(10, 7, 23), item.End);
            Assert.True(model.HasError);
            Assert.Equal("invalid json", File.ReadAllText(path));
            return true;
        });
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ExistingVmStillGuardsReadOnlyEventsAndCalendars(bool editable, bool writable)
    {
        using var fixture = new LocalDataStoreTests.Fixture();
        using var http = new HttpClient(new LocalDataStoreTests.Handler((_, _) => throw new Exception("Unexpected HTTP")));
        using var store = fixture.Create(http);
        fixture.Dispatcher.Invoke(() =>
        {
            var calendar = store.Calendars.First(c => c.Writable == writable);
            var item = new CalEvent { CalendarID = calendar.Id, Start = At(9), End = At(10), Editable = editable };
            store.Events.Add(item);
            using var model = new MainViewModel(store);
            Assert.False(EventResize.HasHandle(model.CanEdit(item), false));
            model.MoveOrResize(item, 30, 0, true);
            Assert.Equal(At(9), item.Start);
            Assert.Equal(At(10), item.End);
            return true;
        });
    }
}
