using System.Text.Json;
using Almanac.Core;
namespace Almanac.Core.Tests;
public class TemplateSyncTests
{
    [Fact] public async Task RemoteTemplatesDoNotEchoAndDeleteAfterRestart()
    {
        using var f=new LocalDataStoreTests.Fixture();var server=new LocalDataStoreTests.FakeServer();using var http=server.Client();
        var t=new EventTemplate {Name="Shared",Title="Shared",StartTime="09:00"};var id="template:"+t.Id;
        server.Pulls.Enqueue([LocalDataStoreTests.Remote(id,"template",AlmanacSyncAdapter.Encode(t.Payload))]);
        using(var store=f.Create(http)) {await store.PairAsync("http://fake.invalid","ABCDEFGH");Assert.Single(store.Templates);await store.SyncNowAsync();Assert.DoesNotContain(server.Pushed,r=>r.Type=="template");}
        using(var store=f.Create(http)) {Assert.Single(store.Templates);f.Dispatcher.Invoke(()=>store.DeleteTemplate(t.Id));await store.SyncNowAsync();Assert.True(Assert.Single(server.Pushed.Where(r=>r.Type=="template")).Deleted);}
        using(var store=f.Create(http)) {Assert.Empty(store.Templates);await store.SyncNowAsync();Assert.Single(server.Pushed.Where(r=>r.Type=="template"));}
    }
    [Fact] public async Task UpgradeHydratesFormerlyUnknownLedgerBeforeFirstPush()
    {
        using var f=new LocalDataStoreTests.Fixture();var server=new LocalDataStoreTests.FakeServer();using var http=server.Client();
        var t=new EventTemplate {Name="Retained",Title="Retained"};var id="template:"+t.Id;
        var record=LocalDataStoreTests.Remote(id,"template",AlmanacSyncAdapter.Encode(t.Payload));
        Directory.CreateDirectory(f.Root);
        File.WriteAllText(Path.Combine(f.Root,"store.json"),JsonSerializer.Serialize(new {Version=1,Events=Array.Empty<CalEvent>(),Preferences=new {ServerUrl="http://fake.invalid"},Sync=new SyncState {Synced=new(){[id]=record}}}));
        using(var store=f.Create(http))
        {
            Assert.Null(store.LastError);Assert.Equal(t.Id,Assert.Single(store.Templates).Id);
            f.Dispatcher.Invoke(()=>{store.SaveSyncToken("dummy-test-only-token");store.SetSyncDeviceId("pc-test");return true;});
            await store.SyncNowAsync();Assert.DoesNotContain(server.Pushed,r=>r.Type=="template");
        }
        using(var store=f.Create(http)){Assert.Single(store.Templates);await store.SyncNowAsync();Assert.DoesNotContain(server.Pushed,r=>r.Type=="template");}
    }
    [Fact] public void InvalidPersistedTemplateProtectsStoreInsteadOfCrashing()
    {
        using var f=new LocalDataStoreTests.Fixture();Directory.CreateDirectory(f.Root);
        var path=Path.Combine(f.Root,"store.json");
        var text=JsonSerializer.Serialize(new {Version=1,Events=Array.Empty<CalEvent>(),Preferences=new {Templates=new[]{new {Id="bad",Name="Bad",Title="Bad"}}}});File.WriteAllText(path,text);
        using var store=f.Create(new HttpClient());Assert.NotNull(store.LastError);f.Dispatcher.Invoke(()=>{store.Save();return true;});Assert.Equal(text,File.ReadAllText(path));
    }
}
