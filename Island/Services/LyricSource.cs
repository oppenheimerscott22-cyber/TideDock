using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using AI_Island.Native;

namespace AI_Island.Services;

// Local, timestamped text only. Neither the track identity nor any pixels leave this PC.
internal sealed class LyricSheet {
    internal readonly record struct Row(int At,string Text,string Translation);
    readonly Row[] rows;
    LyricSheet(Row[] lines)=>rows=lines;
    static readonly Regex Stamp=new(@"\[(?:(\d{1,2}):)?(\d{1,3}):([0-5]\d)(?:[.:](\d{1,3}))?\]",RegexOptions.CultureInvariant);
    static readonly Regex WordTime=new(@"<\d{1,3}:\d{2}(?:[.:]\d{1,3})?>");
    internal static LyricSheet? Parse(string text){
        if(text.Length>1048576)return null;
        var offset=Regex.Match(text,@"(?i)\[offset:\s*([+-]?\d{1,6})\s*\]");
        int.TryParse(offset.Groups[1].Value,out var shift);
        var cues=new List<(int time,string text)>();
        using var reader=new StringReader(text);
        while(reader.ReadLine() is {} line){
            if(line.Length>4096)continue;
            var stamps=Stamp.Matches(line);
            if(stamps.Count==0 || stamps.Count>64)continue;
            var part=WordTime.Replace(Stamp.Replace(line,""),"").Trim();
            if(part.Length>240)part=part[..240];
            foreach(Match stamp in stamps){
                int.TryParse(stamp.Groups[1].Value,out var hr);
                int ms=((hr*60+int.Parse(stamp.Groups[2].Value))*60+int.Parse(stamp.Groups[3].Value))*1000
                    +int.Parse(stamp.Groups[4].Value.PadRight(3,'0'));
                cues.Add((Math.Max(0,ms-shift),part));
                if(cues.Count>16000)return null;
            }
        }
        if(!cues.Exists(x=>x.text!=""))return null;
        return new(cues.GroupBy(x=>x.time).OrderBy(g=>g.Key).Select(g=>{
            var pair=g.Select(x=>x.text).Where(t=>t!="").Distinct().Take(2).ToArray();
            return new Row(g.Key,pair.ElementAtOrDefault(0)??"",pair.ElementAtOrDefault(1)??"");
        }).ToArray());
    }
    internal (string Main,string Next) At(int ms){
        int l=0,r=rows.Length;
        while(l<r){int i=(l+r)/2;if(rows[i].At<=ms)l=i+1;else r=i;}
        var row=l>0?rows[l-1]:new Row(0,"","");
        var below=row.Translation;
        if(below=="" && l<rows.Length)below=rows[l].Text;
        return (row.Text,below);
    }
    static string Safe(string name){
        var invalid=Path.GetInvalidFileNameChars();
        return new string(name.Take(140).Where(c=>!invalid.Contains(c)).ToArray()).Trim(' ','.');
    }
    static string Link(MediaCard song){
        string id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(song.Artist+"\n"+song.Title)));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AI-Island","LyricLinks",id+".path");
    }
    internal static LyricSheet? Load(string path){
        try{
            if(!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") ||
               !string.Equals(Path.GetExtension(path),".lrc",StringComparison.OrdinalIgnoreCase))return null;
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
            if(file.Length is 0 or >1048576)return null;
            byte[] data=new byte[(int)file.Length];
            file.ReadExactly(data);
            using var stream=new MemoryStream(data);
            using var reader=new StreamReader(stream,new UTF8Encoding(false,true),true);
            try{return Parse(reader.ReadToEnd());}
            catch(DecoderFallbackException){
                var gb=CodePagesEncodingProvider.Instance.GetEncoding(54936);
                return gb==null?null:Parse(gb.GetString(data));
            }
        }catch(Exception){return null;}
    }
    internal static LyricSheet? Associate(MediaCard song,string path){
        var sheet=Load(path);
        if(sheet==null)return null;
        try{
            string link=Link(song);
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            File.WriteAllText(link,path);
        }catch(IOException){}catch(UnauthorizedAccessException){}
        return sheet;
    }
    internal static LyricSheet? Find(MediaCard song){
        try{
            var link=new FileInfo(Link(song));
            if(link.Exists && link.Length<=8192 && Load(File.ReadAllText(link.FullName)) is {} selected)return selected;
            string folder=Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            string title=Safe(song.Title),artist=Safe(song.Artist);
            if(folder=="" || title=="")return null;
            foreach(string sub in new[]{"Lyrics","歌词","QQMusic","CloudMusic",""})
                foreach(string file in new[]{artist+" - "+title,title+" - "+artist,title}){
                    string path=Path.Combine(folder,sub,file+".lrc");
                    if(File.Exists(path) && Load(path) is {} match)return match;
                }
        }catch(Exception){}
        return null;
    }
}

