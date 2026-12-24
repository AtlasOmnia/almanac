using System.Net;
using System.Text;
using System.Text.Json;
using Almanac.Core;
namespace Almanac.Core.Tests;

public class SyncSessionTests
{
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    sealed class Handler(Func<HttpRequestMessage,Task<HttpResponseMessage>> respond):HttpMessageHandler
    {protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken c)=>respond(r);}
    static HttpResponseMessage Reply(object obj,HttpStatusCode status=HttpStatusCode.OK)=>new(status){Content=new StringContent(JsonSerializer.Serialize(obj,Json),Encoding.UTF8,"application/json")};
    [Fact] public async Task CycleCanonicalizesThroughApplicationModelsAndDoesNotEchoOrDeleteUnknownTypes()
    {
        var local=new Dictionary<string,LocalItem>{{"prefs:shared",new("prefs","{\"workdayStartHour\":9}")}};
        var state=new SyncState();var pushed=new List<SyncRecord>();int pulls=0;int persists=0;
        using var http=new HttpClient(new Handler(async request=>
        {
            Assert.Equal("Bearer test-only",request.Headers.Authorization?.ToString());
            if(request.Method==HttpMethod.Post)
            {
                var body=JsonSerializer.Deserialize<PushRequest>(await request.Content!.ReadAsStringAsync(),Json)!;
                pushed.AddRange(body.Records);
                return Reply(new PushResponse(body.Records.Select(r=>r with{Seq=1}).ToArray(),[]));
            }
            pulls++;
            return Reply(pulls==1?new ChangesResponse([
                new(){Id="prefs:shared",Type="prefs",Payload="{\"workdayStartHour\":8}",UpdatedAt=200,DeviceId="mac",Seq=2},
                new(){Id="future:one",Type="future",Payload="{\"opaque\":true}",UpdatedAt=201,DeviceId="mac",Seq=3},
                new(){Id="own",Type="prefs",Payload="{}",UpdatedAt=300,DeviceId="pc",Seq=4}],4,false):new ChangesResponse([],4,false));
        }));
        var session=new SyncSession(new SyncClient(http,new Uri("http://test.invalid"),"pc","test-only"),state);
        void Apply(SyncRecord r)
        {
            Assert.NotEqual("future",r.Type);
            // Simulate application decoder adding a default that wasn't in the remote JSON.
            using var d=JsonDocument.Parse(r.Payload);
            local[r.Id]=new(r.Type,JsonSerializer.Serialize(new{workdayStartHour=d.RootElement.GetProperty("workdayStartHour").GetInt32(),includeWeekends=true},Json));
        }
        await session.SynchronizeAsync(()=>local,Apply,r=>local[r.Id].Payload,_=>persists++,DateTimeOffset.FromUnixTimeMilliseconds(100));
        Assert.Equal(4,state.Cursor);Assert.Equal(200,state.Synced["prefs:shared"].UpdatedAt);
        Assert.Contains("includeWeekends",state.Synced["prefs:shared"].Payload);Assert.Contains("future:one",state.Synced.Keys);Assert.DoesNotContain("own",state.Synced.Keys);
        await session.SynchronizeAsync(()=>local,Apply,r=>local[r.Id].Payload,_=>persists++,DateTimeOffset.FromUnixTimeMilliseconds(400));
        Assert.Single(pushed);Assert.False(pushed[0].Deleted);Assert.Equal(3,persists);
    }
    [Fact] public async Task PushConflictsApplyServerCopyAndAdvanceMonotonicEdit()
    {
        var state=new SyncState{Synced=new(){["prefs:shared"]=new(){Id="prefs:shared",Type="prefs",Payload="{\"a\":1}",UpdatedAt=100,DeviceId="mac"}}};
        var current=new Dictionary<string,LocalItem>{{"prefs:shared",new("prefs","{\"a\":2}")}};
        using var http=new HttpClient(new Handler(async r=>
        {
            if(r.Method==HttpMethod.Get)return Reply(new ChangesResponse([],0,false));
            var sent=JsonSerializer.Deserialize<PushRequest>(await r.Content!.ReadAsStringAsync(),Json)!.Records;
            Assert.Equal(101,Assert.Single(sent).UpdatedAt);
            return Reply(new PushResponse([],[sent[0] with{Payload="{\"a\":3}",UpdatedAt=102,DeviceId="mac"}]));
        }));
        var session=new SyncSession(new SyncClient(http,new Uri("http://test.invalid"),"pc","test-only"),state);
        await session.SynchronizeAsync(()=>current,r=>current[r.Id]=new(r.Type,r.Payload),r=>current[r.Id].Payload,_=>{},DateTimeOffset.FromUnixTimeMilliseconds(50));
        Assert.Equal("{\"a\":3}",current["prefs:shared"].Payload);Assert.Equal(102,state.Synced["prefs:shared"].UpdatedAt);
    }
    [Fact] public async Task FailedPullDoesNotCommitCursor()
    {
        int calls=0;using var http=new HttpClient(new Handler(r=>
        {if(++calls==1)return Task.FromResult(Reply(new ChangesResponse([],5,true)));throw new HttpRequestException("test offline");}));
        var state=new SyncState{Cursor=2};var session=new SyncSession(new SyncClient(http,new Uri("http://test.invalid"),"pc","test-only"),state);
        await Assert.ThrowsAsync<HttpRequestException>(()=>session.SynchronizeAsync(()=>new Dictionary<string,LocalItem>(),_=>{},_=>"{}",_=>{}));Assert.Equal(2,state.Cursor);
    }
    [Fact] public async Task NonAdvancingCursorFailsInsteadOfLooping()
    {
        using var http=new HttpClient(new Handler(_=>Task.FromResult(Reply(new ChangesResponse([],0,true)))));
        await Assert.ThrowsAsync<InvalidDataException>(()=>new SyncClient(http,new Uri("http://test.invalid"),"pc","test-only").PullAsync(0));
    }
    [Fact] public async Task UnauthorizedReportsPairAgainStatus()
    {
        using var http=new HttpClient(new Handler(_=>Task.FromResult(Reply(new{error=new{message="revoked"}},HttpStatusCode.Unauthorized))));
        var e=await Assert.ThrowsAsync<SyncHttpException>(()=>new SyncClient(http,new Uri("http://test.invalid"),"pc","test-only").PullAsync(0));Assert.Equal(401,e.Status);Assert.Equal("revoked",e.Message);
    }
    [Fact] public void ProtocolLimitsRejectOversizedBatchesAndPayloadsWithoutHttp()
    {
        using var http=new HttpClient(new Handler(_=>throw new Exception("Must not send")));var client=new SyncClient(http,new Uri("http://test.invalid"));
        Assert.Throws<ArgumentOutOfRangeException>(()=>{_ = client.PushAsync(Enumerable.Repeat(new SyncRecord(),501));});
        Assert.Throws<ArgumentException>(()=>{_ = client.PushAsync([new(){Payload=new string('é',32769)}]);});
    }
}
