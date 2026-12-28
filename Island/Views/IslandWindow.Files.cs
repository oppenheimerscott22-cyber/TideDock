using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AI_Island.Services;

namespace AI_Island.Views;

public partial class IslandWindow {
    const string ShelfApp="文件暂存",LatestApp="下载接力";
    readonly FileShelf _shelf=new();
    readonly DispatcherTimer _shelfExpiry=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly DispatcherTimer _dragExit=new(){Interval=TimeSpan.FromMilliseconds(175)};
    readonly DispatcherTimer _fileHover=new(){Interval=TimeSpan.FromMilliseconds(180)};
    bool _landing,_sending;
    ContentControl? _fileAnchor;
    DownloadRelay? _downloads;
    internal bool DownloadReady=>_downloads!=null;
    FileDrawer? _drawer;
    static bool IsFileCell(Caption value)=>value.App is ShelfApp or LatestApp;
    List<Caption> TransferCells(){
        var cells=new List<Caption>(2);
        var staged=_shelf.Staged;
        if(_landing)cells.Add(new(ShelfApp,"文件暂存","松手加入暂存","＋","",Guid.Empty));
        else if(staged.Count>0)cells.Add(new(ShelfApp,$"暂存 {staged.Count} 项  ·  拖出全部",
            Path.GetFileName(staged[^1]),"","↗",Guid.Empty));
        if(_shelf.Recent.Count>0)cells.Add(new(LatestApp,"下载就绪  ·  拖出最新",
            Path.GetFileName(_shelf.Recent[0].Path),"","↓",Guid.Empty));
        return cells;
    }
    string[] Bundle(string app)=>app==LatestApp
        ? _shelf.Recent.Count>0?[_shelf.Recent[0].Path]:[]
        : _shelf.Staged.ToArray();

    void SetupShelf(){
        AcceptFiles(this);
        _dragExit.Tick+=(_,_)=>EndLanding();
        _fileHover.Tick+=(_,_)=>{
            _fileHover.Stop();
            if(_fileAnchor is {IsMouseOver:true,Content:Caption cap} c && IsFileCell(cap) &&
               !PopupPageWindow.PointerDown() && !_sending && !_landing)OpenShelf(c);
        };
        _shelfExpiry.Tick+=(_,_)=>{
            if(_drawer!=null || _sending || _landing || AgentRail.IsMouseOver)return;
            if(_shelf.Expire(Environment.TickCount64))ShelfChanged();
        };
        IsVisibleChanged+=(_,_)=>{
            if(!IsVisible){_drawer?.Close();EndLanding();}
        };
        Closed+=(_,_)=>{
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
                    if(!_sending)ShelfChanged();
                },DispatcherPriority.Background);
            });
            _downloads=monitor;
        }catch(Exception ex){App.Log("download relay: "+ex.GetType().Name);}
    }
    void ShelfChanged(){
        if(_glassClosed)return;
        if(_shelf.Recent.Count>0)_shelfExpiry.Start();else _shelfExpiry.Stop();
        if(_shelf.Staged.Count+_shelf.Recent.Count==0)_drawer?.Close();
        if(_round%2!=0)_round--;
        _rotateAt=Environment.TickCount64+5000;
        RefreshFlow();
        _drawer?.Refresh();
    }
    void EndLanding(){
        _dragExit.Stop();
        if(!_landing)return;
        _landing=false;
        Card.Background=System.Windows.Media.Brushes.Transparent;
        if(!_glassClosed)RefreshFlow();
    }
    void AcceptFiles(Window host){
        host.AllowDrop=true;
        void Over(object sender,DragEventArgs e){
            e.Effects=DragDropEffects.None;e.Handled=true;
            if(_fsHidden || AdjustingPosition || !e.AllowedEffects.HasFlag(DragDropEffects.Copy))return;
            try{if(!e.Data.GetDataPresent(DataFormats.FileDrop,false))return;}
            catch(Exception){return;}
            e.Effects=DragDropEffects.Copy;
            _dragExit.Stop();
            if(_landing || host!=this || _sending)return;
            _landing=true;
            // The split opens a transparent seam exactly beneath a center drop.
            // Keep that narrow gap hittable for this drag only.
            Card.Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(1,0,0,0));
            PopupPageWindow.CloseSelf();
            RefreshFlow();
        }
        host.PreviewDragEnter+=Over;
        host.PreviewDragOver+=Over;
        host.PreviewDragLeave+=(_,_)=>{if(_landing)_dragExit.Start();};
        host.PreviewDrop+=(_,e)=>{
            e.Handled=true;e.Effects=DragDropEffects.None;
            try{
                if(_fsHidden || AdjustingPosition || !e.AllowedEffects.HasFlag(DragDropEffects.Copy) ||
                   e.Data.GetData(DataFormats.FileDrop,false) is not string[] batch)return;
                if(!_shelf.Add(batch)){ShelfNote("暂存最多 64 项，本次未加入");return;}
                e.Effects=DragDropEffects.Copy;
                EndLanding();
                ShelfChanged();
            }catch(Exception){ShelfNote("未能暂存，请从文件夹重新拖入");}
            finally{EndLanding();}
        };
    }
    static void ShelfNote(string text)=>MsgPopupWindow.Show("文件暂存",text,4);
    void DragFiles(FrameworkElement source,string[] paths){
        if(_sending || paths.Length==0)return;
        _sending=true;
        try{
            // No default move operation, no automatic send. Resolve the final
            // target through the original Windows drag session, not the pipe.
            var data=new DataObject(DataFormats.FileDrop,paths,false);
            SuiteLink.DragHint(TideDock.Native.FileAffinity.Union(paths));
            DragDrop.DoDragDrop(source,data,DragDropEffects.Copy);
        }catch(COMException){ShelfNote("拖出未完成，暂存仍保留");}
        finally{SuiteLink.DragHint(TideDock.Native.FileKind.None);_sending=false;ShelfChanged();}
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
