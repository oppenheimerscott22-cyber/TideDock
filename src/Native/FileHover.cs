using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows.Interop;
using System.Windows.Media;
using static TideDock.Native.Win32;

namespace TideDock.Native;

// The dock's HwndSource hosts drawings, not WPF controls with AllowDrop.
// Register only those HWNDs that can reveal a real destination. The source
// keeps the OLE drag; neither an icon nor a thumbnail is a file recipient.
[ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IHoverDropTarget {
    [PreserveSig] int DragEnter([MarshalAs(UnmanagedType.Interface)] IDataObject data,uint keys,POINT pt,ref uint effect);
    [PreserveSig] int DragOver(uint keys,POINT pt,ref uint effect);
    [PreserveSig] int DragLeave();
    [PreserveSig] int Drop([MarshalAs(UnmanagedType.Interface)] IDataObject data,uint keys,POINT pt,ref uint effect);
}

[ComVisible(true),ClassInterface(ClassInterfaceType.None)]
internal sealed class FileHover : IHoverDropTarget, IDisposable {
    [DllImport("ole32.dll")] static extern int OleInitialize(nint reserved);
    [DllImport("ole32.dll")] static extern void OleUninitialize();
    [DllImport("ole32.dll")] static extern int RegisterDragDrop(nint hwnd,[MarshalAs(UnmanagedType.Interface)] IHoverDropTarget target);
    [DllImport("ole32.dll")] static extern int RevokeDragDrop(nint hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern uint RegisterClipboardFormatW(string name);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    static readonly uint descriptorW=RegisterClipboardFormatW("FileGroupDescriptorW"),descriptorA=RegisterClipboardFormatW("FileGroupDescriptor");
    readonly Action? wake;
    nint host;
    bool ole;
    internal bool Registered=>host!=0;
    internal bool Active {get;private set;}
    internal FileKind Kinds {get;private set;}
    internal double Progress {get;private set;}
    internal const int IconDelay=340,TileDelay=230;
    int cell=-1;
    nint window;
    uint owner;
    double since;
    bool fired;

    internal FileHover(HwndSource source,Action? wake=null){
        this.wake=wake;
        source.Dispatcher.VerifyAccess();
        nint hwnd=source.Handle;
        if(hwnd==0 || source.RootVisual is not ContainerVisual)return;
        try{
            int hr=OleInitialize(0);
            if(hr>=0){
                ole=true;
                hr=RegisterDragDrop(hwnd,this);
                // HwndSource installs a default OLE target even on an all-drawing
                // root. Replace only that placeholder on our own new visual host,
                // never a WPF control, another process's HWND or a shell surface.
                const int AlreadyRegistered=unchecked((int)0x80040101);
                if(hr==AlreadyRegistered && RevokeDragDrop(hwnd)>=0)
                    hr=RegisterDragDrop(hwnd,this);
                if(hr>=0){host=hwnd;return;}
            }
            App.Log($"file hover unavailable: 0x{hr:X8}");
        }catch(Exception e){App.Log("file hover: "+e.GetType().Name);}
        Dispose();
    }
    internal static bool HasFormat(IDataObject data,uint id){
        if(id==0)return false;
        var format=new FORMATETC{cfFormat=unchecked((short)id),dwAspect=DVASPECT.DVASPECT_CONTENT,
            lindex=-1,tymed=TYMED.TYMED_HGLOBAL};
        try{return data.QueryGetData(ref format)==0;}catch(COMException){return false;}
    }
    internal static bool VirtualFiles(IDataObject data)=>HasFormat(data,descriptorW)||HasFormat(data,descriptorA);
    internal static bool OffersFiles(IDataObject data)=>HasFormat(data,15)||VirtualFiles(data);
    public int DragEnter(IDataObject data,uint keys,POINT pt,ref uint effect){
        effect=0;
        Cancel();
        try{
            if(!Registered)return 0;
            if(OffersFiles(data) && Registered){
                if(wake!=null){
                    try{Kinds=FileAffinity.Read(data);}catch(Exception){Kinds=FileKind.None;}
                    if(!Registered)return 0;
                }
                Active=true;
                wake?.Invoke();
            }
        }catch(Exception){Cancel();}
        return 0;
    }
    public int DragOver(uint keys,POINT pt,ref uint effect){effect=0;return 0;}
    public int DragLeave(){Cancel();return 0;}
    public int Drop(IDataObject data,uint keys,POINT pt,ref uint effect){
        effect=0; // DROPEFFECT_NONE: releasing over the dock must never move/delete the source.
        Cancel();return 0;
    }
    internal void Reset(){
        cell=-1;window=0;owner=0;fired=false;Progress=0;
    }
    internal void Cancel(){
        if(!Active)return;
        Active=false;Kinds=FileKind.None;Reset();wake?.Invoke();
    }
    internal void CheckHeld(){
        // Also recover if a source disappears without sending DragLeave.
        if(Active && (GetAsyncKeyState(27)<0 ||
            GetAsyncKeyState(1)>=0 && GetAsyncKeyState(2)>=0 && GetAsyncKeyState(4)>=0))Cancel();
    }
    // Dwell is sampled by the existing render clock, not by counting DragOver
    // messages (some sources send none while the cursor is stationary).
    internal bool Advance(int slot,nint target,double now,int delay){
        if(!Active || slot<0 || target==0){Reset();return false;}
        if(slot!=cell || target!=window){
            Reset();
            if(GetWindowThreadProcessId(target,out owner)==0 || owner==0 || !IsWindowVisible(target))return false;
            cell=slot;window=target;since=now;
        }
        if(fired)return false;
        Progress=Math.Clamp((now-since)/delay,0,1);
        if(Progress<1)return false;
        fired=true;Progress=0;
        return GetWindowThreadProcessId(target,out uint pid)!=0 && owner==pid && IsWindowVisible(target);
    }
    public void Dispose(){
        Active=false;Reset();
        if(host!=0){var old=host;host=0;RevokeDragDrop(old);}
        if(ole){ole=false;OleUninitialize();}
    }
}
