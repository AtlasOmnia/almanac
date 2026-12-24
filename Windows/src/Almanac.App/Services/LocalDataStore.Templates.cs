using Almanac.Core;
namespace Almanac.App;
internal sealed partial class LocalDataStore
{
    public bool SaveTemplate(EventTemplate draft)
    {
        var previous=Templates.ToList();var clean=(draft with {}).Sanitize();
        int index=Templates.FindIndex(t=>t.Id==clean.Id);
        if(index<0) Templates.Add(clean);else Templates[index]=clean;
        if(TrySave()) return true;Templates=previous;return false;
    }
    public bool DeleteTemplate(string id)
    {
        var previous=Templates.ToList();Templates.RemoveAll(t=>t.Id==id);
        if(TrySave()) return true;Templates=previous;return false;
    }
    public bool MoveTemplate(string id,int delta)
    {
        int index=Templates.FindIndex(t=>t.Id==id);if(index<0)return false;
        int next=Math.Clamp(index+delta,0,Templates.Count-1);var previous=Templates.ToList();
        var value=Templates[index];Templates.RemoveAt(index);Templates.Insert(next,value);
        if(TrySave())return true;Templates=previous;return false;
    }
}
