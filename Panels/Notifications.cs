using Windows.Media.Control;
using Windows.Storage.Streams;
using Manager=Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session=Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Playback=Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace TideDock.Panels;
public sealed partial class DesktopPanel {
    DateTime selected=DateTime.Today,month=new(DateTime.Today.Year,DateTime.Today.Month,1);
    TextBlock? clock,track,artist,playIcon;
    Image? artwork;
    TextBlock? emptyArt;
    Manager? media;
    bool busy,denied;
    string? mediaKey;
    int epoch;
    async void PlaybackCommand(int dir){
        try{
            var current=media?.GetCurrentSession();
            if(current==null){Note("未检测到正在使用的媒体应用");return;}
            bool ok=dir switch{0=>await current.TryTogglePlayPauseAsync(),1=>await current.TrySkipNextAsync(),_=>await current.TrySkipPreviousAsync()};
            if(!ok)Note("当前应用不支持这项操作");
        }catch{Note("媒体会话已结束");}
    }
    async void RefreshMedia(){
        if(clock!=null)clock.Text=DateTime.Now.ToString("HH:mm");
        if(dead||busy||denied||page!=2||track==null||artist==null||artwork==null||playIcon==null||emptyArt==null)return;
        busy=true;int ticket=epoch;
        try{
            media??=await Manager.RequestAsync();
            if(dead||page!=2||ticket!=epoch)return;
            var current=media.GetCurrentSession();
            if(current==null){
                mediaKey=null;track.Text="暂无媒体";artist.Text="在音乐或视频应用中播放后会显示在这里";
                artwork.Source=null;playIcon.Text="\uE768";emptyArt.Visibility=Visibility.Visible;return;
            }
            playIcon.Text=current.GetPlaybackInfo()?.PlaybackStatus==Playback.Playing?"\uE769":"\uE768";
            var props=await current.TryGetMediaPropertiesAsync();
            if(dead||page!=2||ticket!=epoch)return;
            string key=current.SourceAppUserModelId+"\n"+props.Title+"\n"+props.Artist;
            if(key==mediaKey)return;
            mediaKey=key;track.Text=string.IsNullOrWhiteSpace(props.Title)?"媒体播放":props.Title;artist.Text=props.Artist;
            artwork.Source=null;emptyArt.Visibility=Visibility.Visible;
            if(props.Thumbnail==null)return;
            using var stream=await props.Thumbnail.OpenReadAsync();
            if(stream.Size is 0 or >12582912)return;
            using var reader=new DataReader(stream);
            var length=await reader.LoadAsync((uint)stream.Size);
            if(dead||page!=2||ticket!=epoch||length!=stream.Size)return;
            byte[] bytes=new byte[length];reader.ReadBytes(bytes);
            using var ms=new MemoryStream(bytes);
            var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.DecodePixelWidth=600;
            image.StreamSource=ms;image.EndInit();image.Freeze();artwork.Source=image;emptyArt.Visibility=Visibility.Collapsed;
        }catch(UnauthorizedAccessException){denied=true;track.Text="未获媒体访问权限";artist.Text="其余面板仍可使用";}
        catch{mediaKey=null;}finally{busy=false;}
    }
    FrameworkElement NotificationsPage(){
        epoch++;mediaKey=null;
        var outer=Box("394 14 *","*");
        var left=Put(outer,Box("*","444 12 *"));
        var right=Put(outer,Box("*","244 12 *"),2);
        var pane=book.Glass("Notifications","Windows.UI.Xaml.Controls.Grid#MediaTransportControlsRegion");
        var dims=book.Get("Notifications","Windows.UI.Xaml.Controls.Grid#ThumbnailImage");
        var thumbCorner=book.Get("Notifications","Windows.UI.Xaml.Controls.Grid#ThumbnailImage > Windows.UI.Xaml.Controls.Border");
        double size=Number(dims["Width"]),radius=Number(thumbCorner["CornerRadius"]);
        var music=Box("*","14 300 12 25 22 60");
        Put(left,Pane(music,pane));
        var art=Put(music,Box(),0,1);art.Width=art.Height=size;
        art.Clip=new RectangleGeometry(new Rect(0,0,size,size),radius,radius);
        var gradient=new LinearGradientBrush(Color.FromRgb(36,66,84),Color.FromRgb(16,20,39),65);
        albumBase=art;albumGradient=gradient;art.Background=clear&&!liquid?Clear:gradient;
        emptyArt=Put(art,Glyph("\uE8D6",72,B("#C5D6F7FF")));artwork=Put(art,new Image{Stretch=Stretch.UniformToFill});
        track=Put(music,Pad(Txt("暂无媒体",16,Ink,true),14,0,14,0),0,3);
        artist=Put(music,Pad(Txt("未连接播放器",12,Soft),14,0,14,0),0,4);
        track.TextAlignment=artist.TextAlignment=TextAlignment.Center;
        var keys=Put(music,Row(),0,5);keys.HorizontalAlignment=HorizontalAlignment.Center;
        Put(keys,Tool("\uE892","上一首",()=>PlaybackCommand(-1),60));playIcon=Glyph("\uE768",20);
        Put(keys,Btn(playIcon,"播放或暂停",()=>PlaybackCommand(0),56,44,Hover));Put(keys,Tool("\uE893","下一首",()=>PlaybackCommand(1),60));
        var quick=Box("*","46 *");
        Put(left,Pane(quick,book.Glass("Notifications","Grid#ControlCenterRegion")),0,2);
        Put(quick,Pad(Txt("快捷设置",16,Ink,true),20,6,0,0));
        var grid=Put(quick,Pad(new UniformGrid{Columns=3,Rows=2},11,2,11,12),0,1);
        foreach(var (icon,name,uri) in new[]{("\uE701","网络","network-status"),("\uE702","蓝牙","bluetooth"),("\uE767","声音","sound"),("\uE706","夜间模式","nightlight"),("\uE945","电源","powersleep"),("\uE7ED","辅助功能","easeofaccess-display")}){
            var c=Box("*","36 25");Put(c,Glyph(icon,20));var text=Put(c,Txt(name,12),0,1);text.TextAlignment=TextAlignment.Center;
            Put(grid,Pad(Btn(c,name,()=>Open("ms-settings:"+uri),0,67,Card),4,1,4,1));
        }
        var alerts=Box("*","56 * 46");
        Put(right,Pane(alerts,book.Glass("Notifications","Grid#NotificationCenterGrid")));
        var top=Put(alerts,Pad(Box("a * 66"),20,0,6,0));Put(top,Txt("通知",16,Ink,true));
        DragGrip(top,1);
        var messages=Put(alerts,new StackPanel(),0,1);
        void Info(string title,string sub,string icon){
            var row=Box("50 *");Put(row,Glyph(icon,18,Accent));
            var texts=Put(row,Pad(new StackPanel(),0,9,10,9),1);
            Put(texts,Txt(title,13.5,Ink,true));Put(texts,Pad(Txt(sub,12.5,Soft),0,4,0,0));
            Put(messages,Pad(Tile(row,Card,8),14,1,14,5));
        }
        Info("系统通知","按 Win + N 查看 Windows 消息。","\uE7E7");
        if(visited.Count>0)Info("本次打开的应用",visited[0].Name,"\uE8A7");
        Put(top,Btn(Txt("清除",12),"清除本页消息",()=>{messages.Children.Clear();Put(messages,Pad(Txt("没有新消息",13,Soft),20,14,0,0));},52,28,Card),2);
        Put(alerts,Pad(Btn(Label("\uE7E7","打开 Windows 通知中心"),"系统通知中心",()=>{Hide();openNotifications();},0,34),12,0,12,8),0,2);
        var cal=Box("*","72 46 31 * 48");Put(right,Pane(cal,book.Glass("Notifications","Grid#CalendarCenterGrid")),0,2);
        var line=Put(cal,Pad(Box("a *"),20,0,22,0));clock=Put(line,Txt(DateTime.Now.ToString("HH:mm"),30,Ink,true));
        var today=Put(line,Txt(DateTime.Today.ToString("M月d日 dddd",new System.Globalization.CultureInfo("zh-CN")),13,Soft),1);
        today.HorizontalAlignment=HorizontalAlignment.Right;
        var move=Put(cal,Pad(Box("* a a"),20,0,14,0),0,1);
        var caption=Put(move,Txt("",16,Ink,true));
        var dates=Put(cal,Pad(new UniformGrid{Rows=6,Columns=7},14,1,14,0),0,3);
        var week=Put(cal,Pad(new UniformGrid{Columns=7},14,0,14,0),0,2);
        foreach(char c in "一二三四五六日")Put(week,Txt(c.ToString(),12,Soft)).TextAlignment=TextAlignment.Center;
        var end=Put(cal,Pad(Box("* a"),22,0,16,0),0,4);
        var dateLabel=Put(end,Txt("",12.5,Soft));
        void Draw(){
            dates.Children.Clear();caption.Text=month.ToString("yyyy 年 M 月");dateLabel.Text=selected.ToString("yyyy 年 M 月 d 日");
            var start=month.AddDays(-(((int)month.DayOfWeek+6)%7));
            for(int n=0;n<42;n++){
                var day=start.AddDays(n);bool chosen=day==selected;
                var text=Txt(day.Day.ToString(),13.5,chosen?B(dark?"#FF10212B":"#FFFFFFFF"):day.Month==month.Month?Ink:Soft,chosen||day.Month==month.Month);
                text.TextAlignment=TextAlignment.Center;if(chosen)text.Effect=null;else if(day.Month!=month.Month)text.Opacity=.88;
                var dot=Tile(text,chosen?Accent:Clear,17,0,day==DateTime.Today?Accent:null);dot.Width=dot.Height=32;
                Put(dates,Btn(dot,day.ToShortDateString(),()=>{selected=day;month=new(day.Year,day.Month,1);Draw();},0,36));
            }
        }
        Put(move,Tool("\uE70E","上个月",()=>{month=month.AddMonths(-1);Draw();}),1);
        Put(move,Tool("\uE70D","下个月",()=>{month=month.AddMonths(1);Draw();}),2);
        Put(end,Btn(Txt("今天",13,Ink,true),"今天",()=>{selected=DateTime.Today;month=new(selected.Year,selected.Month,1);Draw();},58,31),1);
        Draw();RefreshMedia();return outer;
    }
}
