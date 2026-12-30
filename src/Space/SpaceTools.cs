using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Text.RegularExpressions;
using static TideDock.Native.Win32;

namespace TideDock.Space;

internal sealed record SpaceClip(string Source,string Text,string[] Files,BitmapSource? Picture){
    public bool Pinned;
    public string Title=>Picture!=null?$"图片 {Picture.PixelWidth} × {Picture.PixelHeight}":Files.Length!=0?
        $"{Files.Length} 个文件 · {Path.GetFileName(Files[0])}":Text[..Math.Min(Text.Length,55)].ReplaceLineEndings(" ");
    public void Copy(){
        if(Picture!=null)Clipboard.SetImage(Picture);
        else if(Files.Length>0){var paths=new System.Collections.Specialized.StringCollection();paths.AddRange(Files);Clipboard.SetFileDropList(paths);}
        else Clipboard.SetText(Text);
    }
}
internal sealed partial class SpaceHost {
    [DllImport("user32")]static extern bool RegisterHotKey(nint h,int id,uint modifiers,int vk);
    [DllImport("user32")]static extern bool UnregisterHotKey(nint h,int id);
    [DllImport("user32")]static extern bool AddClipboardFormatListener(nint h);
    [DllImport("user32")]static extern bool RemoveClipboardFormatListener(nint h);
    [DllImport("user32")]static extern nint GetClipboardOwner();
    [DllImport("user32")]static extern uint GetClipboardSequenceNumber();
    HwndSource? sink;
    int binding;
    bool capture;
    internal readonly List<SpaceClip> Clips=[];
    internal static readonly string[] Shortcuts=["关闭","Ctrl + Alt + D","Ctrl + Alt + G","Ctrl + Alt + J","Ctrl + Alt + F9"];
    internal void ToggleSpace(){
        if(closed||!loaded)return;
        if(Model.Live||Model.Ring)Live(false);
        else if(!Model.PreferRing&&!Model.Groups.Any(g=>g.Scenes.Contains(Model.Mode)))Open();
        else Live(true);
    }
    void EnableTools(){
        if(store.Blocked||store.Recovered)return;
        Gesture();WatchNew();
        if(!Hotkey(Model.SpaceKey))Tell("收纳快捷键已占用，未注册");
        if(Model.Clips&&!Record(true))Tell("剪贴板监听未启用");
    }
    internal void Gesture()=>App.SpaceDock?.SpaceGesture(Model.DoubleSpace?ToggleSpace:null);
    nint Sink(){
        if(sink==null){
            sink=new HwndSource(new HwndSourceParameters("TideSpace.Events",0,0){ParentWindow=(nint)(-3),WindowStyle=0});
            sink.AddHook(Input);
        }
        return sink.Handle;
    }
    nint Input(nint h,int msg,nint w,nint l,ref bool handled){
        if(!closed&&msg==0x312&&w==binding&&binding!=0){
            handled=true;sink?.Dispatcher.InvokeAsync(ToggleSpace);
        }
        if(!closed&&msg==0x31d&&capture)ReadClipboard(GetClipboardSequenceNumber());
        return 0;
    }
    internal bool Hotkey(string value){
        int at=Array.IndexOf(Shortcuts,value);
        if(at<0)return false;
        if(at==0&&binding==0&&Model.SpaceKey==value)return true;
        if(at>0&&binding==4500+at)return true;
        if(at>0&&!RegisterHotKey(Sink(),4500+at,0x4003,new[]{0,68,71,74,120}[at]))return false;
        if(binding!=0)UnregisterHotKey(Sink(),binding);
        binding=at==0?0:4500+at;Model.SpaceKey=value;Save();return true;
    }
    internal bool Record(bool on){
        if(!on){
            if(capture&&sink!=null)RemoveClipboardFormatListener(sink.Handle);
            capture=false;Clips.Clear();return true;
        }
        return capture=capture||AddClipboardFormatListener(Sink());
    }
    internal static bool Sensitive(string value)=>value.Length is 0 or >16000||
        Regex.IsMatch(value,@"(?i)(password|passwd|验证码|口令|密码|private key|authorization:|bearer |token[=:]|sk-[\w-]{16}|^\s*\d{4,10}\s*$|\b(?:\d[ -]?){13,19}\b)");
    async void ReadClipboard(uint sequence){
        try{
            await Task.Delay(120);
            if(!capture||closed||sequence!=GetClipboardSequenceNumber())return;
            var owner=GetClipboardOwner();
            if(owner==0||GetWindowThreadProcessId(owner,out uint pid)==0||pid==Environment.ProcessId)return;
            using var proc=Process.GetProcessById((int)pid);
            string source=proc.ProcessName;
            if(Regex.IsMatch(source,"(?i)(keepass|1password|bitwarden|lastpass|tidedock|credential|vault)")||
               Model.ClipExcept.Split([',','，',';',' '],StringSplitOptions.RemoveEmptyEntries)
                .Any(x=>Path.GetFileNameWithoutExtension(x).Equals(source,StringComparison.OrdinalIgnoreCase)))return;
            if(Clipboard.GetDataObject() is not {} data)return;
            var formats=data.GetFormats(false);
            if(formats.Any(x=>x is "ExcludeClipboardContentFromMonitorProcessing" or "Clipboard Viewer Ignore" or
                "CanIncludeInClipboardHistory" or "CanUploadToCloudClipboard" or "application/x-kde-passwordManagerHint"))return;
            SpaceClip? entry=null;
            if(data.GetDataPresent(DataFormats.FileDrop,false)&&data.GetData(DataFormats.FileDrop,false) is string[] paths){
                var safe=paths.Take(32).Where(SpaceIntake.Local).ToArray();
                if(safe.Length!=0)entry=new(source,"",safe,null);
            }else if(data.GetDataPresent(DataFormats.UnicodeText,false)&&data.GetData(DataFormats.UnicodeText,false) is string text){
                if(!Sensitive(text))entry=new(source,text,[],null);
            }else if(data.GetDataPresent(DataFormats.Bitmap)&&Clipboard.GetImage() is {} pic&&
                     (long)pic.PixelWidth*pic.PixelHeight<=1500000){
                var copy=BitmapFrame.Create(pic);copy.Freeze();entry=new(source,"",[],copy);
            }
            if(entry==null||!capture||sequence!=GetClipboardSequenceNumber())return;
            if(entry.Picture==null){
                var prior=Clips.FirstOrDefault(x=>x.Picture==null&&x.Text==entry.Text&&x.Files.SequenceEqual(entry.Files));
                if(prior!=null){Clips.Remove(prior);entry=prior;}
            }
            Clips.Insert(0,entry);
            while(Clips.Count>30||Clips.Count(x=>x.Picture!=null)>3){
                bool images=Clips.Count(x=>x.Picture!=null)>3;
                var last=Clips.LastOrDefault(x=>!x.Pinned&&(!images||x.Picture!=null));
                if(last==null)break;Clips.Remove(last);
            }
        }catch{/* Clipboard owners may exit or keep the clipboard locked. */}
    }
    void DisableTools(){
        StopWatch();Record(false);
        if(binding!=0&&sink!=null)UnregisterHotKey(sink.Handle,binding);
        sink?.Dispose();sink=null;binding=0;
        if(loaded&&Model.DoubleSpace)App.SpaceDock?.SpaceGesture(null);
    }
}
