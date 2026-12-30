using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AI_Island.Native;
using AI_Island.Services;

namespace AI_Island.Views;

public partial class IslandWindow {
    const string ShelfApp="文件暂存",LatestApp="下载接力";
    readonly FileShelf _shelf=new();
    internal void SpaceShelf(string[] files){
        if(_shelf.Add(files)){
            ShelfChanged();ShelfNote("已从收纳剪贴板接收文件，可从顶部岛拖出。");
        }else ShelfNote("文件已暂存、已失效或超出容量");
    }
    readonly DispatcherTimer _shelfExpiry=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly DispatcherTimer _dragExit=new(){Interval=TimeSpan.FromMilliseconds(175)};
    readonly DispatcherTimer _fileHover=new(){Interval=TimeSpan.FromMilliseconds(180)};
    bool _landing,_sending,_fromShelf,_pendingFlow,_pendingShelf;
    enum FileHint { Off, Invite, Ready }
    FileHint _fileHint;
    bool _panelFileDrag;
    long _nextDragProbe;
    ContentControl? _fileAnchor;
    DownloadRelay? _downloads;
    internal bool DownloadReady=>_downloads!=null;
    FileDrawer? _drawer;
    PhonePulse[] _phoneTasks=[];
    string _sharedWindow="";
    static string SharedWindow(){
        foreach(var (id,name) in new[]{("agy","反重力"),("buddycn","WorkBuddy 国内版"),("buddyglobal","WorkBuddy 国际版")}){
            try{
                if(System.Threading.EventWaitHandle.TryOpenExisting(@"Local\TideLink.Window."+id,out var flag)){
                    using(flag)if(flag.WaitOne(0))return name;
                }
            }catch(UnauthorizedAccessException){}catch(System.Threading.WaitHandleCannotBeOpenedException){}
        }
        return "";
    }
    static bool IsFileCell(Caption value)=>value.App is ShelfApp or LatestApp;
    List<Caption> TransferCells(){
        var cells=new List<Caption>(3);
        if(_sharedWindow!="")cells.Add(new("潮汐互联",_sharedWindow,"手机已连接 · 切走暂停","","↗",Guid.Empty));
        foreach(var phone in _phoneTasks.Where(v=>v.Fresh))cells.Add(new("潮汐互联",(phone.FromPc?"电脑":"手机")+"  /  "+phone.Label,phone.State,"","↗",Guid.ParseExact(phone.Request,"N")));
        if(cells.Count==0&&_link!=null)cells.Add(new("潮汐互联","手机与电脑",_link.Summary,"","↗",Guid.Empty));
        var staged=_shelf.Staged;
        if(_landing)cells.Insert(0,new(ShelfApp,"文件暂存",staged.Count==0?"可同时添加多个文件":$"已暂存 {staged.Count} 项","＋","",Guid.Empty));
        else if(staged.Count>0)cells.Insert(0,new(ShelfApp,staged.Count==1?"已暂存  ·  拖出即可使用":$"已暂存 {staged.Count} 项  ·  可一起拖出",
            Path.GetFileName(staged[^1]),"","↗",Guid.Empty));
        if(_shelf.Recent.Count>0)cells.Add(new(LatestApp,"最近下载  ·  展开后单击打开",
            Path.GetFileName(_shelf.Recent[0].Path),"","↓",Guid.Empty));
        return cells;
    }
    string[] Bundle(string app)=>app==LatestApp
        ? _shelf.Recent.Count>0?[_shelf.Recent[0].Path]:[]
        : _shelf.Staged.ToArray();

