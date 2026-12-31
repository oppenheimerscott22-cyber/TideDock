using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AI_Island.Services;

namespace AI_Island.Views;

internal partial class LyricPendant {
    static readonly Geometry start=Geometry.Parse("M0,0 L15,9 0,18 Z");
    static readonly Geometry pause=Geometry.Parse("M0,0 H5 V18 H0 Z M10,0 H15 V18 H10 Z");
    MediaCard? active;
    PlayerHeart.State heartState;
    int identity,transition;
    bool changing;
    internal bool OverPlate=>Plate.IsMouseOver;
    void SetupTools(){
        Plate.SizeChanged+=(_,_)=>{
            GlassClip.Rect=new Rect(Plate.RenderSize);
            if(direction<0)Canvas.SetTop(Plate,-Plate.ActualHeight);
            MsgPopupWindow.LyricMoved();
        };
        Plate.MouseEnter+=(_,_)=>LyricConductor.OverLyrics(true);
        Plate.MouseLeave+=(_,_)=>LyricConductor.OverLyrics(false);
        Previous.Click+=(_,_)=>Transport(-1);
        Toggle.Click+=(_,_)=>Transport(0);
        Next.Click+=(_,_)=>Transport(1);
        Like.Click+=(_,_)=>ChangeHeart();
        LocalLike.Click+=(_,_)=>{if(active is {} track&&LocalLike.IsEnabled)RefreshLocal(track,identity,true);};
        Plate.MouseEnter+=(_,_)=>{if(active is {} track&&LocalLike.IsEnabled)RefreshLocal(track,identity,false);};
        Closed+=(_,_)=>{identity++;transition++;active=null;};
    }
    void LayoutTools(bool expand){
        int number=++transition;
        double end=expand?136:78;
        bool move=animate && IsVisible && Plate.Opacity>.95;
        Tools.IsHitTestVisible=expand;
        if(expand)Tools.Visibility=Visibility.Visible;
        void Tween(FrameworkElement el,DependencyProperty property,double goal,Action? finished=null){
            double from=(double)el.GetValue(property);
            el.BeginAnimation(property,null);
            el.SetValue(property,goal);
            if(!move || Math.Abs(from-goal)<.001){finished?.Invoke();return;}
            var a=new DoubleAnimation(from,goal,TimeSpan.FromMilliseconds(expand?196:148)){
                FillBehavior=FillBehavior.Stop,EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
            if(finished!=null)a.Completed+=(_,_)=>{if(transition==number)finished();};
            el.BeginAnimation(property,a);
        }
        Tween(Tools,OpacityProperty,expand?1:0);
        Tween(Plate,HeightProperty,end,()=>{
            if(!expand)Tools.Visibility=Visibility.Collapsed;
            // A final layout pass can reposition the plate after SizeChanged,
            // particularly when the stack is attached above the capsule.
            if(IsVisible)Dispatcher.InvokeAsync(()=>{
                if(IsVisible && transition==number)MsgPopupWindow.LyricMoved();
            },System.Windows.Threading.DispatcherPriority.Loaded);
        });
    }
    internal void SetTools(MediaCard? track){
        if(track==active)return;
        var old=active;
        active=track;
        if(track==null){identity++;LayoutTools(false);return;}
        if(old==null)LayoutTools(true);
        PlayMark.Data=track.Playing?pause:start;
        AutomationProperties.SetName(Toggle,track.Playing?"暂停":"播放");
        if(!changing)EnableTransport();
        if(old?.Source==track.Source && old.Title==track.Title && old.Artist==track.Artist)return;
        _=UpdateHeart(track,++identity,null);
        RefreshLocal(track,identity,false);
    }
    bool localLiked;
    async void RefreshLocal(MediaCard card,int ticket,bool write){
        LocalLike.IsEnabled=false;
        if(!write)LocalHeart.Fill=Brushes.Transparent;
        var song=PlayerHeart.Identify(card);
        if(song==null&&card.Artist=="本机音乐"&&!string.IsNullOrWhiteSpace(card.Title))
            song=new TideMusic.LocalHearts.Song("本机音乐",card.Title.Trim(),"");
        if(song==null){LocalText.Text="本地";return;}
        bool desired=!localLiked;
        try{
            if(write&&!IslandMedia.HeartCurrent(card))return;
            var liked=await Task.Run(()=>{
                var db=TideMusic.LocalHearts.Library;
                if(write)db.Save(song,desired);
                return db.Read().Contains(song);
            });
            if(done||ticket!=identity)return;
            localLiked=liked;
            LocalText.Text="本地";
            LocalHeart.Fill=liked?Brushes.HotPink:Brushes.Transparent;
            AutomationProperties.SetName(LocalLike,liked?"取消本地喜欢":"本地喜欢");
            LocalLike.ToolTip=(liked?"取消本地喜欢":"添加到本地喜欢")+" · "+song.Player+"，不影响播放器账号";
        }catch{
            if(ticket==identity&&!done){LocalText.Text="失败";LocalLike.ToolTip="本地列表读写失败，请重试";}
        }finally{if(ticket==identity&&!done)LocalLike.IsEnabled=true;}
    }
    void EnableTransport(){
        Previous.IsEnabled=!changing && active?.Previous==true;
        Toggle.IsEnabled=!changing && active?.Toggle==true;
        Next.IsEnabled=!changing && active?.Next==true;
    }
    async void Transport(int direction){
        if(changing || active is not {} card)return;
        var button=direction switch{-1=>Previous,1=>Next,_=>Toggle};
        if(!button.IsEnabled)return;
        changing=true;EnableTransport();
        try{
            if(await IslandMedia.Control(card,direction) || active!=card || done)return;
            // Keep the error in the same row rather than spawning a toast.
            var previous=button.Content;
            button.Content=new TextBlock{Text="未响应",FontSize=12};
            try{await Task.Delay(1050);}
            finally{button.Content=previous;}
        }finally{changing=false;if(!done)EnableTransport();}
    }
    void ChangeHeart(){
        if(Like.IsEnabled && active is {} card && IslandMedia.HeartCurrent(card))
            _=UpdateHeart(card,identity,heartState.Where is PlayerHeart.Kind.Unconfirmed or PlayerHeart.Kind.Failed?null:heartState);
    }
    async Task UpdateHeart(MediaCard card,int ticket,PlayerHeart.State? request){
        Like.IsEnabled=false;Heart.Fill=Brushes.Transparent;
        LikeText.Text=request==null?"识别中":"处理中";
        AutomationProperties.SetHelpText(Like,"");
        PlayerHeart.State result;
        try{result=await PlayerHeart.Resolve(card,request);}
        catch{result=new(PlayerHeart.Kind.Failed,false);}
        if(ticket!=identity || done)return;
        heartState=result;
        string player=IslandMedia.Label(card.Source);
        string shortName=player switch{
            "网易云音乐"=>"网易云","QQ 音乐"=>"QQ音乐","Apple Music"=>"Apple",
            "酷狗音乐"=>"酷狗","酷我音乐"=>"酷我","汽水音乐"=>"汽水","咪咕音乐"=>"咪咕",
            "foobar2000" or "MusicBee"=>"播放器",_=>player
        };
        string label=result.Where switch{
            PlayerHeart.Kind.Local=>shortName+"未开放",
            PlayerHeart.Kind.Player=>shortName,
            PlayerHeart.Kind.Background=>shortName+"红心",
            PlayerHeart.Kind.NoTrack=>"未提供曲名",
            PlayerHeart.Kind.Unconfirmed=>"未确认 · 刷新",
            _=>"读取失败 · 重试"
        };
        LikeText.Text=label;
        Like.IsEnabled=result.Where is not (PlayerHeart.Kind.NoTrack or PlayerHeart.Kind.Local);
        Like.ToolTip=player+" · "+(result.Where switch{
            PlayerHeart.Kind.Player=>result.Liked?"取消播放器喜欢":"添加到播放器喜欢",
            PlayerHeart.Kind.Background=>"在后台核对当前曲目并操作红心",
            PlayerHeart.Kind.Local=>"未找到可核实的红心，不会写入本地",
            _=>"尚未确认状态，不会写入本地"
        });
        AutomationProperties.SetName(Like,result.Liked?"取消喜欢 · "+label:label);
        AutomationProperties.SetHelpText(Like,result.Where switch{
            PlayerHeart.Kind.Player=>"操作"+player+"当前曲目的喜欢状态，不另存本地。",
            PlayerHeart.Kind.Background=>"点击后后台核对"+player+"，已喜欢时再次点击才取消。",
            PlayerHeart.Kind.Local=>"播放器未提供可确认的红心。",
            PlayerHeart.Kind.Unconfirmed=>"点击只重新读取状态，不会重复提交。",
            _=>""
        });
        Heart.Fill=result.Liked?new SolidColorBrush(Color.FromRgb(241,72,100)):Brushes.Transparent;
    }
}
