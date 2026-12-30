using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using static TideDock.Native.Win32;

namespace TideDock.Services;

internal sealed record DockApp(string Id,string Key,string Label,BitmapSource? Icon,nint[] Windows,double? Progress){
    internal nint ProgressWindow {get;init;}
}

// Owned by the scan worker. UI receives immutable snapshots, never shell objects.
internal sealed class DockCatalog : IDisposable
{
    readonly LinkedDock linked;
    internal DockCatalog(){linked=new LinkedDock();}
    static string BuddyLabel(string key)=>key=="workbuddyai"?"WorkBuddy 国际版":"WorkBuddy 国内版";
    const string Band=@"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband";
    static readonly string Links=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
    static readonly StringComparer CI=StringComparer.OrdinalIgnoreCase;
    sealed record Entry(string Id,string Key,string Label,BitmapSource? Icon,string Target);
    sealed record ProcessInfo(uint Pid,string Name,string Path,string AppId);
    sealed record WindowInfo(nint Handle,nint Screen,Entry App,double? Progress,long Sequence);
    readonly Dictionary<nint,(uint Owner,uint Pid,long Sequence,ProcessInfo Info)> windows=new();
    readonly Dictionary<string,Entry> cache=new(CI);
    readonly Dictionary<string,long> order=new(CI);
    readonly List<Entry> pins=new();
    Dictionary<string,Entry> launch=new(CI);
    volatile bool disposed;
    byte[]? lastPins;
    long checkPins,sequence;

    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint h,uint flags);
    [DllImport("user32.dll")] static extern nint GetWindow(nint h,uint cmd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern nint FindWindowExW(nint parent,nint after,string name,string? title);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint h,int property,out int value,int size);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint h,out RECT rect);
    // A tray process can leave a visible APPWINDOW stub after its player closes.
    // Use the restore rectangle for minimized windows, never their iconic bounds.
    internal static bool TaskSurface(nint h){
        if(h==0 || !IsWindowVisible(h))return false;
        if(DwmGetWindowAttribute(h,14,out int cloak,4)==0 && cloak!=0)return false;
        if(IsIconic(h)){
            var pos=new WINDOWPLACEMENT{length=Marshal.SizeOf<WINDOWPLACEMENT>()};
            if(!GetWindowPlacement(h,ref pos))return IsWindowVisible(h);
            var r=pos.rcNormalPosition;
            return r.Right-r.Left>1 && r.Bottom-r.Top>1;
        }
        if(!GetClientRect(h,out var client))return IsWindowVisible(h);
        return client.Right>1 && client.Bottom>1;
    }
    [DllImport("kernel32.dll")] static extern nint OpenProcess(uint rights,bool inherit,uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(nint proc,uint flags,StringBuilder path,ref int size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int GetApplicationUserModelId(nint proc,ref int size,StringBuilder id);
    [DllImport("shell32.dll")] static extern int SHGetNameFromIDList(byte[] pidl,uint type,out nint result);
    [DllImport("shell32.dll")] static extern int SHCreateItemFromIDList(byte[] pidl,in Guid iid,[MarshalAs(UnmanagedType.Interface)]out IImageFactory? image);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int SHCreateItemFromParsingName(string name,nint context,in Guid iid,[MarshalAs(UnmanagedType.Interface)]out IImageFactory? image);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint bitmap);
    [DllImport("user32.dll")] static extern nint GetClassLongPtrW(nint h,int index);
    [DllImport("user32.dll")] static extern nint SendMessageTimeoutW(nint h,uint message,nint w,nint l,uint flags,uint timeout,out nint result);
    [ComImport,InterfaceType(ComInterfaceType.InterfaceIsIUnknown),Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    interface IImageFactory {
        [PreserveSig] int GetImage(System.Drawing.Size size,uint flags,out nint bitmap);
    }

    internal static BitmapSource? ShellIcon(string? path,byte[]? pidl=null)
    {
        IImageFactory? image=null;
        nint bitmap=0;
        try{
            var iid=typeof(IImageFactory).GUID;
            int hr=pidl!=null ? SHCreateItemFromIDList(pidl,iid,out image)
                : SHCreateItemFromParsingName(path!,0,iid,out image);
            // ICONONLY | BIGGERSIZEOK. Shell owns the icon choice, including packaged assets.
            if(hr<0 || image==null || image.GetImage(new(64,64),5,out bitmap)<0 || bitmap==0)return null;
            var icon=Imaging.CreateBitmapSourceFromHBitmap(bitmap,0,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            icon.Freeze();return icon;
        }catch(Exception){return null;}
        finally{
            if(bitmap!=0)DeleteObject(bitmap);
            if(image!=null && Marshal.IsComObject(image))Marshal.ReleaseComObject(image);
        }
    }

    static BitmapSource? WindowIcon(nint h)
    {
        try{
            // WM_GETICON / class return borrowed handles. Never destroy those.
            if(SendMessageTimeoutW(h,0x7f,1,0,0x23,30,out nint icon)==0 || icon==0)
                icon=GetClassLongPtrW(h,-14);
            if(icon==0)icon=GetClassLongPtrW(h,-34);
            if(icon==0)return null;
            var src=Imaging.CreateBitmapSourceFromHIcon(icon,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();return src;
        }catch(Exception){return null;}
    }

    static string ShellName(byte[] pidl,uint kind)
    {
        if(SHGetNameFromIDList(pidl,kind,out nint s)<0 || s==0)return "";
        try{return Marshal.PtrToStringUni(s)??"";}
        finally{Marshal.FreeCoTaskMem(s);}
    }
    static bool Packaged(string s) => s.Length is > 3 and <= 256 && s.IndexOf('!')>0 &&
        s.Contains('_') && s.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '!');
    static bool LocalLink(string s) => s.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase) &&
        CI.Equals(Path.GetDirectoryName(s),Links) && File.Exists(s);
    static string LinkKey(string target,string label)
    {
        var raw=Path.GetFileNameWithoutExtension(target);
        if(CI.Equals(raw,"File Explorer"))return "explorer";
        var key=DockLayout.Canon(label);
        return key.Length>0?key:DockLayout.Canon(raw);
    }

    // Read the current user's ordered PIDL list, never execute content from the binary blob.
    // Only a local pinned shell link or a validated packaged application ID is launchable.
    static IEnumerable<byte[]> ItemLists(byte[] data)
    {
        for(int i=0;i+5<=data.Length;){
            int size=BitConverter.ToInt32(data,i+1);i+=5;
            if(size<4 || size>65535 || size>data.Length-i)yield break;
            int offset=i,end=i+size;
            while(offset+2<end){
                int item=BitConverter.ToUInt16(data,offset);
                if(item<2 || item>end-offset-2)break;
                offset+=item;
            }
            if(offset+2==end && BitConverter.ToUInt16(data,offset)==0)yield return data[i..end];
            i=end;
        }
    }

    void RefreshPins()
    {
        long now=Environment.TickCount64;
        if(now<checkPins)return;
        checkPins=now+5000;
        try{
            using var key=Registry.CurrentUser.OpenSubKey(Band,false);
            var data=key?.GetValue("Favorites") as byte[];
            if(lastPins!=null && data!=null && data.AsSpan().SequenceEqual(lastPins))return;
            List<Entry> next=new();
            if(data!=null){
                foreach(var pidl in ItemLists(data)){
                    try{
                        string target=ShellName(pidl,0x80028000); // SIGDN_DESKTOPABSOLUTEPARSING
                        bool packaged=Packaged(target);
                        if(!packaged && !LocalLink(target))continue;
                        string label=ShellName(pidl,0);
                        if(string.IsNullOrWhiteSpace(label))label=Path.GetFileNameWithoutExtension(target);
                        string name=packaged?DockLayout.Canon(target):LinkKey(target,label);
                        string id="pin:"+target.ToLowerInvariant();
                        var icon=ShellIcon(null,pidl) ?? ShellIcon(packaged?@"shell:AppsFolder\"+target:target);
                        next.Add(new(id,name,label,icon,target));
                    }catch(Exception){ /* a pin can be stale or uninstalled */ }
                }
            }
            // Older shells can lack the list. Do not append stale links to a valid ordered list.
            if(next.Count==0 && (data==null || data.Length>1) && Directory.Exists(Links)){
                foreach(var path in Directory.EnumerateFiles(Links,"*.lnk").OrderBy(File.GetCreationTimeUtc)){
                    var label=Path.GetFileNameWithoutExtension(path);
                    next.Add(new("pin:"+path.ToLowerInvariant(),LinkKey(path,label),label,ShellIcon(path),path));
                }
            }
            pins.Clear();pins.AddRange(next.DistinctBy(p=>p.Id,CI));
            lastPins=data??[];
        }catch(Exception){ /* leave the last complete pin list on a transient shell failure */ }
    }

    [StructLayout(LayoutKind.Sequential,Pack=4)]
    struct PropertyKey { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Explicit,Size=24)]
    struct Variant {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public nint Text;
    }
    [ComImport,InterfaceType(ComInterfaceType.InterfaceIsIUnknown),Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    interface IPropertyStore {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index,out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key,out Variant value);
    }
    [DllImport("shell32.dll")] static extern int SHGetPropertyStoreForWindow(nint hwnd,in Guid iid,[MarshalAs(UnmanagedType.Interface)]out IPropertyStore? store);
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref Variant value);
    // During a cold start the minimized UWP child may already be detached.
    // Use the frame's AppUserModelID, never a localized caption or host executable.
    internal static string FrameAppId(nint h){
        IPropertyStore? store=null;
        Variant value=default;
        try{
            var iid=typeof(IPropertyStore).GUID;
            if(SHGetPropertyStoreForWindow(h,iid,out store)<0 || store==null)return "";
            var key=new PropertyKey{Format=new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),Id=5};
            if(store.GetValue(key,out value)<0 || value.Type!=31 || value.Text==0)return "";
            var id=Marshal.PtrToStringUni(value.Text)??"";
            return Packaged(id)?id:"";
        }catch(COMException){return "";}
        finally{
            PropVariantClear(ref value);
            if(store!=null)Marshal.ReleaseComObject(store);
        }
    }
    static ProcessInfo Inspect(uint pid)
    {
        string path="",name="",appId="";
        nint proc=OpenProcess(0x1000,false,pid); // QUERY_LIMITED_INFORMATION
        if(proc!=0)try{
            StringBuilder b=new(1024);int n=b.Capacity;
            if(QueryFullProcessImageNameW(proc,0,b,ref n)){
                path=b.ToString();name=Path.GetFileNameWithoutExtension(path);
            }
            b.Clear();n=b.Capacity;
            if(GetApplicationUserModelId(proc,ref n,b)==0 && Packaged(b.ToString()))appId=b.ToString();
        }finally{CloseHandle(proc);}
        if(name==""){using var p=Process.GetProcessById((int)pid);name=p.ProcessName;}
        return new(pid,name,path,appId);
    }

    Entry Identify(ProcessInfo info,nint hwnd)
    {
        string key=DockLayout.Canon(info.Name);
        if(key is "ksolaunch" or "wpspdf" or "wpp" or "et")key="wps";
        var pin=pins.FirstOrDefault(x=>info.AppId!="" && CI.Equals(x.Target,info.AppId))
            ?? pins.FirstOrDefault(x=>!Packaged(x.Target) && x.Key==key);
        if(pin!=null)return pin;
        if(key=="applicationframehost")key=DockLayout.Canon(info.AppId);
        if(key.Length==0)key="pid-"+info.Pid;
        string target=info.AppId!=""?info.AppId:info.Path;
        string id="run:"+(target!=""?target:key).ToLowerInvariant();
        if(cache.TryGetValue(id,out var found))return found;
        string label=info.Name;
        try{
            if(info.Path!="" && !info.Path.StartsWith(@"\\") &&
                FileVersionInfo.GetVersionInfo(info.Path).FileDescription?.Trim() is { Length: >0 and <100 } caption)
                label=caption;
        }catch(Exception){}
        if(key=="systemsettings")label=System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName=="zh"?"设置":"Settings";
        var icon=info.AppId!=""?ShellIcon(@"shell:AppsFolder\"+info.AppId):null;
        if(key=="systemsettings" && icon==null)icon=ShellIcon(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),@"ImmersiveControlPanel\SystemSettings.exe"));
        icon??=WindowIcon(hwnd);
        if(icon==null && info.Path!="" && !info.Path.StartsWith(@"\\"))icon=ShellIcon(info.Path);
        return cache[id]=new(id,key,label,icon,target);
    }

    public Dictionary<nint,DockApp[]> Scan(nint[] monitors)
    {
        Dictionary<nint,DockApp[]> result=new();
        if(disposed || monitors.Length==0)return result;
        RefreshPins();
        HashSet<nint> seen=new();
        List<WindowInfo> all=new();
        EnumWindows((h,_)=>{
            try{
                if(!TaskSurface(h))return true;
                long ex=GetWindowLongPtrW(h,-20);
                if((ex&WS_EX_APPWINDOW)==0 && ((ex&(WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE))!=0 || GetWindow(h,4)!=0))return true;
                string cls=DockLayout.Class(h);
                if(cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or
                    "Windows.UI.Core.CoreWindow" or "TaskListThumbnailWnd" or "XamlExplorerHostIslandWindow" or "tooltips_class32")return true;
                if(GetWindowTextLengthW(h)==0 && !IsIconic(h) && (ex&WS_EX_APPWINDOW)==0)return true;
                GetWindowThreadProcessId(h,out uint pid);
                if(pid==0 || pid==Environment.ProcessId)return true;
                uint owner=pid;
                bool known=windows.TryGetValue(h,out var row) && row.Owner==owner;
                if(cls=="ApplicationFrameWindow"){
                    var child=FindWindowExW(h,0,"Windows.UI.Core.CoreWindow",null);
                    if(child!=0 && GetWindowThreadProcessId(child,out uint childPid)!=0 && childPid!=0)pid=childPid;
                    else if(known && IsIconic(h))pid=row.Pid;
                }
                if(!known || row.Pid!=pid){
                    var info=Inspect(pid);
                    if(cls=="ApplicationFrameWindow" && pid==owner && info.AppId=="" && FrameAppId(h) is {Length:>0} id)
                        info=info with{AppId=id};
                    windows[h]=row=(owner,pid,known?row.Sequence:++sequence,info);
                }
                seen.Add(h);
                if(CI.Equals(row.Info.Name,"explorer") && cls is not ("CabinetWClass" or "ExploreWClass" or "OperationStatusWindow"))return true;
                var app=Identify(row.Info,h);
                if(!order.ContainsKey(app.Id))order[app.Id]=row.Sequence;
                double? progress=null;
                if(app.Key is "explorer" or "chrome" or "msedge" or "quark" or "firefox" or "idm" or "idman" or "thunder" or "steam"){
                    char[] text=new char[260];int n=GetWindowTextW(h,text,text.Length);
                    if(n>0)progress=DockLayout.Progress(new string(text,0,n),cls=="OperationStatusWindow");
                }
                // MonitorFromWindow resolves the pre-minimize monitor for iconic windows.
                all.Add(new(h,MonitorFromWindow(h,2),app,progress,row.Sequence));
            }catch(Exception){ /* window or process closed mid-enumeration */ }
            return true;
        },0);
        foreach(var stale in windows.Keys.Where(x=>!seen.Contains(x)).ToArray())windows.Remove(stale);
        var routes=pins.ToDictionary(x=>x.Id,CI);
        foreach(var win in all)routes.TryAdd(win.App.Id,win.App);
        // Only real task windows (including minimized ones) and explicit pins belong in the dock.
        // Closing to the notification area leaves background processes, not open windows.
        foreach(var stale in order.Keys.Where(x=>!routes.ContainsKey(x)).ToArray())order.Remove(stale);
        if(cache.Count>96)foreach(var stale in cache.Keys.Where(x=>!routes.ContainsKey(x)).ToArray())cache.Remove(stale);
        foreach(var monitor in monitors){
            // Desk.List supplies primary first. Mirror handles, never move the real window.
            var local=all.Where(w=>monitor==monitors[0] || w.Screen==monitor).OrderBy(w=>w.Sequence).ToLookup(w=>w.App.Id,CI);
            var apps=pins.Concat(local.Where(g=>!pins.Any(p=>CI.Equals(p.Id,g.Key)))
                .OrderBy(g=>order[g.Key]).Select(g=>g.First().App));
            result[monitor]=apps.Select(app=>new DockApp(app.Id,app.Key,app.Key is "workbuddy" or "workbuddyai"?BuddyLabel(app.Key):app.Label,app.Icon,
                local[app.Id].Select(w=>w.Handle).Distinct().ToArray(),
                local[app.Id].Select(w=>w.Progress).FirstOrDefault(p=>p.HasValue)){
                    ProgressWindow=local[app.Id].FirstOrDefault(w=>w.Progress.HasValue)?.Handle??0
                }).ToArray();
        }
        Volatile.Write(ref launch,routes);
        linked.Update(result[monitors[0]]);
        return result;
    }

    public void Launch(DockApp app)
    {
        if(disposed || !Volatile.Read(ref launch).TryGetValue(app.Id,out var entry))return;
        try{
            string target=entry.Target;
            if(Packaged(target))target=@"shell:AppsFolder\"+target;
            else if(!LocalLink(target) && !(Path.IsPathFullyQualified(target) &&
                target.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) && File.Exists(target)))return;
            using var started=Process.Start(new ProcessStartInfo(target){UseShellExecute=true});
        }catch(Exception e){App.Log("launch: "+e.GetType().Name);}
    }

    public void Dispose(){disposed=true;linked.Dispose();Volatile.Write(ref launch,new Dictionary<string,Entry>(CI));}
}
