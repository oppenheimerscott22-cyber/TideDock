using TideDock.Native;

namespace TideDock.Services;

// Accessed on the dock dispatcher. A different topology always starts a new
// generation: an Explorer response from the previous desktop must never be saved.
internal sealed class LayoutMemory : IDisposable {
    readonly string root;
    readonly Action refresh;
    readonly Dictionary<string,string> ids=new(StringComparer.OrdinalIgnoreCase);
    ScreenProfile? profile;
    LayoutSnapshot? state;
    Desk[] observed=[];
    bool enabled,dirty,started,probing,refreshIdentity;
    int generation,attempts;
    long notBefore,readAt;
    enum Op {None,Enter,Edit,Save,Recall,Discover}
    Op request;
    public string Status{get;private set;}="布局记忆已关闭";
    public bool Ready=>enabled && started && state!=null && profile!=null;
    public bool Enabled {
        get=>enabled;
        set{
            if(enabled==value)return;
            enabled=value;
            Suspend();
            Status=value?"正在识别屏幕组合…":"布局记忆已关闭，已存的布局仍保留";
        }
    }
    internal LayoutMemory(string root,Action refresh){this.root=root;this.refresh=refresh;}
    string FileName(bool manual=false)=>Path.Combine(root,profile!.Key+(manual?".manual":"")+".json");
    string Prefix=>profile==null?"":$"{profile.Desks.Length} 屏 · ";
    static long Now=>Environment.TickCount64;
    void Flush(){
        if(!dirty || profile==null || state==null)return;
        try{state.Save(FileName());dirty=false;}
        catch(Exception e){Status=Prefix+"布局保存失败，请检查磁盘空间";App.Log("layout write "+e.GetType().Name);}
    }
    void Suspend(){
        Interlocked.Increment(ref generation);
        Flush();
        profile=null;state=null;observed=[];started=dirty=false;
        request=Op.None;attempts=0;notBefore=Now+1200;ids.Clear();
    }
    internal void DisplayChanging(){
        if(!enabled)return;
        Suspend();
        Status="等待显示器连接稳定…";
    }
    internal void DesktopEdited(){
        if(!Ready || request is Op.Save or Op.Recall or Op.Enter)return;
        request=Op.Edit;readAt=Now+420;
    }
    // The two buttons control a separate explicit checkpoint. Normal edits can
    // continue autosaving without overwriting the user's hand-picked snapshot.
    internal void Command(bool recall){
        if(!Ready || probing){Status=enabled?"请等屏幕组合稳定后再试":"请先开启布局记忆";return;}
        request=recall?Op.Recall:Op.Save;readAt=Now;
        Status=Prefix+(recall?"正在还原…":"正在保存…");
        Start();
    }
    internal void Observe(Desk[] desks){
        if(!enabled)return;
        if(desks.Length==0){if(observed.Length>0)DisplayChanging();return;}
        if(observed.Length!=desks.Length || !desks.All(observed.Contains)){
            Suspend();observed=desks;
            Status="等待屏幕组合稳定…";return;
        }
        if(Now<notBefore)return;
        if(profile==null || refreshIdentity){
            try{
                var next=ScreenProfile.Identify(desks);
                if(profile==null || next.Key!=profile.Key){
                    if(profile!=null){Suspend();observed=desks;return;}
                    var layout=LayoutSnapshot.Read(Path.Combine(root,next.Key+".json"),next);
                    profile=next;state=layout;
                    request=Op.Enter;readAt=Now;
                    Status=Prefix+"正在读取布局…";
                }
                refreshIdentity=false;
            }catch(Exception ex){
                Status="布局暂不可读，已保留原文件";notBefore=Now+15000;
                App.Log("layout read "+ex.GetType().Name);return;
            }
        }
        if(dirty)Flush();
        if(probing || Now<readAt)return;
        if(request==Op.None)request=Op.Discover;
        Start();
    }
    void Start(){
        if(probing || request==Op.None || profile==null || state==null)return;
        _=Run(profile,state,request,generation);
    }
    async Task Run(ScreenProfile screen,LayoutSnapshot data,Op op,int epoch){
        bool Valid()=>Volatile.Read(ref generation)==epoch;
        request=Op.None;probing=true;
        try{
            bool manual=op==Op.Recall && File.Exists(FileName(true));
            var goal=manual?LayoutSnapshot.Read(FileName(true),screen):data;
            bool restore=(op is Op.Enter or Op.Recall) && goal.Icons.Count>0;
            var seen=await DesktopIconView.Query(screen,restore?goal:null,Valid);
            if(!Valid())return;
            if(!screen.Matches(Desk.List())){DisplayChanging();return;}
            if(manual){
                data.Orders=goal.Orders;
                dirty=true;refresh();
            }
            started=true;attempts=0;
            if(seen.Hidden || seen.Automatic || seen.GridChanged){
                Status=Prefix+(seen.Hidden?"桌面图标已隐藏":seen.Automatic?"Windows 正在自动排列，请关闭后再还原":"图标网格已变化，请重新保存")+"；仅记忆坞顺序";
                if(op==Op.Save && !seen.GridChanged)Status=Prefix+"仅保存了坞顺序，桌面布局保持不变";
                if(seen.Hidden || seen.Automatic){request=Op.Enter;readAt=Now+20000;}
            }else if(restore){
                if(manual){
                    data.Icons=goal.Icons;data.StepX=goal.StepX;data.StepY=goal.StepY;dirty=true;
                }
                Status=Prefix+(seen.Changed>0?$"已还原 {seen.Changed} 个图标":"已匹配当前布局")+"和应用坞顺序";
            }else if(op==Op.Discover && data.Icons.Count>0){
                // Periodic discovery may add newly created shortcuts but must never
                // replace remembered positions with a Windows-generated reshuffle.
                if(seen.StepX==data.StepX && seen.StepY==data.StepY){
                    var taken=data.Icons.Values.ToHashSet();
                    foreach(var (k,v) in seen.Points)
                        if(data.Icons.Count<8192 && !data.Icons.ContainsKey(k) && taken.Add(v)){data.Icons.Add(k,v);dirty=true;}
                }
            }else if(seen.Points.Count>0){
                if(data.StepX!=seen.StepX || data.StepY!=seen.StepY || data.Icons.Count!=seen.Points.Count ||
                   seen.Points.Any(p=>!data.Icons.TryGetValue(p.Key,out var old) || old!=p.Value)){
                    data.Icons=seen.Points;data.StepX=seen.StepX;data.StepY=seen.StepY;dirty=true;
                }
                Status=Prefix+$"已记住 {data.Icons.Count} 个桌面图标和应用坞顺序";
            }
            if(op==Op.Save){
                data.Save(FileName(true));
                if(!seen.Automatic && !seen.Hidden)Status=Prefix+"已保存手动快照";
            }
            Flush();
            if(request==Op.None){readAt=Now+90000;refreshIdentity=true;}
        }catch(OperationCanceledException){}
        catch(Exception e){
            if(!Valid())return;
            Status=Prefix+"桌面暂不可用，已保留原布局";
            App.Log("layout "+op+" "+e.GetType().Name);
            if(op==Op.Enter || op==Op.Edit){
                request=op;readAt=Now+(attempts++<2?2100:30000);
                if(attempts>=3)started=true;
            }else readAt=Now+30000;
        }finally{probing=false;}
    }
    string Id(string id){
        if(ids.TryGetValue(id,out var cached))return cached;
        if(ids.Count>2048)ids.Clear();
        return ids[id]=ScreenProfile.Token(id);
    }
    internal DockApp[] Arrange(Desk screen,DockApp[] apps){
        if(!enabled || state==null || profile==null || !profile.Slots.TryGetValue(screen.Monitor,out var slot))return apps;
        if(!state.Orders.TryGetValue(slot,out var order))state.Orders[slot]=order=[];
        var present=new Dictionary<string,DockApp>(apps.Length);
        foreach(var a in apps)if(!present.TryAdd(Id(a.Id),a))return apps;
        int count=order.Count;
        var sorted=LayoutSnapshot.SortAndRemember(order,present.Keys.ToArray());
        if(count!=order.Count)dirty=true;
        return sorted.Select(k=>present[k]).ToArray();
    }
    internal DockApp[] Reorder(Desk screen,DockApp[] apps,string from,string to){
        if(!Ready || !profile!.Slots.TryGetValue(screen.Monitor,out var slot) ||
           !state!.Orders.TryGetValue(slot,out var order) || !LayoutSnapshot.Move(order,Id(from),Id(to)))return apps;
        dirty=true;Status=Prefix+"已记住本屏应用坞顺序";Flush();
        return Arrange(screen,apps);
    }
    public void Dispose(){enabled=false;Suspend();}
}
