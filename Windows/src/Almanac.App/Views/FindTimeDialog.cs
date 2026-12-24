using Almanac.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
namespace Almanac.App.Views;
internal sealed class FindTimeDialog : ContentDialog
{
    private readonly LocalDataStore _store;private readonly DateTime _selectedDate;
    private readonly TextBox _title=new(){Header="Meeting title"},_people=new(){Header="People (comma-separated emails)"},_location=new(){Header="Location or call link"};
    private readonly ComboBox _length=new(){Header="Length (minutes)",ItemsSource=new[]{15,30,45,60,90,120},SelectedItem=30};
    private readonly NumberBox _days=new(){Header="Next days / weekdays (1–14)",Minimum=1,Maximum=14,Value=5,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Compact};
    private readonly ComboBox _calendar=new(){Header="Calendar for holds",DisplayMemberPath="Title",HorizontalAlignment=HorizontalAlignment.Stretch};
    private readonly StackPanel _slots=new(){Spacing=4};private readonly TextBlock _status=new(){TextWrapping=TextWrapping.Wrap};
    private HashSet<FreeSlot> _picked=[];
    private CancellationTokenSource? _request;
    private readonly CancellationTokenSource _dialogLifetime = new();
    private long _generation, _availabilityEpoch;
    private bool _available, _holding;
    private string _availabilityMessage = "";
    private readonly Button _copy, _hold;
    internal FindTimeDialog(LocalDataStore store,DateTime selectedDate)
    {
        _store=store;_selectedDate=selectedDate;Title="Find a time";CloseButtonText="Close";
        var panel=new StackPanel {Spacing=8,Width=560};
        foreach(var field in new FrameworkElement[]{_title,_length,_days,_people,_location,_calendar})panel.Children.Add(field);
        var writable=store.Calendars.Where(c=>c.Writable).ToArray();_calendar.ItemsSource=writable;
        _calendar.SelectedItem=writable.FirstOrDefault(c=>c.Id==store.MacDefaultCalendarId)??writable.FirstOrDefault();
        panel.Children.Add(new TextBlock {Text="Availability includes hidden calendars. Connected Mac availability uses the Mac's working days/time zone, plus Windows calendar conflicts. Listing people does not fetch their availability or send invitations. Mac holds are created separately: partial success is possible; manage them individually. Local proposal resolution remains local-only.",TextWrapping=TextWrapping.Wrap});
        if(writable.Length==0)panel.Children.Add(new TextBlock {Text="No writable calendar: Copy times only.",TextWrapping=TextWrapping.Wrap});
        panel.Children.Add(CalendarElements.Button("Find / refresh times",async ()=>await RefreshAsync()));
        panel.Children.Add(new ScrollViewer {Content=_slots,Height=230});panel.Children.Add(_status);
        _copy=CalendarElements.Button("Copy times",()=>
        {
            if(!CanUseTimes())return;
            try{var package=new DataPackage();package.SetText(GroupScheduling.ProposalText(_title.Text,_picked.OrderBy(t=>t.Start)));Clipboard.SetContent(package);_status.Text="Copied proposed times.";}
            catch(Exception error){_status.Text="Clipboard: "+error.Message;}
        });
        _hold=CalendarElements.Button("Hold picked times",async ()=>await HoldAsync());
        panel.Children.Add(_copy);if(writable.Length>0)panel.Children.Add(_hold);
        Content=new ScrollViewer {Content=panel,MaxHeight=680};ThemeRendering.Watch(this,()=>ThemeRendering.ApplyPopup(this));ThemeRendering.ApplyPopup(this);
        _length.SelectionChanged+=async (_,_)=>await RefreshAsync();_days.ValueChanged+=async (_,_)=>await RefreshAsync();
        Loaded+=async (_,_)=>{_store.Changed+=SourceChanged;await RefreshAsync();};
        Closed+=(_,_)=>{++_generation;_request?.Cancel();_dialogLifetime.Cancel();_store.Changed-=SourceChanged;};
        Buttons();
    }
    private void SourceChanged(object? sender,EventArgs args)
    {
        // Any provider/local refresh can change conflicts. Never keep actionable old suggestions.
        if(!_available&&_availabilityEpoch==_store.MacSourceEpoch&&(!_store.NeedsMacAvailability||_store.MacOnline))return;
        _available=false;_picked.Clear();_slots.Children.Clear();
        _status.Text="Calendar availability changed. Connect and refresh times before proposing.";Buttons();
    }
    private void Buttons()
    {
        _copy.IsEnabled=_available&&!_holding&&_picked.Count>0;
        _hold.IsEnabled=_copy.IsEnabled&&_calendar.SelectedItem is CalendarInfo;
    }
    private bool CanUseTimes()
    {
        if(!_available||_holding||_picked.Count==0||_availabilityEpoch!=_store.MacSourceEpoch||(_store.NeedsMacAvailability&&!_store.MacOnline))
        {_status.Text="Pick times from a successful, current availability check first.";return false;}
        return true;
    }
    private async Task HoldAsync()
    {
        if(!CanUseTimes())return;_holding=true;Buttons();
        try
        {
            var result=await _store.CreateHoldsAsync(_title.Text,_picked.OrderBy(t=>t.Start).ToArray(),_calendar.SelectedItem as CalendarInfo,
                _people.Text.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries),_location.Text,_dialogLifetime.Token);
            _picked.Clear();_slots.Children.Clear();_available=false;_status.Text=result.Message;
        }
        catch(Exception error){_available=false;_picked.Clear();_slots.Children.Clear();_status.Text=error.Message;}
        finally{_holding=false;Buttons();}
    }
    private async Task RefreshAsync()
    {
        if(!IsLoaded||_holding||_length.SelectedItem is not int duration||!double.IsFinite(_days.Value))return;
        _request?.Cancel();var request=new CancellationTokenSource();_request=request;long generation=++_generation;
        _available=false;_picked.Clear();_slots.Children.Clear();_status.Text="Checking calendar availability…";Buttons();
        using(request)
        {
        try
        {
        var result=await _store.FindAvailableTimesAsync(_selectedDate,(int)Math.Clamp(_days.Value,1,14),duration,request.Token);
        if(generation!=_generation||request.IsCancellationRequested)return;
        _availabilityEpoch=_store.MacSourceEpoch;_availabilityMessage=result.Message;
        if(!result.Success){_status.Text=result.Message;return;}
        _available=true;var all=result.Times;
        _picked=GroupScheduling.Suggest(all).ToHashSet();_slots.Children.Clear();
        foreach(var group in all.GroupBy(t=>t.Start.LocalDateTime.Date))
        {
            _slots.Children.Add(CalendarElements.Label(Agenda.Heading(group.Key,DateTime.Today)));
            foreach(var slot in group)
            {
                var check=new CheckBox {Content=Fmt.Time(slot.Start)+" – "+Fmt.Time(slot.End),IsChecked=_picked.Contains(slot)};
                check.Checked+=(_,_)=>{if(_picked.Count>=6){check.IsChecked=false;_status.Text="At most 6 times.";}else{_picked.Add(slot);Count();}};
                check.Unchecked+=(_,_)=>{_picked.Remove(slot);Count();};_slots.Children.Add(check);
            }
        }
        if(all.Count==0)_slots.Children.Add(new TextBlock {Text="No free times. Try more days or a shorter length."});Count();
        }
        catch(OperationCanceledException)when(request.IsCancellationRequested){}
        catch(Exception error){if(generation==_generation)_status.Text="Availability unavailable: "+error.Message;}
        finally{if(generation==_generation){_request=null;Buttons();}}
        }
    }
    private void Count(){_status.Text=$"{_picked.Count} of 6 times picked\n{_availabilityMessage}";Buttons();}
}
