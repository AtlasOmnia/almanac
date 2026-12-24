using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.AccessControl;
using System.Security.Principal;
namespace Almanac.Core;
public record WidgetEvent(string Title,DateTimeOffset Start,DateTimeOffset End,bool AllDay,string Color,string Calendar,string? Location,bool HasCall);
public record WidgetReminder(string Title,DateTimeOffset? Due,bool DueHasTime,bool Overdue,string Color);
public record WidgetSnapshot(int Version,DateTimeOffset Generated,DateTimeOffset Day,string TimeZone,bool AccessGranted,
    IReadOnlyList<WidgetEvent> Events,IReadOnlyList<WidgetReminder> Reminders,int RemindersDueToday)
{
    public const int MaxEvents=12,MaxReminders=6;
    [JsonIgnore] public WidgetEvent? NowOrNext=>Events.FirstOrDefault(e=>!e.AllDay&&e.End>Generated);
    private sealed class IsoDateConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => DateTimeOffset.Parse(reader.GetString()!,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AssumeUniversal).ToUniversalTime();
        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) => writer.WriteStringValue(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",System.Globalization.CultureInfo.InvariantCulture));
    }
    public static JsonSerializerOptions Json {get;}=MakeJson();
    private static JsonSerializerOptions MakeJson()
    {
        var options=new JsonSerializerOptions(JsonSerializerDefaults.Web) {WriteIndented=true,DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull};
        options.Converters.Add(new IsoDateConverter());return options;
    }
    public static WidgetSnapshot Make(IEnumerable<CalEvent> events,IEnumerable<ReminderItem> reminders,IEnumerable<CalendarInfo> calendars,
        DateTimeOffset now,bool accessGranted=true,TimeZoneInfo? zone=null)
    {
        zone??=TimeZoneInfo.Local;var day=CalendarMath.Wall(now,zone).Date;
        var today=CalendarMath.Local(day,zone);var tomorrow=CalendarMath.Local(day.AddDays(1),zone);var horizon=CalendarMath.Local(day.AddDays(2),zone);
        var names=calendars.ToDictionary(c=>c.Id);
        var upcoming=events.Where(e=>e.End>now&&e.Start<horizon)
            .OrderBy(e=>CalendarMath.Wall(e.Start<today?today:e.Start,zone).Date).ThenByDescending(e=>e.IsAllDay).ThenBy(e=>e.Start).ThenBy(e=>e.Title,StringComparer.Ordinal)
            .Take(MaxEvents).Select(e=>new WidgetEvent(e.Title.Length==0?"Untitled":e.Title,e.Start.ToUniversalTime(),e.End.ToUniversalTime(),e.IsAllDay,
                names.GetValueOrDefault(e.CalendarID)?.ColorHex??"#64748B",names.GetValueOrDefault(e.CalendarID)?.Title??"",string.IsNullOrEmpty(e.Location)?null:e.Location,e.Conference is not null)).ToArray();
        var due=reminders.Where(r=>!r.IsMacReminder&&!r.IsCompleted&&r.Due is not null)
            .Select(r=>new WidgetReminder(r.Title,r.Due!.Value.ToUniversalTime(),r.DueHasTime,r.DueHasTime?r.Due<now:r.Due<today,r.ColorHex))
            .Where(r=>r.Overdue||r.Due<tomorrow).OrderByDescending(r=>r.Overdue).ThenBy(r=>r.Due).ThenBy(r=>r.Title,StringComparer.Ordinal).ToArray();
        string zoneId=TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id,out var iana)?iana:zone.Id;
        return new(1,now.ToUniversalTime(),today.ToUniversalTime(),zoneId,accessGranted,upcoming,due.Take(MaxReminders).ToArray(),due.Length);
    }
    public bool Write(string path,bool demo=false)
    {
        if(demo)return false;
        if(File.Exists(path))
        {
            try
            {
                var previous=JsonSerializer.Deserialize<WidgetSnapshot>(File.ReadAllBytes(path),Json);
                if(previous is not null && JsonSerializer.Serialize(previous with {Generated=DateTimeOffset.UnixEpoch},Json)==JsonSerializer.Serialize(this with {Generated=DateTimeOffset.UnixEpoch},Json))return false;
            }
            catch(JsonException) { /* A partial/corrupt snapshot is replaceable derived data. */ }
        }
        var directory=Path.GetDirectoryName(Path.GetFullPath(path))!;Directory.CreateDirectory(directory);
        if(OperatingSystem.IsWindows())
        {
            var sid=WindowsIdentity.GetCurrent().User??throw new IOException("No Windows owner identity for private widget file.");
            var security=new DirectorySecurity();security.SetAccessRuleProtection(true,false);
            security.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            new DirectoryInfo(directory).SetAccessControl(security);
        }
        else File.SetUnixFileMode(directory,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
            {stream.Write(JsonSerializer.SerializeToUtf8Bytes(this,Json));stream.Flush(true);}
            if(!OperatingSystem.IsWindows())File.SetUnixFileMode(temp,UnixFileMode.UserRead|UnixFileMode.UserWrite);
            File.Move(temp,path,true);return true;
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
    }
}
