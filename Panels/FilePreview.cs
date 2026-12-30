using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    Action? closePreview;
    static readonly HashSet<string> TextPreview=new(".txt .md .srt .lrc .log .csv .json .ini .cs .py .js .xml .html".Split(' '),PathOrder);
    static BitmapSource DecodeStill(Stream stream){
        var metadata=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile,
            BitmapCacheOption.None).Frames[0];
        int w=metadata.PixelWidth,h=metadata.PixelHeight;
        stream.Position=0;
        var image=new BitmapImage();
        image.BeginInit();
        image.CacheOption=BitmapCacheOption.OnLoad;
        image.StreamSource=stream;
        image.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
        if(Math.Max(w,h)>2048){
            if(w>=h)image.DecodePixelWidth=2048;else image.DecodePixelHeight=2048;
        }
        image.EndInit();image.Freeze();
        return image;
    }
    static async Task<(BitmapSource image,int total)> ReadPreview(string path,int index,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(!Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)){
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            return(DecodeStill(stream),1);
        }
        var file=await StorageFile.GetFileFromPathAsync(path).AsTask(token);
        using var source=await file.OpenReadAsync().AsTask(token);
        var doc=await PdfDocument.LoadFromStreamAsync(source).AsTask(token);
        if(doc.PageCount==0||index>=doc.PageCount)throw new InvalidDataException();
        using var page=doc.GetPage((uint)index);
        using var rendered=new InMemoryRandomAccessStream();
        double ratio=1800/Math.Max(1,Math.Max(page.Size.Width,page.Size.Height));
        await page.RenderToStreamAsync(rendered,new PdfPageRenderOptions{
            DestinationWidth=(uint)Math.Max(1,page.Size.Width*ratio),
            DestinationHeight=(uint)Math.Max(1,page.Size.Height*ratio)
        }).AsTask(token);
        rendered.Seek(0);
        using var memory=rendered.AsStreamForRead();
        return(DecodeStill(memory),(int)doc.PageCount);
    }
    static string ReadSnippet(string file){
        using var reader=new StreamReader(file,detectEncodingFromByteOrderMarks:true);
        char[] buffer=new char[32768];
        int n=reader.ReadBlock(buffer,0,buffer.Length);
        return new string(buffer,0,n)+(n==buffer.Length?"\n… 仅预览前 32K 字符":"");
    }
    static bool CanPreview(string path){
        string ext=Path.GetExtension(path);
        return OfficeParts.Contains(ext)||TextPreview.Contains(ext)||MovieTypes.Contains(ext)||PhotoTypes.Contains(ext)
            ||ext.Equals(".pdf",StringComparison.OrdinalIgnoreCase)||ext.Equals(".zip",StringComparison.OrdinalIgnoreCase);
    }
    static string ArchiveListing(string file,CancellationToken token){
        using var zip=System.IO.Compression.ZipFile.OpenRead(file);
        var lines=new System.Text.StringBuilder();
        foreach(var entry in zip.Entries.Take(300)){
            token.ThrowIfCancellationRequested();
            var name=entry.FullName.Replace('\r',' ').Replace('\n',' ');
            lines.AppendLine($"{SizeText(entry.Length)}    {(name.Length>180?name[..180]+"…":name)}");
        }
        return $"共 {zip.Entries.Count} 项 · 仅列目录，不解压\n\n"+lines+(zip.Entries.Count>300?"\n仅显示前 300 项":"");
    }
    void ShowFilePreview(Grid shell,Grid files,ListBox list){
        if(list.SelectedItem is not Item {Folder:false} row){Note("选择图片、视频、PDF 或文本后按空格");return;}
        string file=row.Path,ext=Path.GetExtension(row.Path);
        bool video=MovieTypes.Contains(ext),pdf=ext.Equals(".pdf",StringComparison.OrdinalIgnoreCase);
        bool archive=ext.Equals(".zip",StringComparison.OrdinalIgnoreCase);
        bool document=OfficeParts.Contains(ext);
        bool text=TextPreview.Contains(ext)||archive||document;
        if(!pdf&&!video&&!text&&!PhotoTypes.Contains(ext)){Note("暂不支持该格式的快速预览");return;}
        closePreview?.Invoke();
        var layer=Put(shell,Pad(Box("*","50 * 50"),16,6,16,6));
        files.Visibility=Visibility.Hidden;
        var top=Put(layer,Box("42 * 116 42"));
        var stageView=Put(layer,Box(),0,1);
        var footer=Put(layer,Box("* a *"),0,2);
        var status=Put(footer,Txt("正在载入…",13,Soft));
        var commands=Put(footer,Row(),1);
        var help=Put(footer,Txt("↑↓ 换文件 · Esc 返回",13,Soft),2);help.HorizontalAlignment=HorizontalAlignment.Right;
        var life=new CancellationTokenSource();
        var token=life.Token;
        MediaElement? player=null;
        DispatcherTimer? ticker=null;
        bool closed=false,reading=false;
        int pageIndex=0,count=0;
        void End(){
            if(closed)return;
            closed=true;life.Cancel();life.Dispose();
            ticker?.Stop();
            if(player!=null){player.Close();player.Source=null;}
            stageView.Children.Clear();shell.Children.Remove(layer);
            closePreview=null;filePreviewKey=null;files.Visibility=Visibility.Visible;
            if(IsVisible&&!dead)list.Focus();
        }
        closePreview=End;
        var back=Put(top,Tool("\uE72B","返回文件列表",End));
        Put(top,Pad(Txt(row.Name,15,Ink,true),6,0,12,0),1);
        Put(top,Btn(Label("\uE8A7","打开原件"),"打开原件",()=>{End();Open(file);},112,34),2);
        Put(top,Tool("\uE711","关闭预览",End),3);
        void Problem(){
            if(closed)return;
            ticker?.Stop();stageView.Children.Clear();
            var hint=Put(stageView,Txt("没有可用预览，请检查文件、密码或系统解码器。",15,Soft));
            hint.HorizontalAlignment=HorizontalAlignment.Center;status.Text=row.Size;
            commands.Children.Clear();
        }
        async void ShowPage(int next){
            if(closed||reading||next<0||(count>0&&next>=count))return;
            reading=true;
            try{
                if(text){
                    var value=await Task.Run(()=>document?ReadDocument(file,token):archive?ArchiveListing(file,token):ReadSnippet(file),token);
                    if(closed)return;
                    var block=Txt(value,15);block.TextWrapping=TextWrapping.Wrap;block.TextTrimming=TextTrimming.None;
                    Put(stageView,Scroll(Pad(block,20,8,20,8)));status.Text=(document?"正文摘录 · 非原排版":archive?"ZIP 目录":"纯文本")+"   ·   "+row.Size;
                    return;
                }
                var result=await Task.Run(()=>ReadPreview(file,next,token),token);
                if(closed)return;
                pageIndex=next;count=result.total;
                stageView.Children.Clear();
                var image=Put(stageView,new Image{Source=result.image,Stretch=Stretch.Uniform});
                RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
                status.Text=pdf?$"第 {pageIndex+1} / {count} 页  ·  ← → 翻页":row.Size;
            }catch(OperationCanceledException){}catch{Problem();}
            finally{reading=false;}
        }
        if(pdf){
            Put(commands,Tool("\uE76B","上一页",()=>ShowPage(pageIndex-1),60));
            Put(commands,Tool("\uE76C","下一页",()=>ShowPage(pageIndex+1),60));
        }
        filePreviewKey=e=>{
            if(e.Key is Key.Escape or Key.Space){if(!e.IsRepeat)End();return true;}
            if(e.Key is Key.Up or Key.Down && Keyboard.Modifiers==ModifierKeys.None){
                if(e.IsRepeat)return true;
                int step=e.Key==Key.Up?-1:1;
                for(int i=list.SelectedIndex+step;i>=0&&i<list.Items.Count;i+=step){
                    if(list.Items[i] is not Item {Folder:false} candidate||!CanPreview(candidate.Path))continue;
                    End();list.SelectedIndex=i;list.ScrollIntoView(candidate);ShowFilePreview(shell,files,list);break;
                }
                return true;
            }
            if(pdf&&e.Key is Key.Left or Key.Right or Key.PageUp or Key.PageDown){
                ShowPage(pageIndex+(e.Key is Key.Left or Key.PageUp?-1:1));return true;
            }
            return e.Key is Key.F5 or Key.F6 || Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        };
        back.Focus();FileReveal(layer);
        if(!video){ShowPage(0);return;}
        var media=player=Put(stageView,new MediaElement{LoadedBehavior=MediaState.Manual,UnloadedBehavior=MediaState.Close,
            IsMuted=true,Stretch=Stretch.Uniform,ScrubbingEnabled=true});
        var play=Txt("暂停",13,Ink,true);
        var mute=Txt("开启声音",13,Ink,true);
        bool playing=true;
        Put(commands,Btn(play,"播放 / 暂停",()=>{
            if(playing){media.Pause();play.Text="播放";}
            else{media.Play();play.Text="暂停";}
            playing=!playing;
        },62,32));
        var track=Put(commands,new Grid{Width=252,Height=32,Background=hit,Cursor=Cursors.Hand,Margin=new(8,0,16,0)});
        Put(track,new Border{Height=4,Background=Line,CornerRadius=new(2)});
        var fill=Put(track,new Border{Height=4,Background=Accent,CornerRadius=new(2),Width=0,HorizontalAlignment=HorizontalAlignment.Left});
        track.MouseLeftButtonDown+=(_,e)=>{
            if(media.NaturalDuration.HasTimeSpan)
                media.Position=media.NaturalDuration.TimeSpan*Math.Clamp(e.GetPosition(track).X/track.Width,0,1);
        };
        Put(commands,Btn(mute,"切换静音",()=>{media.IsMuted=!media.IsMuted;mute.Text=media.IsMuted?"开启声音":"静音";},82,32));
        ticker=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(300)};
        ticker.Tick+=(_,_)=>{
            if(closed||!media.NaturalDuration.HasTimeSpan)return;
            var duration=media.NaturalDuration.TimeSpan;
            fill.Width=track.Width*Math.Clamp(media.Position.TotalSeconds/Math.Max(.01,duration.TotalSeconds),0,1);
            status.Text=media.Position.ToString(@"hh\:mm\:ss")+"  /  "+duration.ToString(@"hh\:mm\:ss");
        };
        media.MediaOpened+=(_,_)=>{if(!closed){status.Text=row.Size;ticker.Start();}};
        media.MediaEnded+=(_,_)=>{if(!closed){media.Stop();playing=false;play.Text="播放";}};
        media.MediaFailed+=(_,_)=>Problem();
        try{media.Source=new Uri(file,UriKind.Absolute);media.Play();}catch{Problem();}
    }
}
