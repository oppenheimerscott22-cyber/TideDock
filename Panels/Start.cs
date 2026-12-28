using System.Runtime.InteropServices;
using System.Windows.Interop;
namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    record Entry(string Name,string Link);
    [StructLayout(LayoutKind.Sequential)]struct IconSize { public int X,Y; }
    [ComImport,Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory{[PreserveSig]int GetImage(IconSize size,uint flags,out nint bmp);}
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int SHCreateItemFromParsingName(string path,nint context,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out IShellItemImageFactory image);
    [DllImport("gdi32.dll")]static extern bool DeleteObject(nint h);
    static BitmapSource? LoadIcon(string path){
        try{
            var id=typeof(IShellItemImageFactory).GUID;
            if(SHCreateItemFromParsingName(path,0,ref id,out var image)!=0)return null;
            try{
                if(image.GetImage(new IconSize{X=64,Y=64},4,out var h)!=0||h==0)return null;
                try{
                    var bmp=Imaging.CreateBitmapSourceFromHBitmap(h,0,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
                    bmp.Freeze();return bmp;
                }finally{DeleteObject(h);}
            }finally{Marshal.ReleaseComObject(image);}
        }catch{return null;}
    }
    static List<Entry> Installed(){
        Dictionary<string,Entry> apps=new(StringComparer.OrdinalIgnoreCase);
        foreach(var folder in new[]{Environment.SpecialFolder.Programs,Environment.SpecialFolder.CommonPrograms}){
            try{
                var dir=Folder(folder);if(dir.Length==0)continue;
                foreach(string path in Directory.EnumerateFiles(dir,"*.lnk",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Hidden})){
                    string name=Path.GetFileNameWithoutExtension(path);
                    if(name.Contains("卸载")||name.Contains("uninstall",StringComparison.OrdinalIgnoreCase))continue;
                    apps.TryAdd(name,new(name,path));
                }
            }catch{}
        }
        try{
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            dynamic view=shell.NameSpace("shell:AppsFolder");
            foreach(dynamic item in view.Items()){
                string name=item.Name,id=item.Path;
                if(!string.IsNullOrEmpty(name)&&!string.IsNullOrEmpty(id)&&id.Contains('!')&&!id.Contains(':')&&!id.Contains('\\'))
                    apps.TryAdd(name,new(name,"shell:AppsFolder\\"+id));
            }
        }catch{}
        return apps.Values.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToList();
    }
    readonly Dictionary<string,BitmapSource?> icons=new();
    readonly SemaphoreSlim iconSlots=new(3);
    readonly List<Entry> visited=[];
    Task<List<Entry>>? known;
    async Task GetIconAsync(Image view,string path){
        if(!icons.TryGetValue(path,out var icon)){
            await iconSlots.WaitAsync();
            try{
                if(!view.IsLoaded||dead)return;
                icon=await Task.Run(()=>LoadIcon(path));
                if(icons.Count>320)icons.Clear();
                icons[path]=icon;
            }finally{iconSlots.Release();}
        }
        view.Source=icon;
    }
    TextBox? startSearch;
    Task<string[]?>? pinRead;
    Task<List<Entry>>? additions;
    Action? resetStart;
    int startView;
    bool expandedPins;
    int startBuild;
    long pinDeadline;
    FrameworkElement StartPage(){
        int build=++startBuild;
        var grid=Box("*","70 * 1 62");
        var firstRow=Put(grid,Pad(Box("* 34"),34,12,0,2));
        var input=Put(firstRow,Box());
        DragGrip(firstRow,1);
        var r=book.Get("Start","Border#TaskbarSearchBackground");
        var query=startSearch=Field(input,"搜索应用",radius:Math.Max(18,Number(r["CornerRadius"])));
        query.Loaded+=(_,_)=>{if(page==1&&IsActive)query.Focus();};
        var stack=new StackPanel();
        var sc=Put(grid,Scroll(stack),0,1);
        stack.Margin=new Thickness(34,0,28,14);
        Put(grid,new Border{Background=Line},0,2);
        var foot=Put(grid,Pad(Box("* a a"),42,0,38,0),0,3);
        Put(foot,Btn(Label("\uE77B",Environment.UserName),"账户设置",()=>Open("ms-settings:yourinfo"),184,38,null,
            "StartDocked.NavigationPaneButton#UserTileButton > Grid > Border")).HorizontalAlignment=HorizontalAlignment.Left;
        Put(foot,Tool("\uE713","Windows 设置",()=>openPanel(3)),1);
        var power=Put(foot,Btn(Glyph("\uE7E8",18),"电源：锁定、睡眠、关机或重启",TogglePower,42,38,null,
            "StartDocked.NavigationPaneButton#PowerButton > Grid > Border"),2);
        power.PreviewMouseRightButtonUp+=(_,e)=>{e.Handled=true;Open("ms-settings:powersleep");};
        AttachPower(grid,power,sc);

        var apps=new List<Entry>();var pins=new List<Entry>();var recent=new List<Entry>();
        var groups=new List<(string Name,List<Entry> Items)>();
        bool loading=true,exportFailed=false;
        string? selectedGroup=null;
        Entry? first=null;
        Action? more=null;
        void Run(Entry entry){
            if(entry.Name=="设置"||entry.Link.Contains("windows.immersivecontrolpanel_",StringComparison.OrdinalIgnoreCase)){openPanel(3);return;}
            if(entry.Name is "文件资源管理器" or "File Explorer"){openPanel(0);return;}
            Open(entry.Link);visited.Remove(entry);visited.Insert(0,entry);
            if(visited.Count>8)visited.RemoveAt(visited.Count-1);
            Dismiss();
        }
        Image Icon(Entry entry,double size){
            var img=new Image{Width=size,Height=size,Stretch=Stretch.Uniform};
            img.Loaded+=(_,_)=>{if(img.Source==null)_=GetIconAsync(img,entry.Link);};
            return img;
        }
        Button Link(Entry entry,bool tile,string? subtitle=null){
            var cell=Box(tile?"*":"46 *",tile?"45 24":"*");
            Put(cell,Icon(entry,tile?32:28));
            var label=Txt(entry.Name,13);
            if(tile)label.TextAlignment=TextAlignment.Center;
            if(subtitle==null)Put(cell,Pad(label,3,0,3,0),tile?0:1,tile?1:0);
            else{
                var details=Put(cell,new StackPanel{VerticalAlignment=VerticalAlignment.Center},1);
                Put(details,label);Put(details,Txt(subtitle,12.5,Soft));
            }
            return Btn(cell,entry.Name,()=>Run(entry),0,tile?76:50,null,tile?StartTile:StartRow);
        }
        Grid Header(string title){
            var header=Put(stack,Pad(Box("* a"),10,5,10,2));
            header.Height=36;Put(header,Txt(title,15,Ink,true));
            return header;
        }
        Button Small(string text,Action action){
            var t=Txt(text,13);t.TextAlignment=TextAlignment.Center;
            return Btn(t,text,action,90,29,Card,"Button#ShowAllAppsButton > ContentPresenter");
        }
        void Collection(List<Entry> list,bool tiles){
            var host=Put(stack,new UniformGrid{Columns=tiles?8:2});
            int count=0;
            void Next(){
                int end=Math.Min(count+32,list.Count);
                while(count<end)Put(host,Link(list[count++],tiles));
                if(count>=list.Count)more=null;
            }
            more=Next;Next();
        }
        void Categories(){
            var cards=Put(stack,new UniformGrid{Columns=4});
            foreach(var (title,list) in groups){
                void Expand(){selectedGroup=title;Paint();}
                var card=Put(cards,Pad(Box("*","142 32"),5,3,5,10));
                var mini=Put(TileHost(card),new UniformGrid{Columns=2,Rows=2});
                int limit=list.Count>4?3:list.Count;
                for(int k=0;k<limit;k++){
                    var entry=list[k];
                    Put(mini,Btn(Icon(entry,32),entry.Name,()=>Run(entry),0,61,null,StartTile));
                }
                if(list.Count>4){
                    var mosaic=new UniformGrid{Columns=2,Rows=2,Width=46,Height=46};
                    foreach(var entry in list.Skip(3).Take(4))Put(mosaic,Icon(entry,18));
                    Put(mini,Btn(mosaic,"展开"+title,Expand,0,61,null,StartTile));
                }
                var text=Txt(title,13,Ink,true);text.TextAlignment=TextAlignment.Center;
                Put(card,Btn(text,title,Expand,0,31),0,1);
            }
            Grid TileHost(Grid parent){var inner=Box();Put(parent,Tile(inner,Card,12,8));return inner;}
        }
        void Paint(bool keepPosition=false){
            if(dead||page!=1||build!=startBuild)return;
            var position=keepPosition?sc.VerticalOffset:0;
            nextInkCheck=Environment.TickCount64+65;
            more=null;stack.Children.Clear();sc.ScrollToVerticalOffset(position);
            first=null;
            if(loading){Header("正在读取开始菜单…");return;}
            var key=query.Text.Trim();
            if(key.Length!=0||selectedGroup!=null){
                var result=key.Length==0?groups.First(x=>x.Name==selectedGroup).Items:
                    apps.Where(x=>x.Name.Contains(key,StringComparison.CurrentCultureIgnoreCase)).ToList();
                var heading=Header(key.Length>0?$"搜索结果   {result.Count}":selectedGroup!);
                Put(heading,Small("‹  返回",()=>{selectedGroup=null;if(query.Text.Length>0)query.Clear();else Paint();}),1);
                first=result.FirstOrDefault();
                if(first==null)Put(stack,Pad(Txt("没有匹配的应用",14,Soft),12,16,0,0));
                else Collection(result,key.Length==0);
                return;
            }
            first=pins.FirstOrDefault()??apps.FirstOrDefault();
            if(pins.Count>0){
                var pinHeader=Header("已固定");
                if(pins.Count>16)Put(pinHeader,Small(expandedPins?"收起  ⌃":"全部显示  ﹀",()=>{expandedPins=!expandedPins;Paint();}),1);
                var tiles=Put(stack,new UniformGrid{Columns=8});
                foreach(var app in pins.Take(expandedPins?pins.Count:16))Put(tiles,Link(app,true));
            }else if(exportFailed)Put(stack,Pad(Txt("未读取到系统固定项，仍可使用所有应用",13,Soft),10,7,0,4));
            var rec=visited.Concat(recent).Distinct().Take(6).ToList();
            if(rec.Count>0){
                Header("推荐");
                var recommended=Put(stack,new UniformGrid{Columns=3});
                foreach(var item in rec)Put(recommended,Link(item,false,visited.Contains(item)?"最近使用":"最近添加"));
            }
            var all=Header("全部");
            string[] modes=["类别","网格","列表"];
            var chooser=Put(all,Row(),1);
            for(int m=0;m<modes.Length;m++){
                int choice=m;
                var txt=Txt(modes[m],13,Ink,m==startView);txt.TextAlignment=TextAlignment.Center;
                Put(chooser,Btn(txt,modes[m]+"视图",()=>{startView=choice;Paint(true);},54,28,m==startView?Card:null));
            }
            if(startView==0)Categories();else Collection(apps,startView==1);
        }
        sc.ScrollChanged+=(_,e)=>{
            if(e.VerticalChange>0 && sc.ScrollableHeight-sc.VerticalOffset<160)more?.Invoke();
            if(e.VerticalChange!=0)nextInkCheck=Environment.TickCount64+80;
        };
        query.TextChanged+=(_,_)=>{selectedGroup=null;Paint();};
        query.KeyDown+=(_,e)=>{if(e.Key==Key.Enter&&first!=null&&!e.IsRepeat){e.Handled=true;Run(first);}};
        async Task Refresh(){
            try{
                known??=Task.Run(Installed);
                var pending=known;
                if(pinRead==null||pinRead.IsCompleted&&Environment.TickCount64>pinDeadline){
                    pinDeadline=Environment.TickCount64+300000;
                    pinRead=Task.Run(ReadPins);
                }
                var read=pinRead;
                var data=await pending;
                if(dead||build!=startBuild)return;
                apps=data;
                additions??=Task.Run(()=>NewApplications(data));
                groups=data.GroupBy(StartGroup).OrderBy(g=>g.Key=="其他").ThenByDescending(g=>g.Count())
                    .Select(g=>(g.Key,g.ToList())).ToList();
                recent=await additions;
                if(dead||build!=startBuild)return;
                if(!read.IsCompleted && loading){
                    await Task.WhenAny(read,Task.Delay(600));
                    if(dead||build!=startBuild)return;
                    if(!read.IsCompleted){loading=false;Paint();}
                }
                var links=await read;
                if(dead||build!=startBuild||read!=pinRead)return;
                exportFailed=links==null;
                pins=MatchPins(data,links);loading=false;Paint();
            }catch{if(!dead&&build==startBuild){loading=false;exportFailed=true;Paint();}}
        }
        resetStart=()=>{
            selectedGroup=null;
            if(query.Text.Length>0)query.Clear();else Paint();
            if(pinRead is {IsCompleted:true}&&Environment.TickCount64>pinDeadline){
                known=null;additions=null;_=Refresh();
            }
        };
        Paint();_=Refresh();
        return Pane(grid,book.Glass("Start","Border#AcrylicBorder"));
    }
}
