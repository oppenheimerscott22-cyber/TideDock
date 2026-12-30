using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using TideDock.Native;
using TideDock.Services;
using TideDock.Views;
using static TideDock.Native.Win32;
using Forms=System.Windows.Forms;
namespace TideDock.Space;

internal sealed partial class SpaceHost : IDisposable {
    internal readonly Func<(string? Sky,string? Detail,string? Song,string? Artist,bool Playing,ImageSource? Art,Func<int,Task<bool>>? Control)> Now;
    internal readonly Action<string> Island;
    internal readonly Action<bool> Drag;
    internal readonly Action<string?> Files;
    readonly SpaceStore store;
    internal SpaceLayout Model {get;private set;}=null!;
    internal SpaceMaterial Material {get;private set;}=null!;
    internal SpaceWindow? Hub;
    internal FolderOrbit? Ring;
    bool ringRequested;
    internal void ShowRing(){ringRequested=true;Load(false);}
    internal void RingSettings(){
        Open();Hub?.RingSettings();
    }
    internal void RingToggle(bool on){
        if(on){ShowRing();return;}
        Model.Ring=false;Ring?.Close();
        Hub?.Render();Save();
    }
    internal void UseCards(){
        Model.PreferRing=false;Model.Ring=false;Model.Live=true;
        Ring?.Close();
        Sync();Save();
    }
    internal void RingChanged(string? focus=null){
        Ring?.Rebuild(focus);Hub?.Render();Save();
    }
    internal void NewPartition(Window? owner){
        if(Model.Groups.Count>=128){Tell("组件数量已达上限");return;}
        var dialog=new Microsoft.Win32.OpenFolderDialog{Title="创建分区 · 选择要显示的本地文件夹"};
        bool? ok=owner==null?dialog.ShowDialog():dialog.ShowDialog(owner);
        if(ok!=true)return;
        AddPartition(dialog.FolderName);
    }
    internal void AddPartition(string directory){
        if(!SpaceLayout.ValidFolder(directory)){Tell("请选择本地普通文件夹");return;}
        var existing=Model.Folders().FirstOrDefault(x=>string.Equals(x.Folder,directory,StringComparison.OrdinalIgnoreCase));
        if(existing!=null){
            existing.OffRing=false;RingChanged(existing.Id);Tell("已定位现有分区");return;
        }
        var item=Model.Add("File",new DirectoryInfo(directory).Name,directory).Active;
        Model.Focus.Scenes.Add(Model.Mode);
        RingChanged(item.Id);
    }
    internal string DisplayKey=>displayKey;
    internal void OrbitClosed(){Ring=null;if(!closed){Model.Ring=false;Save();Hub?.RefreshHub();}Timer();}
    internal Desk Primary=>screens[0];
    internal readonly Dictionary<SpaceGroup,SpaceWindow> Cards=new();
    SpaceRect? separating;
    SpaceGroup? emerging;
    readonly DispatcherTimer save=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(450)};
    readonly DispatcherTimer tick=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(1200)};
    readonly DispatcherTimer layout=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(800)};
    Desk[] screens=[];
    string displayKey="";
    internal string LayoutKey=>displayKey+"-"+Model.Mode;
    bool closed,dirty,loaded,loadPending,openRequested;
    bool liquid=GlassMenu.Liquid;
    string feedback="";
    long expires;
    long followAt;
    DateTime lastSource;
    DateTime lastMaterial;
    bool checking;
    internal string Status=>Environment.TickCount64<expires?feedback:store.Blocked?"工作区损坏 · 已保护原件，当前仅预览":
        store.Recovered?"已从潮汐上次备份恢复":Model.Ring?"圆环收纳  ·  拖动圆心，靠边吸附，内圈换分区、外圈翻文件":
        Model.Live?$"卡片收纳  ·  {Cards.Count} 组  ·  拖标题移动，右下角缩放，按屏幕和场景自动记忆":"预览中  ·  位置与分组只保存到潮汐，不改原桌面";
    public SpaceHost(string home,
        Func<(string?,string?,string?,string?,bool,ImageSource?,Func<int,Task<bool>>?)> now,
        Action<string> island,Action<bool> drag,Action<string?> files){
        store=new(home);Now=now;Island=island;Drag=drag;Files=files;
        save.Tick+=(_,_)=>Flush();
        tick.Tick+=(_,_)=>Pulse();
        layout.Tick+=(_,_)=>{layout.Stop();Reflow();};
    }
    internal void Tell(string text){
        feedback=text;expires=Environment.TickCount64+4200;
        Hub?.Notify(text);
        Ring?.Notify(text);
        foreach(var w in Cards.Values)if(w.IsActive||w.IsMouseOver)w.Notify(text);
    }
    internal void Save(){
        if(closed)return;
        dirty=true;save.Stop();save.Start();
    }
    void Flush(){
        save.Stop();
        if(!dirty||!loaded)return;
        try{store.Save(Model);dirty=false;}
        catch(Exception ex){App.Log("space save "+ex.GetType().Name);Tell("保存未完成，请检查可用空间和配置");}
    }
    public void Open()=>Load(true);
    public void Restore()=>Load(false);
    internal void RestoreCardsNow(){if(loaded)UseCards();else{restoreCards=true;Load(false);}}
    bool restoreCards;
    async void Load(bool open){
        if(closed)return;
        openRequested|=open;
        if(loadPending)return;
        try{
            if(!loaded){
                loadPending=true;
                Model=await Task.Run(store.Read);
                if(closed)return;
                Model.PreferRing|=Model.Ring;
                Model.LoadAppearance();
                if(!Model.ImportedFiling&&!store.Blocked&&!store.Recovered){
                    await Task.Run(()=>FilingRule.Import(Model,SpaceLayout.DeskData));
                    if(closed)return;
                }
                foreach(var group in Model.Groups)group.Individual=group.Individual?.Checked();
                Materials();
                // Older workspaces allowed Live and Ring simultaneously.
                Model.Live=Model.Live&&!Model.PreferRing&&!ringRequested&&Model.Restore&&!store.Blocked;
                Model.Ring=Model.Ring&&Model.Restore&&!store.Blocked;
                Book=new(Path.Combine(Path.GetDirectoryName(store.FileName)!,"moves.json"),SpaceIntake.Shelves);
                await Task.Run(Book.Read);
                if(closed)return;
                loaded=true;Screens();
                quiet.Tick+=CheckNew;
                EnableTools();
                if(Model.Live)Sync();
                if(Model.Ring)ringRequested=true;
            }
            if(restoreCards){restoreCards=ringRequested=false;UseCards();}
            if(ringRequested){
                ringRequested=false;Model.Ring=true;Model.PreferRing=true;Model.Live=false;
                foreach(var card in Cards.Values.ToArray())card.Retire();
                Cards.Clear();
                if(Ring==null){
                    Screens();
                    Ring=new FolderOrbit(this);
                    Ring.Present();
                }else Ring.Raise();
                Sync();Save();
            }
            if(!openRequested)return;
            openRequested=false;
            if(Hub==null){
                Screens();
                var pt=Forms.Cursor.Position;
                var d=At(pt.X,pt.Y);
                var r=Clamp(d,new(d.X+(d.Width-d.Px(994))/2,d.Top+(d.Bottom-d.Top-d.Px(670))/2,d.Px(994),d.Px(670)));
                Hub=new(this,null);
                Hub.Present(r,d,true);
            }else{
                Hub.Raise();
            }
            Timer();
            var request=afterOpen;afterOpen=null;
            request?.Invoke(Hub);
        }catch(Exception ex){App.Log("space open "+ex);Hub?.Close();Hub=null;Ring?.Close();Ring=null;}
        finally{loadPending=false;}
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    internal static extern nint SetThreadDpiAwarenessContext(nint context);
    // Keep this scope synchronous. Popups, activation and async material-ready
    // callbacks may all re-enter under the primary display's DPI context.
    internal readonly ref struct PhysicalPixels {
        readonly nint prior;
        public PhysicalPixels()=>prior=SetThreadDpiAwarenessContext(-4);
        public void Dispose(){if(prior!=0)SetThreadDpiAwarenessContext(prior);}
    }
    void Screens(){
        // A ComboBox popup or shell callback can enter with system-DPI coordinates.
        // Sample bounds, DPI and hardware IDs in the same physical coordinate space.
        using var dpi=new PhysicalPixels();
        ReadScreens();
    }
    void ReadScreens(){
        var desks=Desk.List();
        if(desks.Length==0)return;
        screens=desks;
        try{
            var profile=ScreenProfile.Identify(desks);
            hardware=profile.Hardware;displayKey=profile.Key;
        }catch{hardware=new();displayKey=string.Join(";",desks.Select(d=>$"{d.X},{d.Top},{d.Width},{d.Bottom},{d.Scale}"));}
    }
    public void ThemeChanged(){
        if(!loaded||closed||liquid==GlassMenu.Liquid)return;
        liquid=GlassMenu.Liquid;
        foreach(var w in Cards.Values)w.UpdateGlass();
        Hub?.UpdateGlass();
        Ring?.UpdateGlass();
    }
    public void DisplayChanged(){
        if(!loaded||closed)return;
        layout.Stop();layout.Start();
    }
    void Reflow(){
        try{
            if(Hub?.Moving==true||Ring?.Moving==true||Cards.Values.Any(w=>w.Moving)){DisplayChanged();return;}
            var previous=displayKey;
            var prior=screens;
            Screens();
            if(displayKey==previous&&prior.SequenceEqual(screens))return;
            if(Hub is {} h){
                var dest=At(CX(h.Box),CY(h.Box));
                Relocate(h,CardPose.Capture("","",h.Display,h.Box).Project(dest));
            }
            Ring?.Reposition();
            if(Model.Live)Sync(true);
            else Hub?.RefreshHub();
        }catch(Exception e){App.Log("space display "+e.GetType().Name);}
    }
    internal Desk At(int x,int y)=>screens.FirstOrDefault(d=>x>=d.X&&x<d.Right&&y>=d.Top&&y<d.Bottom,screens[0]);
    internal static SpaceRect Clamp(Desk d,SpaceRect r){
        var room=Room(d);
        int maxw=room.W,maxh=room.H;
        int w=Math.Clamp(r.W,Math.Min(maxw,d.Px(312)),maxw),h=Math.Clamp(r.H,Math.Min(maxh,d.Px(204)),maxh);
        return new(Math.Clamp(r.X,room.X,room.X+maxw-w),Math.Clamp(r.Y,room.Y,room.Y+maxh-h),w,h);
    }
    static int CX(SpaceRect r)=>r.X+r.W/2;
    static int CY(SpaceRect r)=>r.Y+r.H/2;
    internal void Relocate(SpaceWindow window,SpaceRect r){
        var d=At(CX(r),CY(r));
        var rect=Clamp(d,r);
        window.Position(rect,d);
    }
    internal void Reference(SpaceGroup group){
        if(group.Reference is not {} rect)return;
        var d=At(CX(rect),CY(rect));
        Remember(group,rect,d);
        if(Cards.TryGetValue(group,out var w))Relocate(w,rect);
        Save();Tell("参考位置已应用到潮汐副本，若重叠可拖动标题");
    }
    SpaceRect Slot(SpaceGroup g){
        if(SelectedPose(g) is {} saved){
            foreach(var d in screens)if(PanelKey(d)==saved.Screen)return saved.Project(d);
        }
        if(g.Positions.TryGetValue(LayoutKey,out var old))return Clamp(At(CX(old),CY(old)),old);
        var projected=Projected(g);
        // Imported coordinates are offered explicitly. By default keep the
        // original organizer's visible rectangles free, even on a second display.
        var obstacles=Model.Groups.Where(t=>t.Reference!=null&&t.Scenes.Contains("日常")).Select(t=>t.Reference!)
            .Concat(Cards.Where(p=>p.Key!=g).Select(p=>p.Value.Box)).ToList();
        static bool Touch(SpaceRect a,SpaceRect b)=>a.X<b.X+b.W+8&&b.X<a.X+a.W+8&&a.Y<b.Y+b.H+8&&b.Y<a.Y+a.H+8;
        if(projected!=null&&!obstacles.Any(o=>Touch(projected,o)))return projected;
        foreach(var d in screens.OrderByDescending(d=>projected!=null&&d==At(CX(projected),CY(projected)))){
            bool files=g.Tabs.Any(t=>t.Kind=="File");
            var desired=OnScreen(g,d)??g.Poses.FirstOrDefault(p=>p.Scene==Model.Mode);
            int width=projected!=null&&d==Primary?projected.W:d.Px(desired?.W??(files?400:354));
            int height=projected!=null&&d==Primary?projected.H:d.Px(desired?.H??(files?324:228));
            for(int x=d.X+d.Px(22);x<d.Right;x+=d.Px(88))
                for(int y=d.Top+d.Px(78);y<d.Bottom;y+=d.Px(58)){
                    var candidate=Clamp(d,new(x,y,width,height));
                    if(!obstacles.Any(o=>Touch(candidate,o)))return candidate;
                }
        }
        if(projected!=null)return projected;
        var main=screens[0];int offset=main.Px(18+Cards.Count*26);
        return Clamp(main,new(main.X+offset,main.Top+offset,main.Px(350),main.Px(270)));
    }
    internal void Select(SpaceGroup g){
        Model.Selected=g.Id;Save();Hub?.Render();
    }
    internal void Update(SpaceGroup g,SpaceWindow? skip=null){
        Save();
        Ring?.Rebuild();
        if(Hub!=skip)Hub?.RefreshHub();
        if(Cards.TryGetValue(g,out var w)&&w!=skip)w.Render();
    }
    internal void Switch(SpaceGroup g,int index){
        if(index<0||index>=g.Tabs.Count||index==g.Index)return;
        g.Index=index;Update(g);
    }
    internal void Pin(SpaceGroup g,bool on){
        if(on){
            if(!g.Scenes.Contains(Model.Mode))g.Scenes.Add(Model.Mode);
        }else g.Scenes.Remove(Model.Mode);
        Sync();Save();
    }
    internal void Solo(SpaceGroup g){
        Model.PreferRing=false;Model.Ring=false;Ring?.Close();
        Model.Mode="自选";Model.Live=true;
        foreach(var row in Model.Groups)row.Scenes.Remove("自选");
        Pin(g,true);
    }
    internal void Scene(string mode){
        Model.Mode=mode;
        var first=Model.Groups.FirstOrDefault(g=>g.Scenes.Contains(mode));
        if(first!=null)Model.Selected=first.Id;
        Sync(true);Save();
    }
    internal void Live(bool value){
        if(value&&Model.PreferRing){ShowRing();return;}
        if(!value){Model.Ring=false;Ring?.Close();}
        Model.Live=value;
        Sync();Save();
    }
    internal void Sync(bool reflow=false){
        if(closed)return;
        Ring?.Rebuild();
        var wanted=Model.Groups.Where(g=>Model.Live&&!Model.PreferRing&&!Model.Ring&&
            g.Scenes.Contains(Model.Mode)).Take(24).ToArray();
        foreach(var g in Cards.Keys.Except(wanted).ToArray()){
            var old=Cards[g];Cards.Remove(g);old.Retire();
        }
        foreach(var g in wanted){
            if(Cards.TryGetValue(g,out var old)){
                if(reflow){
                    Relocate(old,Slot(g));
                    if(SelectedPose(g)==null)Remember(g,old.Box,old.Display);
                    old.Render();
                }
                continue;
            }
            var r=Slot(g);var d=At(CX(r),CY(r));
            try{
                var w=new SpaceWindow(this,g);Cards.Add(g,w);
                w.Present(r,d,false,g==emerging?separating:null);
                if(SelectedPose(g)==null)Remember(g,r,d);
            }catch(Exception ex){
                if(Cards.Remove(g,out var failed))failed.Close();
                App.Log("space card "+ex);Tell("组件打开失败，保留原配置");
            }
        }
        Hub?.RefreshHub();Timer();
    }
    internal bool Merge(SpaceGroup a,SpaceGroup b){
        if(a.Tabs.Count==1&&Cards.TryGetValue(a,out var existing))a.Active.Standalone=existing.Box;
        if(b.Tabs.Count==1&&Cards.TryGetValue(b,out var target))b.Active.Standalone=target.Box;
        if(!Model.Join(a,b))return false;
        if(Cards.TryGetValue(b,out var receiver)&&Cards.Remove(a,out var sender)){
            sender.Retire(receiver.Box);receiver.Shimmer();
        }
        Sync();Update(b);Tell("已合组  ·  用「拆出」恢复独立组件");return true;
    }
    internal void Split(SpaceGroup g){
        if(Model.Separate(g) is not {} separate)return;
        if(Cards.TryGetValue(g,out var win)){
            var r=win.Box;
            separating=r;emerging=separate;win.Shimmer();
            var saved=separate.Active.Standalone;
            var free=Slot(separate);
            var d=At(CX(free),CY(free));
            Remember(separate,free with {W=d.Px((saved?.W??r.W)/win.Display.Scale),H=d.Px((saved?.H??r.H)/win.Display.Scale)},d);
        }
        try{Sync();Update(g);Tell("已拆出 "+separate.Active.Title);}
        finally{separating=null;emerging=null;}
    }
    internal void OnClosed(SpaceWindow w){
        if(w==Hub)Hub=null;
        if(w.Group is {} g&&Cards.GetValueOrDefault(g)==w)Cards.Remove(g);
        Timer();Flush();
    }
    internal void DropTab(SpaceGroup group,int tab,int x,int y){
        if(group.Locked||tab>=group.Tabs.Count||group.Tabs.Count<2)return;
        group.Index=tab;
        if(Model.Separate(group) is not {} next)return;
        var d=At(x,y);
        var saved=next.Active.Standalone;
        var scale=Cards.TryGetValue(group,out var source)?source.Display.Scale:d.Scale;
        Remember(next,new(x-d.Px(110),y-d.Px(20),d.Px(saved==null?378:saved.W/scale),d.Px(saved==null?290:saved.H/scale)),d);
        if(Cards.TryGetValue(group,out var src)){separating=src.Box;emerging=next;src.Shimmer();}
        try{Sync();Update(group);}
        finally{separating=null;emerging=null;}
    }
    void Timer(){
        if(!closed&&(Hub!=null||Cards.Count>0||Ring!=null))tick.Start();
        else tick.Stop();
    }
    void Pulse(){
        if(closed||!loaded)return;
        var fg=GetForegroundWindow();
        bool any=false;
        try{
            Hub?.Pulse(false);
            if(Ring!=null){Ring.Pulse(fg);any=Ring.IsVisible;}
            foreach(var window in Cards.Values.ToArray()){
                var sleep=Model.Suspend&&window.Display.HideForPlayback(fg);
                window.Pulse(sleep);
                any|=window.Awake;
            }
            if(Model.Follow&&!checking&&(any||Hub?.Awake==true)&&Environment.TickCount64>=followAt)
                Follow(false);
        }catch(Exception e){App.Log("space pulse "+e.GetType().Name);}
    }
    internal async void Follow(bool manual){
        if(checking||closed)return;
        checking=true;followAt=Environment.TickCount64+15000;
        try{
            var root=SpaceLayout.DeskData;
            var (stamp,fresh,appearance,finish)=await Task.Run(()=>{
                var time=File.GetLastWriteTimeUtc(Path.Combine(root,"widget-layout.json"));
                var appearance=File.GetLastWriteTimeUtc(Path.Combine(root,"settings.json"));
                var layout=!manual&&lastSource==time?null:SpaceLayout.Snapshot(root);
                return (time,layout,appearance,layout?.Finish??(lastMaterial!=appearance?SpaceFinish.Read(root):null));
            });
            if(closed||!manual&&!Model.Follow)return;
            if(finish!=null&&Model.Finish!=null){
                lastMaterial=appearance;
                if(finish!=Model.Finish){
                    Model.Finish=finish;
                    if(Model.Look.Surface=="跟随"){
                        Materials();
                        foreach(var card in Cards.Values)card.UpdateGlass();
                        Hub?.UpdateGlass();Ring?.UpdateGlass();
                    }
                    Save();
                }
            }
            if(fresh==null){if(manual)Tell("未找到可用的收纳来源，保留当前布局");return;}
            lastSource=stamp;
            if(Model.FollowFrom(fresh)){
                Ring?.Rebuild();
                foreach(var w in Cards.Values)if(w.Group?.Active.Kind=="File")w.Render();
                Hub?.RefreshHub();Save();Tell("已跟随分类目录变化");
            }else if(manual)Tell("分类目录已是最新，未覆盖位置或分组");
        }catch{if(manual)Tell("来源正在写入或不可用，保留现状");}
        finally{checking=false;}
    }
    public void Dispose(){
        if(closed)return;
        closed=true;tick.Stop();layout.Stop();Flush();
        StopWatch();DisableTools();
        Ring?.Close();
        Hub?.Close();
        foreach(var window in Cards.Values.ToArray())window.Close();
        Cards.Clear();
    }
}