// Only read an enabled, dedicated lyrics strip belonging to the selected player.
// Do not look at the player's main UI, other applications, screen or private caches.
internal static class PlayerWords {
    internal readonly record struct Pair(string Main,string Next,string Player,nint Handle=0,uint Pid=0){
        internal LyricInk? Ink {get;init;}
        internal bool Ready=>Ink!=null || !string.IsNullOrEmpty(Main);
    }
    internal static string Player(string source){
        string id=source.ToLowerInvariant();
        if(id.Contains("qqmusic"))return "QQMusic";
        if(id.Contains("cloudmusic") || id.Contains("neteasemusic"))return "cloudmusic";
        if(id.Contains("kugou"))return "KuGou";
        if(id.Contains("kuwo") || id.Contains("kwmusic"))return "KwMusic";
        return "";
    }
    internal static bool Strip(string cls,string title,int width,int height)=>LyricStrip.Signature(cls,title,width,height);
    static bool Match(nint h,uint id)=>LyricStrip.Match(h,id);
    // A minimized *player* and its desktop strip are two different HWNDs.
    // Check the former only for ownership and state; never restore it, use
    // it as a lyric source, or give its handle to the parking code.
    internal static bool MinimizedPlayer(nint strip,uint pid,string player){
        if(strip==0 || pid==0 || player=="" || !Match(strip,pid))return false;
        bool minimized=false;
        Win32.EnumWindows((h,_)=>{
            if(h==strip || Win32.GetWindowThreadProcessId(h,out var id)==0 || id!=pid ||
               !Win32.IsIconic(h) || (Win32.GetWindowLongPtrW(h,-20)&0x80)!=0 ||
               !TideMusic.HeartWindow.Known(h,pid,player))return true;
            minimized=true;
            return false;
        },0);
        return minimized;
    }
    // An independently minimized lyric strip can still expose accessible
    // lines. Its iconic rectangle is not its content. Require a dedicated
    // lyric class and the saved normal dimensions, never just a caption.
    internal static bool IconicStrip(nint h,uint id){
        if(h==0 || !Win32.IsIconic(h) || !Win32.IsWindowVisible(h) ||
           Win32.GetWindowThreadProcessId(h,out var owner)==0 || owner!=id)return false;
        var cls=new StringBuilder(140);
        var pos=new Win32.WINDOWPLACEMENT{length=System.Runtime.InteropServices.Marshal.SizeOf<Win32.WINDOWPLACEMENT>()};
        if(Win32.GetClassNameW(h,cls,cls.Capacity)==0 || !Win32.GetWindowPlacement(h,ref pos))return false;
        var r=pos.rcNormalPosition;
        return Strip(cls.ToString(),"",r.Right-r.Left,r.Bottom-r.Top);
    }
    static Pair Clean(IEnumerable<string> values,string player){
        var text=values.Select(x=>x.Trim()).Where(x=>x.Length is >0 and <180 &&
            x is not ("桌面歌词" or "歌词" or "QQ音乐" or "网易云音乐" or "锁定" or "解锁" or "上一首" or "下一首" or "关闭" or "设置" or "播放" or "暂停")
            && x.Any(char.IsLetterOrDigit)).Distinct().Take(2).ToArray();
        return new(text.ElementAtOrDefault(0)??"",text.ElementAtOrDefault(1)??"",player);
    }
    static Pair active;
    static byte[]? scratch;
    static long retryText;
    static nint lastTextWindow;
    // Only released by the conductor after the outstanding capture has returned.
    internal static void ReleaseFrames(){
        scratch=null;active=default;lastTextWindow=0;retryText=0;
        LyricInk.ReleaseFrames();
    }
    internal static Task<Pair> Read(string player,CancellationToken token)=>Scan(player,token,false);
    internal static Task<Pair> Scan(string player,CancellationToken token,bool allowStripOnly)
        =>Task.FromResult(Sample(player,token,allowStripOnly));
    internal static Pair Sample(string player,CancellationToken token,bool allowStripOnly)=>
        SampleCore(player,token,allowStripOnly,false);
    internal static Pair SampleMinimized(string player,CancellationToken token)=>
        SampleCore(player,token,false,true);
    static Pair SampleCore(string player,CancellationToken token,bool allowStripOnly,bool minimizedOnly){
        // The dispatcher admits one reader. Reuse the leased HWND and the GDI
        // work buffer; never retain the original colour pixels between reads.
        var previous=active;
        bool same=previous.Handle!=0 && (player=="" || previous.Player==player) &&
            TideLyrics.LyricLease.Ours(previous.Handle) && Match(previous.Handle,previous.Pid);
        Pair strip=new("","","");
        var names=same?new[]{previous.Player}:player==""?new[]{"QQMusic","cloudmusic","KuGou","KwMusic"}:new[]{player};
        foreach(string exe in names){
            token.ThrowIfCancellationRequested();
            nint found=previous.Handle;uint owner=previous.Pid;
            if(!same){
                var ids=new HashSet<uint>();
                foreach(var p in Process.GetProcessesByName(exe)){using(p)ids.Add((uint)p.Id);}
                if(ids.Count==0)continue;
                found=0;owner=0;
                Win32.EnumWindows((w,_)=>{
                    Win32.GetWindowThreadProcessId(w,out uint id);
                    if(!ids.Contains(id) || !(Match(w,id) || IconicStrip(w,id)))return true;
                    if(minimizedOnly && !Win32.IsIconic(w) && !MinimizedPlayer(w,id,exe))return true;
                    found=w;owner=id;return false;
                },0);
            }
            if(found==0)continue;
            bool iconic=IconicStrip(found,owner);
            if(same && minimizedOnly && !iconic && !MinimizedPlayer(found,owner,exe))continue;
            active=strip=new("","",exe,found,owner);
            if(allowStripOnly && player!="")return active;
            token.ThrowIfCancellationRequested();
            if(lastTextWindow!=found || Environment.TickCount64>=retryText)try{
                lastTextWindow=found;
                var root=AutomationElement.FromHandle(found);
                var lines=root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text));
                var pair=Clean(lines.Cast<AutomationElement>().Take(10).Where(t=>same || iconic || !t.Current.IsOffscreen)
                    .OrderBy(t=>t.Current.BoundingRectangle.Top).Select(t=>t.Current.Name),exe);
                if(pair.Main!="" && (Match(found,owner) || IconicStrip(found,owner))){
                    retryText=0;return pair with{Handle=found,Pid=owner};
                }
                retryText=Environment.TickCount64+30000;
            }catch(Exception){retryText=Environment.TickCount64+30000;}
            token.ThrowIfCancellationRequested();
            if(iconic || !Match(found,owner))continue;
            var pixels=WindowCapture.LyricFrame(found,scratch);
            if(pixels is not {} cap)continue;
            scratch=cap.data;
            try{
                token.ThrowIfCancellationRequested();
                if(!Match(found,owner))continue;
                if(LyricInk.Extract(cap.data,cap.w,cap.h,found) is {} ink)return strip with{Ink=ink};
            }finally{Array.Clear(cap.data);}
        }
        return strip;
    }
}
