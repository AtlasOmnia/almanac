using System.Text.Json;
using Almanac.Core;
namespace Almanac.Core.Tests;
public class WidgetSnapshotTests
{
    private static readonly TimeZoneInfo Zone=EventTimeZone.Resolve("America/New_York")!;
    private static DateTimeOffset At(int day,int hour)=>EventTimeZone.FromWall(new DateTime(2026,11,day,hour,0,0),Zone);
    private static readonly CalendarInfo[] Calendars=[new("c","Work","#3B82F6","s","Local",true)];
    [Fact] public void TodayTomorrowOrderingCapsCallsAndReminders()
    {
        CalEvent Ev(string title,int d,int h,bool all=false)=>new(){Title=title,Start=At(d,h),End=all?At(d+1,0):At(d,h).AddHours(1),IsAllDay=all,CalendarID="c"};
        var events=new[]{Ev("ended",3,8),Ev("now",3,9) with {End=At(3,11)},Ev("later",3,15) with {Notes="https://zoom.us/j/1"},Ev("tomorrow-all",4,0,true),Ev("tomorrow",4,9),Ev("day-after",5,9),Ev("today-all",3,0,true)};
        var reminders=new[]{new ReminderItem("a","Later",At(3,17),true,"l","#FFFFFF"),new ReminderItem("b","Overdue",At(3,9),true,"l","#FFFFFF"),new ReminderItem("c","Yesterday",At(2,0),false,"l","#FFFFFF"),new ReminderItem("d","Date only",At(3,0),false,"l","#FFFFFF"),new ReminderItem("e","Tomorrow",At(4,9),true,"l","#FFFFFF"),new ReminderItem("f","Undated",null,false,"l","#FFFFFF")};
        var snapshot=WidgetSnapshot.Make(events,reminders,Calendars,At(3,10),zone:Zone);
        Assert.Equal(new[]{"today-all","now","later","tomorrow-all","tomorrow"},snapshot.Events.Select(e=>e.Title));Assert.Equal("now",snapshot.NowOrNext!.Title);Assert.True(snapshot.Events[2].HasCall);
        Assert.Equal(new[]{"Yesterday","Overdue","Date only","Later"},snapshot.Reminders.Select(r=>r.Title));Assert.Equal(4,snapshot.RemindersDueToday);Assert.Equal(At(3,0),snapshot.Day);Assert.Equal("America/New_York",snapshot.TimeZone);
        snapshot=WidgetSnapshot.Make(Enumerable.Range(0,20).Select(i=>Ev("e"+i,3,11)),Enumerable.Range(0,10).Select(i=>reminders[0] with {Id=i.ToString()}),Calendars,At(3,10),zone:Zone);
        Assert.Equal(12,snapshot.Events.Count);Assert.Equal(6,snapshot.Reminders.Count);Assert.Equal(10,snapshot.RemindersDueToday);
        Assert.Empty(WidgetSnapshot.Make([],new[]{reminders[0] with {IsCompleted=true}},Calendars,At(3,10),zone:Zone).Reminders);
    }
    [Fact] public void RealAtomicWriteRoundtripNoOpAndDemoSuppression()
    {
        string directory=Path.Combine(AppContext.BaseDirectory,"widget-test-"+Guid.NewGuid().ToString("N"));var path=Path.Combine(directory,"Widget","snapshot.json");
        try
        {
            var s=WidgetSnapshot.Make([],[],Calendars,At(3,10),zone:Zone);
            Assert.False(s.Write(path,demo:true));Assert.False(Directory.Exists(directory));
            Assert.True(s.Write(path));
            if(OperatingSystem.IsWindows())
            {
                var acl=System.IO.FileSystemAclExtensions.GetAccessControl(new FileInfo(path));
                var rules=acl.GetAccessRules(true,true,typeof(System.Security.Principal.SecurityIdentifier)).Cast<System.Security.AccessControl.FileSystemAccessRule>().ToArray();
                var owner=System.Security.Principal.WindowsIdentity.GetCurrent().User;
                Assert.NotEmpty(rules);foreach(var rule in rules) if(rule.AccessControlType==System.Security.AccessControl.AccessControlType.Allow)Assert.Equal(owner,rule.IdentityReference);
            }
            var bytes=File.ReadAllBytes(path);var modified=File.GetLastWriteTimeUtc(path);
            Assert.False((s with {Generated=At(3,11)}).Write(path));Assert.Equal(bytes,File.ReadAllBytes(path));Assert.Equal(modified,File.GetLastWriteTimeUtc(path));
            using(var json=JsonDocument.Parse(bytes)){Assert.Equal(1,json.RootElement.GetProperty("version").GetInt32());Assert.False(json.RootElement.TryGetProperty("nowOrNext",out _));Assert.EndsWith("Z",json.RootElement.GetProperty("generated").GetString());}
            Assert.True((s with {AccessGranted=false}).Write(path));Assert.False(JsonSerializer.Deserialize<WidgetSnapshot>(File.ReadAllBytes(path),WidgetSnapshot.Json)!.AccessGranted);
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!,"*.tmp"));
            File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory,"round3-widget-snapshot.json"),bytes);
        }
        finally {if(Directory.Exists(directory))Directory.Delete(directory,true);}
    }
}
