using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
namespace Almanac.App.Views;
internal sealed class TemplateSettingsView : UserControl
{
    private readonly LocalDataStore _store;
    private readonly StackPanel _panel=new() {Spacing=8,Padding=new Thickness(8)};
    internal TemplateSettingsView(LocalDataStore store) {_store=store;Content=new ScrollViewer {Content=_panel};Render();}
    private void Render()
    {
        _panel.Children.Clear();_panel.Children.Add(CalendarElements.Label("Templates · stored on this PC"));
        _panel.Children.Add(CalendarElements.Button("Add template",()=>Edit(new EventTemplate())));
        foreach(var t in _store.Templates)
        {
            var row=new StackPanel {Orientation=Orientation.Horizontal,Spacing=4};
            row.Children.Add(CalendarElements.Button(t.Name,()=>Edit(t with {})));
            row.Children.Add(CalendarElements.Button("↑",()=>{if(_store.MoveTemplate(t.Id,-1))Render();else Error();}));
            row.Children.Add(CalendarElements.Button("↓",()=>{if(_store.MoveTemplate(t.Id,1))Render();else Error();}));
            row.Children.Add(CalendarElements.Button("Delete",()=>{if(_store.DeleteTemplate(t.Id))Render();else Error();}));
            _panel.Children.Add(row);
        }
    }
    private void Error()=>_panel.Children.Add(new TextBlock {Text=_store.LastError??"Could not save templates.",TextWrapping=TextWrapping.Wrap});
    private void Edit(EventTemplate t)
    {
        _panel.Children.Clear();
        TextBox Text(string label,string value) {var box=new TextBox {Header=label,Text=value};_panel.Children.Add(box);return box;}
        var name=Text("Menu name",t.Name);var title=Text("Event title",t.Title);
        var length=new NumberBox {Header="Length (minutes; 5 to 20160)",Minimum=5,Maximum=20160,Value=t.DurationMinutes};_panel.Children.Add(length);
        var allDay=new CheckBox {Content="All day",IsChecked=t.AllDay};_panel.Children.Add(allDay);
        var location=Text("Location",t.Location);var notes=Text("Notes",t.Notes);notes.AcceptsReturn=true;notes.MinHeight=64;
        var url=Text("URL",t.Url);
        var calendar=new ComboBox {Header="Calendar (missing → default)",ItemsSource=new[]{"Default"}.Concat(_store.Calendars.Where(c=>c.Writable).Select(c=>c.StableKey)).Distinct().ToArray(),SelectedItem=t.CalendarKey??"Default",HorizontalAlignment=HorizontalAlignment.Stretch};
        if(t.CalendarKey is not null && !_store.Calendars.Any(c=>c.StableKey==t.CalendarKey)) calendar.ItemsSource=new[]{"Default",t.CalendarKey}.Concat(_store.Calendars.Where(c=>c.Writable).Select(c=>c.StableKey)).ToArray();
        _panel.Children.Add(calendar);
        var alert=Text("Alert minutes (blank = none)",t.AlertMinutes?.ToString()??"");
        var time=Text("Fixed start (HH:mm, blank = chosen time)",t.StartTime??"");
        var choices=EventTimeZone.Choices(t.TimeZoneID,DateTimeOffset.Now).Where(c=>c.Id is not null).ToArray();
        var zone=new ComboBox {Header="Time zone (This PC when unset)",ItemsSource=choices,SelectedItem=choices.FirstOrDefault(c=>c.Id==(t.TimeZoneID??EventTimeZone.LocalId)),HorizontalAlignment=HorizontalAlignment.Stretch};_panel.Children.Add(zone);
        var error=new TextBlock {TextWrapping=TextWrapping.Wrap};_panel.Children.Add(error);
        _panel.Children.Add(CalendarElements.Button("Save template",()=>
        {
            if(string.IsNullOrWhiteSpace(title.Text)){error.Text="Enter an event title.";return;}
            if(!double.IsFinite(length.Value)||length.Value!=Math.Truncate(length.Value)||length.Value<5||length.Value>20160){error.Text="Length must be a whole number from 5 to 20160.";return;}
            if(time.Text.Length>0&&EventTemplate.ParseTime(time.Text) is null){error.Text="Use HH:mm (00:00–23:59).";return;}
            int? alarm=null;
            if(alert.Text.Length>0){if(!int.TryParse(alert.Text,out var a)||a<0||a>40320){error.Text="Alert must be 0–40320 minutes or blank.";return;}alarm=a;}
            if(url.Text.Length>0&&!Uri.TryCreate(url.Text,UriKind.Absolute,out _)){error.Text="Enter an absolute URL or leave blank.";return;}
            var id=(zone.SelectedItem as ZoneChoice)?.Id;
            var draft=t with {Name=name.Text,Title=title.Text,DurationMinutes=(int)length.Value,AllDay=allDay.IsChecked==true,Location=location.Text,Notes=notes.Text,Url=url.Text,
                CalendarKey=calendar.SelectedItem as string is {} key&&key!="Default"?key:null,AlertMinutes=alarm,StartTime=time.Text.Length==0?null:time.Text,TimeZoneID=id==EventTimeZone.LocalId?null:id};
            if(_store.SaveTemplate(draft))Render();else error.Text=_store.LastError;
        }));
        _panel.Children.Add(CalendarElements.Button("Cancel",Render));
    }
}
