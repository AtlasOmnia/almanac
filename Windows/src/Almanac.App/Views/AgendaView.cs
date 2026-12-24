using Almanac.App.ViewModels;
using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
namespace Almanac.App.Views;
internal sealed class AgendaView : UserControl
{
    private readonly ScrollViewer _scroll = new();
    private bool _focusMore;
    private DateTime? _from;
    internal AgendaView() { Content=_scroll; }
    internal void Render(MainViewModel model)
    {
        double offset=_from==model.SelectedDate?_scroll.VerticalOffset:0;
        _from=model.SelectedDate;
        var panel = new StackPanel { Spacing = 6, Padding = new Thickness(20) };
        foreach(var day in model.AgendaDays)
        {
            var heading = Agenda.Heading(day.Day,DateTime.Today);
            panel.Children.Add(CalendarElements.Label(heading + (heading is "Today" or "Tomorrow" or "Yesterday" ? " · " + day.Day.ToString("D") : "")));
            foreach(var item in day.Events)
            {
                var row = new Grid { ColumnSpacing=12 };
                row.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(120)});
                row.ColumnDefinitions.Add(new ColumnDefinition());
                string time=Agenda.TimeLabel(item,day.Day);
                if(!item.IsAllDay && item.Start>=CalendarMath.Local(day.Day) && item.End<=CalendarMath.Local(day.Day.AddDays(1))) time+="\n"+Fmt.Time(item.End);
                if(EventTimeZone.OwnTime(item) is {Length:>0} own) time+="\n"+own;
                row.Children.Add(new TextBlock {Text=time, TextWrapping=TextWrapping.Wrap, Foreground=ThemeRendering.Token("textSecondary"),VerticalAlignment=VerticalAlignment.Center});
                var button=CalendarElements.EventButton(model,item,openDay:()=>model.SelectDate(day.Day,"Day"));
                button.Content = new Border { BorderBrush=CalendarElements.ColorFor(model,item), BorderThickness=new Thickness(4,0,0,0), Padding=new Thickness(10,6,6,6), Child=new TextBlock {Text=item.Title+(item.IsRecurring?" ↻":"")+(item.Conference is not null?" ▣":"")+(!model.CanEdit(item)?" 🔒":"")+"\n"+string.Join(" · ",new[]{item.Location,model.Store.Calendars.FirstOrDefault(c=>c.Id==item.CalendarID)?.Title}.Where(s=>!string.IsNullOrEmpty(s))),TextWrapping=TextWrapping.Wrap,Foreground=ThemeRendering.Token("textPrimary")}};

                Grid.SetColumn(button,1);row.Children.Add(button);panel.Children.Add(row);
            }
            foreach(var r in day.Reminders)
            {
                var placement=new CalendarReminder(r,day.Day,!r.DueHasTime,r.DueHasTime?r.Due<DateTimeOffset.Now:day.Day<DateTime.Today,0,0);
                var chip=CalendarElements.ReminderChip(model,placement,false,()=>model.SelectDate(day.Day,"Day"));
                var reminderRow=new Grid {ColumnSpacing=12};
                reminderRow.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(120)});reminderRow.ColumnDefinitions.Add(new ColumnDefinition());
                reminderRow.Children.Add(new TextBlock {Text=r.DueHasTime&&r.Due is {} due?Fmt.Time(due):"",Foreground=ThemeRendering.Token("textSecondary"),VerticalAlignment=VerticalAlignment.Center});
                Grid.SetColumn(chip,1);reminderRow.Children.Add(chip);panel.Children.Add(reminderRow);
            }
        }
        if(model.AgendaDays.Count==0) panel.Children.Add(new TextBlock {Text="No events or dated reminders in this range.",Foreground=ThemeRendering.Token("textSecondary")});
        Button? more=null;
        if(model.ListSpan<Agenda.MaxSpan)
        {
            more=CalendarElements.Button("Show 30 more days",()=>{_focusMore=true;model.ExtendList();});panel.Children.Add(more);
        }
        _scroll.Content=panel;
        panel.Loaded+=(_,_)=>
        {
            if(_focusMore && more is not null)more.Focus(FocusState.Programmatic);
            _focusMore=false;_scroll.ChangeView(null,offset,null,true);
        };
    }
}
