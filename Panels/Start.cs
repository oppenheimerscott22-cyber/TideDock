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
    FrameworkElement StartPage(){
        var grid=Box("*","78 46 * 1 64");
        var firstRow=Put(grid,Pad(Box("* 42"),32,12,0,6));
        var input=Put(firstRow,Box());
        DragGrip(firstRow,1);
        var r=book.Get("Start","Border#TaskbarSearchBackground");
        var query=Field(input,"搜索应用",radius:Number(r["CornerRadius"]));
        query.Loaded+=(_,_)=>{if(page==1&&IsActive)query.Focus();};
        var header=Put(grid,Pad(Box("* a"),48,0,48,0),0,1);
        var caption=Put(header,Txt("已固定",16,Ink,true));
        var container=Put(grid,Pad(Box(),34,0,34,8),0,2);
        Put(grid,new Border{Background=Line},0,3);
        var foot=Put(grid,Pad(Box("* a a"),42,0,40,0),0,4);
        Put(foot,Btn(Label("\uE77B","我的账户"),"账户设置",()=>Open("ms-settings:yourinfo"),136,38,null,"StartDocked.NavigationPaneButton#UserTileButton > Grid > Border")).HorizontalAlignment=HorizontalAlignment.Left;
        Put(foot,Tool("\uE713","Windows 设置",()=>openPanel(3)),1);
        Put(foot,Btn(Glyph("\uE7E8"),"电源设置",()=>Open("ms-settings:powersleep"),40,36,null,"StartDocked.NavigationPaneButton#PowerButton > Grid > Border"),2);
        var data=new List<Entry>();bool all=false;Entry? first=null;
        void Run(Entry entry){
            if(entry.Name=="设置"){openPanel(3);return;}
            if(entry.Name is "文件资源管理器" or "File Explorer"){openPanel(0);return;}
            Open(entry.Link);visited.Remove(entry);visited.Insert(0,entry);
            if(visited.Count>8)visited.RemoveAt(visited.Count-1);
        }
        Button Link(Entry x,bool tile){
            var img=new Image{Width=tile?36:29,Height=tile?36:29};
            img.Loaded+=(_,_)=>_ = GetIconAsync(img,x.Link);
            var name=Txt(x.Name,13.5);var block=Box(tile?"*":"51 *",tile?"50 24":"*");
            if(tile)name.TextAlignment=TextAlignment.Center;
            Put(block,img);Put(block,Pad(name,5,0,5,0),tile?0:1,tile?1:0);
            return Btn(block,x.Name,()=>Run(x),0,tile?88:53,null,tile?StartTile:StartRow);
        }
        string[] favourites=["潮汐坞","Microsoft Edge","Microsoft Store","Outlook","Word","Excel","PowerPoint","微信","ChatGPT","Codex","Steam","Windows 终端","计算器","记事本","照片","画图","相机","时钟","设置","截图工具"];
        var change=Put(header,Box("104"),1);
        void Paint(){
            if(dead||page!=1)return;
            nextInkCheck=Environment.TickCount64+65;
            var key=query.Text.Trim();bool expanded=all||key.Length>0;
            var matches=data.Where(x=>x.Name.Contains(key,StringComparison.CurrentCultureIgnoreCase)).ToList();
            var fav=data.OrderBy(x=>{int n=Array.FindIndex(favourites,f=>x.Name.Equals(f,StringComparison.OrdinalIgnoreCase));return n<0?100:n;}).ToList();
            first=expanded?matches.FirstOrDefault():fav.FirstOrDefault();
            container.Children.Clear();change.Children.Clear();
            caption.Text=key.Length>0?$"搜索结果   {matches.Count}":expanded?"所有应用":"常用应用";
            Put(change,Btn(Txt(expanded?"   ‹    返回":"  所有应用   ›",13),expanded?"返回":"所有应用",()=>{
                all=!expanded;query.Clear();Paint();
            },104,31,Card,"Button#ShowAllAppsButton > ContentPresenter"));
            var stack=new StackPanel();var sc=Put(container,Scroll(stack));
            if(first==null){Put(stack,Pad(Txt("没有匹配的应用",14,Soft),16,18,0,0));return;}
            if(expanded){
                int count=0;
                void More(){for(int i=0;i<26&&count<matches.Count;i++)Put(stack,Link(matches[count++],false));}
                More();sc.ScrollChanged+=(_,e)=>{
                    if(sc.ScrollableHeight-sc.VerticalOffset<180)More();
                    if(e.VerticalChange!=0)nextInkCheck=Environment.TickCount64+80;
                };
                return;
            }
            var tiles=Put(stack,new UniformGrid{Columns=6});
            foreach(var app in fav.Take(18))Put(tiles,Link(app,true));
            bool recent=visited.Count>0;
            Put(stack,Pad(Txt(recent?"本次打开":"更多应用",16,Ink,true),14,20,0,10));
            var more=Put(stack,new UniformGrid{Columns=2});
            foreach(var app in (recent?visited:fav.Skip(18)).Take(6))Put(more,Link(app,false));
        }
        query.TextChanged+=(_,_)=>Paint();query.KeyDown+=(_,e)=>{if(e.Key==Key.Enter&&first!=null)Run(first);};
        async void Fill(){
            caption.Text="正在读取开始菜单…";
            known??=Task.Run(Installed);data=await known;Paint();
        }
        Fill();
        return Pane(grid,book.Glass("Start","Border#AcrylicBorder"));
    }
}
