using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AI_Island.Native;
using AI_Island.Services;

namespace AI_Island.Views;

public partial class IslandWindow {
    // The delayed collapse of a paused music capsule is *not* a session exit.
    // Only real source changes come through this path.
    MediaCard? _recordSong;
    RecordRim? _rim;
    bool _recordEnabled=true;
    void SetupRecord(){
        IslandMedia.ChangedSong=MediaChanged;
        Loaded+=(_,_)=>SyncRecord();
        IsVisibleChanged+=(_,_)=>SyncRecord();
        LocationChanged+=(_,_)=>_rim?.Follow();
        SizeChanged+=(_,_)=>_rim?.Follow();
        Card.SizeChanged+=(_,_)=>_rim?.Follow();
        DpiChanged+=(_,_)=>_rim?.DisplayChanged();
        Closed+=(_,_)=>{_recordSong=null;_rim=null;};
    }
    void MediaChanged(MediaCard? song){
        // Ignore a pre-existing idle browser session on startup or after a player exits.
        _recordSong=song!=null && (song.Playing || song.Source==_recordSong?.Source)?song:null;
        SetMusic(song);
        SyncRecord();
    }
    internal void SetRecordEnabled(bool on){
        if(_recordEnabled==on)return;
        _recordEnabled=on;
        SyncRecord();
    }
    void SyncRecord(){
        if(App.ShuttingDown || _glassClosed)return;
        if(!IsVisible || _fsHidden || SystemUiTracker.IsFullscreen || !_recordEnabled){
            _rim?.Clear();return;
        }
        if(!IsLoaded)return;
        if(_recordSong==null){_rim?.Exit();return;}
        try{
            _rim??=new RecordRim(this);
            _rim.Update(_recordSong);
        }catch(Exception err){App.Log("record: "+err.GetType().Name);}
    }

    // One owned top strip. Local y=0 is the spindle. The upper half is clipped
    // in the visual tree so a monitor above the primary never receives it.
    sealed class RecordRim : Window {
        const int HalfWidth=44,Radius=22;
        readonly IslandWindow host;
        readonly RecordFace face=new();
        readonly DispatcherTimer hover=new(){Interval=TimeSpan.FromMilliseconds(190)};
        MediaCard? item;
        bool leaving;
        int lastX=int.MinValue,lastWidth;
        internal RecordRim(IslandWindow island){
            host=island;
            Owner=island;Title="潮汐 · 顶边唱片";
            Width=HalfWidth*2;Height=HalfWidth;
            ResizeMode=ResizeMode.NoResize;WindowStyle=WindowStyle.None;
            Topmost=true;ShowInTaskbar=false;ShowActivated=false;
            AllowsTransparency=true;Background=Brushes.Transparent;
            var strip=new Canvas{ClipToBounds=true};
            var disc=new Viewbox{Child=face,Width=Radius*2,Height=Radius*2,IsHitTestVisible=false};
            Canvas.SetLeft(disc,HalfWidth-Radius);Canvas.SetTop(disc,-Radius);
            strip.Children.Add(disc);
            var hit=new Border{Width=2*Radius,Height=2*Radius,Cursor=Cursors.Hand,
                CornerRadius=new(Radius),Background=Brushes.Transparent};
            Canvas.SetLeft(hit,HalfWidth-Radius);Canvas.SetTop(hit,-Radius);
            strip.Children.Add(hit);
            Content=strip;
            SourceInitialized+=(_,_)=>((HwndSource)PresentationSource.FromVisual(this)).AddHook(Filter);
            hover.Tick+=(_,_)=>{
                hover.Stop();
                if(hit.IsMouseOver && item!=null && !MsgPopupWindow.Showing && !PopupPageWindow.IsOpen)
                    IslandMedia.Reveal();
            };
            hit.MouseEnter+=(_,_)=>{if(item!=null)hover.Start();};
            hit.MouseLeave+=(_,_)=>hover.Stop();
            hit.MouseLeftButtonUp+=async (_,e)=>{
                hover.Stop();e.Handled=true;
                if(item is {} song && (!song.Toggle || !await IslandMedia.Control(song,0)) && item==song)
                    IslandMedia.Reveal();
            };
            hit.MouseRightButtonUp+=(_,e)=>{hover.Stop();e.Handled=true;if(item!=null)IslandMedia.Reveal();};
            Closed+=(_,_)=>{hover.Stop();item=null;face.Reset();};
        }
        nint Filter(nint h,int msg,nint w,nint l,ref bool handled){
            if(msg==0x21){handled=true;return 3;} // MA_NOACTIVATE
            if(msg==0x84){
                int xy=unchecked((int)l);
                Point p=PointFromScreen(new Point(unchecked((short)xy),xy>>16));
                double x=p.X-HalfWidth;
                if(item==null || x*x+p.Y*p.Y>Radius*Radius){handled=true;return -1;}
            }
            return 0;
        }
        internal void Update(MediaCard song){
            item=song;leaving=false;
            if(!IsVisible){Position();Show();lastX=int.MinValue;}
            Follow();
            face.Set(song);
        }
        internal void Exit(){
            if(!IsVisible || leaving)return;
            hover.Stop();item=null;leaving=true;
            face.Dissolve(()=>{if(leaving && item==null)Clear();});
        }
        internal void Clear(){
            hover.Stop();item=null;leaving=false;
            face.Reset();
            if(IsVisible)Hide();
            lastX=int.MinValue;
        }
        internal void DisplayChanged(){face.RefreshRate();lastX=int.MinValue;Follow();}
        internal void Follow(){if(IsVisible)Position();}
        internal static int Center(int left,int right,int center,int cardWidth,int radius,int gap){
            int x=center-cardWidth/2-gap-radius;
            if(x-radius<left)x=center+(cardWidth+1)/2+gap+radius;
            return Math.Clamp(x,left+radius,Math.Max(left+radius,right-radius));
        }
        void Position(){
            if(!Win32.GetWindowRect(new WindowInteropHelper(host).Handle,out var r))return;
            var (work,dpi)=Win32.PrimaryWorkArea();
            double scale=dpi/96d;
            int Px(double dip)=>(int)Math.Round(scale*dip);
            int center=Center(work.Left,work.Right,(r.Left+r.Right)/2,Px(host.Card.Width),Px(Radius),Px(8));
            int x=center-Px(HalfWidth),width=Px(Width);
            if(lastX==x && lastWidth==width)return;
            var handle=new WindowInteropHelper(this).Handle;
            if(handle==0){Left=x/scale;Top=0;return;}
            if(Win32.SetWindowPos(handle,0,x,0,width,Px(Height),Win32.SWP_NOACTIVATE|Win32.SWP_NOZORDER)){
                lastX=x;lastWidth=width;
            }
        }
    }
}
