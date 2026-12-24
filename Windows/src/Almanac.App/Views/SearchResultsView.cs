using Almanac.App.ViewModels;
using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
namespace Almanac.App.Views;

internal sealed class SearchResultsView : UserControl
{
    private readonly ScrollViewer _scroll = new();
    private string _query="";
    internal SearchResultsView() {Content=_scroll;}
    internal void Render(MainViewModel model)
    {
        double offset=_query==model.SearchText?_scroll.VerticalOffset:0;
        _query=model.SearchText;
        var panel = new StackPanel { Spacing = 6, Padding = new Thickness(20) };
        var results = model.SearchResults;
        if (model.SearchStatus.Length > 0) panel.Children.Add(new TextBlock { Text = model.SearchStatus, TextWrapping = TextWrapping.Wrap });
        Section("Upcoming", results.Upcoming);
        Section("Past", results.Past);
        panel.Children.Add(CalendarElements.Label($"Reminders ({results.Reminders.Count})"));
        foreach (var reminder in results.Reminders)
        {
            var chip = CalendarElements.ReminderChip(model, new CalendarReminder(reminder, reminder.Due?.LocalDateTime.Date ?? DateTime.Today, !reminder.DueHasTime, reminder.DueHasTime ? reminder.Due < DateTimeOffset.Now : reminder.Due?.LocalDateTime.Date < DateTime.Today, 0, 0), false,
                () => { model.SearchText = ""; model.SelectDate(reminder.Due?.LocalDateTime ?? DateTime.Today, "Day"); });
            panel.Children.Add(chip);
        }
        _scroll.Content=panel;panel.Loaded+=(_,_)=>_scroll.ChangeView(null,offset,null,true);
        void Section(string name, IReadOnlyList<CalEvent> events)
        {
            panel.Children.Add(CalendarElements.Label($"{name} ({events.Count})"));
            foreach (var item in events)
            {
                var row = CalendarElements.EventButton(model, item, openDay: () => { model.SearchText = ""; model.SelectDate(item.Start.LocalDateTime, "Day"); });
                var face=row.Content as UIElement;
                var content=new StackPanel {Spacing=2};
                content.Children.Add(new TextBlock {Text=item.Start.LocalDateTime.ToString("ddd, MMM d, yyyy"),Foreground=ThemeRendering.Token("textSecondary"),Margin=new Thickness(8,4,0,0)});
                if(face is not null)content.Children.Add(face);row.Content=content;
                ToolTipService.SetToolTip(row, Fmt.Range(item.Start, item.End, item.IsAllDay));

                panel.Children.Add(row);
            }
        }
    }
}
