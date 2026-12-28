using System.Windows.Media.Imaging;
namespace AI_Island.Services;

// Only transient presentation data. No history, notification bodies or artwork on disk.
internal sealed record Bubble(string Kind,string Title,string Body,string Glyph,
    Action? Open=null,string Key="",int Duration=5400,double Progress=-1,
    MediaCard? Song=null,bool Alert=false) {
    public long Created {get;}=Environment.TickCount64;
    internal bool AutomaticSong {get;init;}
    public string Clock {get;}=DateTime.Now.ToString("HH:mm");
}
internal sealed record MediaCard(string Source,string Title,string Artist,bool Playing,
    bool Previous,bool Toggle,bool Next,BitmapSource? Cover);

internal sealed class BubbleQueue {
    const int Limit=32;
    readonly List<Bubble> waiting=[];
    readonly Dictionary<int,long> recent=[];
    internal int Count=>waiting.Count;
    internal bool Has(string kind)=>waiting.Exists(x=>x.Kind==kind);
    internal bool HasKey(string key)=>waiting.Exists(x=>x.Key==key);
    internal static int Dwell(int normal,int backlog)=>Math.Min(normal,backlog switch{
        >=10=>1350, >=5=>1750, >=2=>2400, 1=>3400, _=>normal
    });
    internal bool Accept(Bubble item,long now){
        if(item.Key!="" || item.Kind=="preview")return true;
        // Repeated copies from Windows and local IM recognition share a short window.
        // ChatGPT's Windows sender is also used by Codex. Do not merge
        // unrelated approvals, failures or concurrent tasks by app/time alone.
        string title=item.Title.Trim(),body=item.Body.Trim();
        if((item.Kind=="toast" && title is "ChatGPT" or "Codex") ||
           (item.Kind=="agent" && title=="Codex · 任务完成")){
            if(body.StartsWith("任务完成 · ",StringComparison.Ordinal))body=body["任务完成 · ".Length..];
            if(body.Length>=8 && body!="点击查看结果")title="OpenAI · 通知";
        }
        int fingerprint=HashCode.Combine(title,body);
        if(recent.TryGetValue(fingerprint,out long last) && now-last<3500)return false;
        if(recent.Count>=96)recent.Remove(recent.MinBy(k=>k.Value).Key);
        recent[fingerprint]=now;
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
            waiting.RemoveAt(stale<0?0:stale);
        }
        if(immediate)waiting.Insert(0,item);
        else if(item.Alert)waiting.Insert(waiting.TakeWhile(x=>x.Alert).Count(),item);
        else waiting.Add(item);
    }
    internal void Remove(Predicate<Bubble> match)=>waiting.RemoveAll(match);
    internal void Clear(){waiting.Clear();recent.Clear();}
    internal Bubble? Next(long now){
        waiting.RemoveAll(x=>now-x.Created>90000);
        if(waiting.Count==0)return null;
        var item=waiting[0];waiting.RemoveAt(0);return item;
    }
}