    void FitFileCue(){
        if(_fileHint!=FileHint.Off && FileCue.Width!=_mainDraw)FileCue.Width=_mainDraw;
    }
    void ShowFileCue(FileHint hint){
        if(_fileHint==hint)return;
        _fileHint=hint;
        bool show=hint!=FileHint.Off,ready=hint==FileHint.Ready;
        TextRow.Visibility=show?Visibility.Hidden:Visibility.Visible;
        FileCue.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        FileCueArrow.BeginAnimation(TranslateTransform.YProperty,null);
        if(!show)return;
        FitFileCue();
        FileCueText.Text=ready?"松开即可暂存":"拖到这里暂存文件";
        FileCueRing.Opacity=ready?.82:.42;
        FileCueWash.Opacity=ready?.12:.055;
        FileCueArrow.Y=ready?1:0;
        if(IsVisible && SystemParameters.ClientAreaAnimation){
            FileCueArrow.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(-2,1,
                TimeSpan.FromMilliseconds(ready?115:360)){
                AutoReverse=!ready,RepeatBehavior=new RepeatBehavior(ready?1:2),
                FillBehavior=FillBehavior.Stop,EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}});
        }
    }
    internal void PanelFileDrag(bool active){
        _panelFileDrag=active && IsVisible && !_glassClosed && !_fsHidden && !AdjustingPosition && !_sending;
        if(!_panelFileDrag)EndLanding();
        else if(!_landing)ShowFileCue(FileHint.Invite);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct DragThreadInfo {
        internal int Size,Flags;
        internal nint Active,Focus,Capture,MenuOwner,MoveSize,Caret;
        internal Win32.RECT CaretRect;
    }
    [DllImport("user32.dll")]
    static extern bool GetGUIThreadInfo(uint threadId,ref DragThreadInfo info);
    static bool OleDragCapture(uint threadId){
        // Some Explorer views disable drag thumbnails. Distinguish their OLE
        // capture from a selection rectangle, a title bar or a scrollbar.
        var info=new DragThreadInfo{Size=Marshal.SizeOf<DragThreadInfo>()};
        if(!GetGUIThreadInfo(threadId,ref info) || info.Capture==0)return false;
        var name=new System.Text.StringBuilder(64);
        return Win32.GetClassNameW(info.Capture,name,name.Capacity)>0 && name.ToString()=="CLIPBRDWNDCLASS";
    }
    // Reuse the existing glass clock. A shell drag image is only an invitation;
    // the actual drop target must still validate CF_HDROP and Copy. No global
    // mouse hook, clipboard reads, or extra full-screen drag window.
    void ProbeFileDrag(){
        if(_sending || _landing || _panelFileDrag)return;
        long now=Environment.TickCount64;
        if(now<_nextDragProbe)return;
        _nextDragProbe=now+75;
        bool invite=!AdjustingPosition && !_fsHidden && _drag==null && !InArrival &&
            PopupPageWindow.PointerDown() &&
            Win32.ForegroundClassName() is ("CabinetWClass" or "ExploreWClass" or "Progman" or "WorkerW") &&
            (OleDragCapture(0) || Win32.IsWindowVisible(Win32.FindWindowW("SysDragImage",null)));
        ShowFileCue(invite?FileHint.Invite:FileHint.Off);
    }
    void SetupShelf(){
        AcceptFiles(this);
        var phoneTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(1)};
        DateTime read=DateTime.MinValue;bool checking=false;
        phoneTimer.Tick+=async (_,_)=>{
            if(checking||_glassClosed)return;
            checking=true;
            try{
                var shared=SharedWindow();
                if(shared!=_sharedWindow){_sharedWindow=shared;RefreshFlow();}
                var when=File.GetLastWriteTimeUtc(PhonePulse.Marker);
                if(when!=read){
                    var latest=await Task.Run(PhonePulse.Recent);
                    if(latest.Length>0||!File.Exists(PhonePulse.Marker))read=when;
                    if(!_glassClosed){_phoneTasks=latest;RefreshFlow();}
                }else if(_phoneTasks.Any(t=>!t.Fresh)){_phoneTasks=_phoneTasks.Where(t=>t.Fresh).ToArray();RefreshFlow();}
            }catch(IOException){}catch(UnauthorizedAccessException){}finally{checking=false;}
        };
        phoneTimer.Start();
        Closed+=(_,_)=>phoneTimer.Stop();
        _dragExit.Tick+=(_,_)=>EndLanding();
        _fileHover.Tick+=(_,_)=>{
            _fileHover.Stop();
            if(_fileAnchor is {IsMouseOver:true,Content:Caption cap} c && !IsDot(c) && IsFileCell(cap) &&
               !PopupPageWindow.PointerDown() && !_sending && !_landing)OpenShelf(c);
        };
        _shelfExpiry.Tick+=(_,_)=>{
            if(_drawer!=null || _sending || _landing || AgentRail.IsMouseOver)return;
            if(_shelf.Expire(Environment.TickCount64))ShelfChanged();
        };
        IsVisibleChanged+=(_,_)=>{
            if(!IsVisible){_panelFileDrag=false;_drawer?.Close();EndLanding();}
        };
        Closed+=(_,_)=>{
            _link?.Close();
            _downloads?.Dispose();_downloads=null;
            _shelfExpiry.Stop();_dragExit.Stop();_fileHover.Stop();
            _drawer?.Close();
        };
    }
    internal void SetDownloadRelay(bool enabled){
        if(!enabled){
            _downloads?.Dispose();_downloads=null;
            if(_shelf.Recent.Count!=0){_shelf.Recent.Clear();ShelfChanged();}
            return;
        }
        if(_downloads!=null || _glassClosed)return;
        try{
            var dir=DownloadRelay.Folder();
            if(dir.Length==0 || dir.StartsWith(@"\\") || Path.GetPathRoot(dir)==dir)return;
            DownloadRelay? monitor=null;
            monitor=new DownloadRelay(dir,path=>{
                if(Dispatcher.HasShutdownStarted)return;
                Dispatcher.InvokeAsync(()=>{
                    if(monitor!=_downloads || _glassClosed)return;
                    _shelf.Download(path,Environment.TickCount64);
                    ShelfChanged();
                },DispatcherPriority.Background);
            });
            _downloads=monitor;
        }catch(Exception ex){App.Log("download relay: "+ex.GetType().Name);}
    }
    void ShelfChanged(){
        if(_glassClosed)return;
        if(_sending){_pendingShelf=true;return;}
        if(_shelf.Recent.Count>0)_shelfExpiry.Start();else _shelfExpiry.Stop();
        if(_shelf.Staged.Count+_shelf.Recent.Count==0)_drawer?.Close();
        if(_round%2!=0)_round--;
        _rotateAt=Environment.TickCount64+5000;
        RefreshFlow();
        _drawer?.Refresh();
    }
    void EndLanding(bool refresh=true){
        _dragExit.Stop();
        ShowFileCue(_panelFileDrag && refresh?FileHint.Invite:FileHint.Off);
        if(!_landing)return;
        _landing=false;
        Card.Background=Brushes.Transparent;
        if(refresh && !_glassClosed)RefreshFlow();
    }
    void AcceptFiles(Window host){
        host.AllowDrop=true;
        bool OnLink(DragEventArgs e)=>host==this && _link!=null && _cells.Any(c=>
            c.Content is Caption {App:"潮汐互联"} && c.IsHitTestVisible &&
            new Rect(c.RenderSize).Contains(e.GetPosition(c)));
        void Over(object sender,DragEventArgs e){
            e.Effects=DragDropEffects.None;e.Handled=true;
            if(_fsHidden || AdjustingPosition || !e.AllowedEffects.HasFlag(DragDropEffects.Copy)){
                if(_landing)EndLanding();
                return;
            }
            bool link=OnLink(e);
            if(_fromShelf && !link)return;
            // Don't query a foreign OLE data object on every mouse move.
            try{
                if((!_landing || e.RoutedEvent==DragDrop.PreviewDragEnterEvent) &&
                   !e.Data.GetDataPresent(DataFormats.FileDrop,false)){
                    if(_landing)EndLanding();
                    return;
                }
            }catch(Exception){if(_landing)EndLanding();return;}
            e.Effects=DragDropEffects.Copy;
            _dragExit.Stop();
            if(host!=this || _sending)return;
            ShowFileCue(link?FileHint.Invite:FileHint.Ready);
            if(_landing || link)return;
            _fileHover.Stop();
            _landing=true;
            // The split opens a transparent seam exactly beneath a center drop.
            // Keep that narrow gap hittable for this drag only.
            Card.Background=new SolidColorBrush(Color.FromArgb(1,0,0,0));
            PopupPageWindow.CloseSelf();
            RefreshFlow();
        }
        host.PreviewDragEnter+=Over;
        host.PreviewDragOver+=Over;
        host.PreviewDragLeave+=(_,_)=>{if(_landing)_dragExit.Start();};
        host.PreviewDrop+=(_,e)=>{
            e.Handled=true;e.Effects=DragDropEffects.None;
            try{
                bool link=OnLink(e);
                if(_fsHidden || AdjustingPosition || (_fromShelf && !link) || !e.AllowedEffects.HasFlag(DragDropEffects.Copy) ||
                   e.Data.GetData(DataFormats.FileDrop,false) is not string[] batch)return;
                if(link){
                    // Never run file I/O or the phone confirmation inside OLE's
                    // nested message loop. Retain the explicit confirmation.
                    var target=_link;
                    Dispatcher.InvokeAsync(()=>{
                        if(_glassClosed || _link!=target || target==null)return;
                        try{OpenLink();target.OfferFiles(batch);}
                        catch(Exception){ShelfNote("未能分享，请重新拖入");}
                    },DispatcherPriority.Background);
                    return;
                }
                if(!_shelf.Add(batch)){
                    ShelfNote(batch.Length>FileShelf.Limit-_shelf.Staged.Count
                        ?$"最多暂存 {FileShelf.Limit} 项，请减少文件数量后重试。"
                        :"此项目不支持暂存，请选择本地文件或文件夹。");
                    return;
                }
                e.Effects=DragDropEffects.Copy;
                EndLanding(false);
                ShelfChanged();
            }catch(Exception){ShelfNote("暂存失败，请从资源管理器重新拖入。");}
            finally{if(_landing)EndLanding();}
        };
    }
    static void ShelfNote(string text)=>MsgPopupWindow.Show("文件暂存",text,4);
    void FinishFileDrag(){
        _sending=_fromShelf=false;
        // Defer row changes until the nested OLE loop has returned.
        if(_glassClosed || (!_pendingFlow && !_pendingShelf))return;
        bool shelf=_pendingShelf;
        _pendingShelf=_pendingFlow=false;
        Dispatcher.InvokeAsync(()=>{
            if(shelf)ShelfChanged();
            else RefreshFlow();
        },DispatcherPriority.Background);
    }
    void DragFiles(FrameworkElement source,string[] paths){
        if(_sending || _landing || _glassClosed || paths.Length==0)return;
        _fileHover.Stop();
        ShowFileCue(FileHint.Off);
        _fromShelf=_shelf.Staged.Contains(paths[0],StringComparer.OrdinalIgnoreCase);
        _sending=true;
        try{
            // No default move operation, no automatic send. Resolve the final
            // target through the original Windows drag session, not the pipe.
            var data=new DataObject(DataFormats.FileDrop,paths,false);
            SuiteLink.DragHint(TideDock.Native.FileAffinity.Union(paths));
            var result=DragDrop.DoDragDrop(source,data,DragDropEffects.Copy);
            if(_shelf.CompleteDrag(paths,result.HasFlag(DragDropEffects.Copy),_fromShelf))
                _pendingShelf=true;
        }catch(Exception ex) when(ex is COMException or InvalidOperationException or ArgumentException){
            App.Log("file drag: "+ex.GetType().Name);
            if(!_glassClosed)ShelfNote("拖放未完成，文件仍在列表中。");
        }finally{
            try{SuiteLink.DragHint(TideDock.Native.FileKind.None);}
            finally{FinishFileDrag();}
        }
    }
    void HoverShelf(ContentControl cell){
        _fileAnchor=cell;
        _fileHover.Stop();_fileHover.Start();
    }
    void OpenShelf(ContentControl cell){
        if(_fsHidden || !IsVisible || _sending || _landing || AdjustingPosition ||
           _shelf.Staged.Count+_shelf.Recent.Count==0)return;
        PopupPageWindow.CloseSelf();MsgPopupWindow.YieldToUser();
        if(_drawer==null){
            var pane=new FileDrawer(this,_shelf,ShelfChanged,DragFiles);
            _drawer=pane;
            AcceptFiles(pane);
            pane.Closed+=(_,_)=>{if(_drawer==pane)_drawer=null;};
        }
        _drawer.Open(cell);
    }
}
