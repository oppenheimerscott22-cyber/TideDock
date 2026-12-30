using System.Windows.Media.Imaging;
namespace AI_Island.Services;

// Only transient presentation data. No history, notification bodies or artwork on disk.
internal sealed record Bubble(string Kind,string Title,string Body,string Glyph,
    Action? Open=null,string Key="",int Duration=5400,double Progress=-1,
    MediaCard? Song=null,bool Alert=false) {
    public long Created {get;}=Environment.TickCount64;
    internal bool AutomaticSong {get;init;}
    // Not the replacement Key: two tasks from the same origin may both need a card.
    internal int? EventId {get;init;}
    internal bool Resumed {get;init;}
    internal long Row {get;init;}
    internal string Sender {get;init;}="";
    internal string Origin {get;init;}="";
    internal bool Important=>Kind=="reset" || Kind=="balance" && Alert;
    public string Clock {get;}=DateTime.Now.ToString("HH:mm");
}
internal sealed record MediaCard(string Source,string Title,string Artist,bool Playing,
    bool Previous,bool Toggle,bool Next,BitmapSource? Cover);

internal sealed class BubbleQueue {
    const int Limit=32;
    readonly List<Bubble> waiting=[];
    readonly Dictionary<int,long> recent=[];
    readonly List<(int Summary,bool Agent,long At)> unmatched=[];
    internal int Count=>waiting.Count;
    internal IEnumerable<Bubble> Pending=>waiting;
    internal bool Has(string kind)=>waiting.Exists(x=>x.Kind==kind);
    internal bool HasKey(string key)=>waiting.Exists(x=>x.Key==key);
    internal static int Dwell(int normal,int backlog)=>Math.Min(normal,backlog switch{
        >=10=>1350, >=5=>1750, >=2=>2400, 1=>3400, _=>normal
    });
    internal static int ReadingTime(Bubble item,int backlog){
        if(item.Kind is "media" or "preview" or "progress" or "flash")return Dwell(item.Duration,backlog);
        int units=Math.Min(160,item.Body.Length+item.Body.Count(c=>c=='\n')*8);
        int minimum=Math.Clamp(1550+units*76,2200,12500);
        if(item.Alert)minimum=Math.Max(minimum,Math.Min(10000,item.Duration));
        return Math.Max(minimum,Dwell(item.Duration,backlog));
    }
    internal bool PriorityWaiting=>waiting.Count!=0 && waiting[0].Alert;
    internal bool Accept(Bubble item,long now){
        // IM delivery already arbitrates OS, popup and list copies, and two
        // distinct notifications from the same contact can both say "好".
        if(item.Key!="" || item.Kind is "preview" or "im")return true;
        string title=item.Title.Trim(),body=item.Body.Trim();
        int fingerprint=HashCode.Combine(item.Kind,item.EventId,title,body);
        if(recent.TryGetValue(fingerprint,out long last) && now-last<3500)return false;
        if(recent.Count>=96)recent.Remove(recent.MinBy(k=>k.Value).Key);
        recent[fingerprint]=now;
        // Pair each native completion with at most ONE local completion,
        // in either order. Never match two different threads to each other.
        if((item.Kind=="toast" && title is "ChatGPT" or "Codex") ||
           (item.Kind=="agent" && title=="Codex · 任务完成")){
            if(body.StartsWith("任务完成 · ",StringComparison.Ordinal))body=body["任务完成 · ".Length..];
            if(body.Length>=8 && body!="点击查看结果"){
                int summary=StringComparer.Ordinal.GetHashCode(body);
                bool agent=item.Kind=="agent";
                unmatched.RemoveAll(x=>now-x.At>=3500);
                int match=unmatched.FindIndex(x=>x.Agent!=agent && x.Summary==summary);
                if(match>=0){unmatched.RemoveAt(match);return false;}
                if(unmatched.Count>=96)unmatched.RemoveAt(0);
                unmatched.Add((summary,agent,now));
            }
        }
        return true;
    }
    internal void Add(Bubble item,bool immediate=false){
        if(item.Key!=""){
            int at=waiting.FindIndex(x=>x.Key==item.Key);
            if(at>=0){
                if(!immediate){waiting[at]=item;return;}
                waiting.RemoveAt(at);
            }
        }
        if(waiting.Count>=Limit){
            int stale=waiting.FindIndex(x=>!x.Alert);
            if(stale<0 && !item.Alert)return;
            waiting.RemoveAt(stale<0?0:stale);
        }
        if(immediate)waiting.Insert(0,item);
        else if(item.Resumed)waiting.Insert(item.Alert?0:waiting.TakeWhile(x=>x.Alert).Count(),item);
        else if(item.Alert)waiting.Insert(waiting.TakeWhile(x=>x.Alert).Count(),item);
        else waiting.Add(item);
    }
    internal void Remove(Predicate<Bubble> match)=>waiting.RemoveAll(match);
    internal void Clear(){waiting.Clear();recent.Clear();unmatched.Clear();}
    internal Bubble? Next(long now){
        waiting.RemoveAll(x=>now-x.Created>90000);
        if(waiting.Count==0)return null;
        var item=waiting[0];waiting.RemoveAt(0);return item;
    }
}
