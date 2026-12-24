using Almanac.Core;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

var json=new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true};
json.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
try
{
    if(args.Length==0) { Usage();return 2; }
    switch(args[0])
    {
        case "parse":
            if(args.Length<2) { Usage();return 2; }
            var now=Option("--now") is string n?DateTimeOffset.Parse(n,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind):(DateTimeOffset?)null;
            var zone=Option("--tz") is string z?TimeZoneInfo.FindSystemTimeZoneById(z):TimeZoneInfo.Local;
            ItemKind? forcedKind=null;
            if(Option("--kind") is string kind){if(!Enum.TryParse<ItemKind>(kind,true,out var k))throw new ArgumentException("--kind must be event or reminder.");forcedKind=k;}
            var parsed=new NaturalLanguageParser(now,zone).Parse(args[1],forcedKind);
            Console.WriteLine(JsonSerializer.Serialize(parsed,json));return 0;
        case "demo-week":
            var demoNow=new DateTimeOffset(2030,3,4,12,0,0,TimeSpan.FromHours(-5));var tz=TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
            var demo=new DemoProvider(demoNow,tz);var first=CalendarMath.StartOfWeek(demoNow,tz,DayOfWeek.Monday);
            var events=demo.GetEvents(first,CalendarMath.Local(CalendarMath.Wall(first,tz).AddDays(7),tz));
            var layout=events.Where(e=>!e.IsAllDay).GroupBy(e=>CalendarMath.Wall(e.Start,tz).Date).SelectMany(g=>
            {var es=g.OrderBy(e=>e.Start).ToArray();var columns=EventLayout.Columns(es.Select(e=>((double)e.Start.ToUnixTimeSeconds(),(double)e.End.ToUnixTimeSeconds())).ToArray());return es.Select((e,i)=>new{e.Id,Day=g.Key.ToString("yyyy-MM-dd"),Layout=columns[i]});}).ToArray();
            Console.WriteLine(JsonSerializer.Serialize(new{now=demoNow,calendars=demo.Calendars,events,layout},json));return 0;
        case "sync-health":
            var server=new Uri(Option("--server")??"http://localhost:47600");
            if(server.Scheme is not ("http" or "https"))throw new ArgumentException("Server must use http or https.");
            using(var http=new HttpClient{Timeout=TimeSpan.FromSeconds(10)})
            {
                // Health only. Never authenticate or call pair/changes from this command.
                var endpoint=new Uri(server,"/v1/health");
                using var response=await http.GetAsync(endpoint);
                var body=await response.Content.ReadAsStringAsync();
                Console.WriteLine($"GET {endpoint}\nHTTP {(int)response.StatusCode} {response.ReasonPhrase}\n{body}");
                return response.IsSuccessStatusCode?0:1;
            }
        default:Usage();return 2;
    }
}
catch(Exception e)when(e is ArgumentException or FormatException or TimeZoneNotFoundException or HttpRequestException or TaskCanceledException or InvalidTimeZoneException)
{Console.Error.WriteLine($"almanac: {e.GetType().Name}: {e.Message}");return 1;}
string? Option(string name){int i=Array.IndexOf(args,name);if(i<0)return null;if(i+1>=args.Length)throw new ArgumentException($"Missing value for {name}");return args[i+1];}
void Usage()=>Console.Error.WriteLine("almanac parse \"text\" [--now ISO] [--tz IANA]\nalmanac demo-week\nalmanac sync-health [--server http://localhost:47600]");
