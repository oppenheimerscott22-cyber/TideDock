// Visible local consent UI for exactly one app window. No listener, no disk
// images, global capture, global input, clipboard or desktop fallback.
using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using System.Runtime.InteropServices;

sealed partial class TideWindow : Form {
    [DllImport("user32")] static extern bool SetProcessDPIAware();
    [DllImport("user32")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] static extern bool GetClientRect(IntPtr h,out Rectangle r);
    [DllImport("user32")] static extern bool PrintWindow(IntPtr h,IntPtr dc,uint flags);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32")] static extern bool ShowWindowAsync(IntPtr h,int mode);
    [DllImport("user32")] static extern bool ClientToScreen(IntPtr h,ref Point p);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern bool PostMessage(IntPtr h,uint code,IntPtr word,IntPtr value);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder s,int max);
    [DllImport("user32")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32")] static extern bool SetWindowDisplayAffinity(IntPtr h,uint flag);
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr h,uint flag);
    [DllImport("user32")] static extern IntPtr WindowFromPoint(Point p);
    static readonly StreamWriter output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true};
    static readonly StreamReader input=new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false));
    readonly ComboBox picker=new ComboBox();
    readonly Button allow=new TideButton(),stop=new TideButton(),refresh=new TideButton();
    readonly Label description=new Label();
    readonly string label,product,path;
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer();
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly int sessionId=Process.GetCurrentProcess().SessionId;
    int deadline=180000,lastInput,missing;
    volatile bool approved;
    volatile bool closed;
    sealed class Entry {
        public int Pid; public long Birth; public IntPtr Handle; public string Title;
        public override string ToString(){return Title;}
    }
    Entry chosen;
    Rectangle size;
    long lastShot;
    byte[] previous;
    bool Match(Process p){
        if(p.SessionId!=sessionId||p.HasExited)return false;
        string image=p.MainModule.FileName;
        if(product=="Antigravity")return String.Equals(image,path,StringComparison.OrdinalIgnoreCase);
        var version=Directory.GetParent(image);Version number;
        return String.Equals(Path.GetFileName(image),product+"-app.exe",StringComparison.OrdinalIgnoreCase)
            &&version!=null&&Version.TryParse(version.Name,out number)&&version.Parent!=null&&version.Parent.Parent!=null
            &&String.Equals(version.Parent.Name,"versions",StringComparison.OrdinalIgnoreCase)
            &&String.Equals(version.Parent.Parent.FullName,Path.GetDirectoryName(path),StringComparison.OrdinalIgnoreCase);
    }
    bool Same(){
        int pid;
        if(closed||chosen==null||!IsWindowVisible(chosen.Handle)||GetWindowThreadProcessId(chosen.Handle,out pid)==0||pid!=chosen.Pid)return false;
        try{using(var p=Process.GetProcessById(pid))return p.StartTime.Ticks==chosen.Birth&&Match(p)&&p.MainWindowHandle==chosen.Handle;}
        catch{return false;}
    }
    bool Active(){return Same()&&!IsIconic(chosen.Handle)&&GetForegroundWindow()==chosen.Handle&&(!persistent||grant.Allows(imagePath));}
    void Scan(){
        picker.Items.Clear();
        foreach(var p in Process.GetProcessesByName(product=="Antigravity"?product:product+"-app")){
            using(p)try{
                var h=p.MainWindowHandle;Rectangle rect;
                if(h==IntPtr.Zero||!Match(p)||!IsWindowVisible(h)||!GetClientRect(h,out rect)||rect.Width<320||rect.Height<200)continue;
                var cls=new StringBuilder(128);GetClassName(h,cls,128);
                if(!cls.ToString().StartsWith("Chrome_WidgetWin_",StringComparison.Ordinal))continue;
                picker.Items.Add(new Entry{Pid=p.Id,Birth=p.StartTime.Ticks,Handle=h,Title=p.MainWindowTitle});
            }catch{}
        }
        if(picker.Items.Count==1)picker.SelectedIndex=0;
        if(picker.Items.Count==1&&!approved){
            var area=Screen.FromHandle(((Entry)picker.Items[0]).Handle).WorkingArea;
            Location=new Point(area.Left+Math.Max(0,(area.Width-Width)/2),area.Top+Math.Max(0,(area.Height-Height)/2));
        }
        allow.Enabled=remember.Enabled=picker.SelectedIndex>=0;
        remember.Visible=grant.Mode==1;
        TideMaterial.Layout(allow,215,162,grant.Mode==1?126:287,44);
        if(!approved&&picker.Items.Count==1&&grant.Mode!=0)AcceptWindow(false,true);
        if(approved)return;
        description.Text=(picker.Items.Count==0?"请先从托盘打开 "+label+" 主窗口。":"已配对手机申请操作 "+label+"。")+
            "\r\n仅共享所选窗口的文字、控件和画面，可点击、输入及发送。切走暂停。最长 15 分钟。"+
            (remember.Visible?"记住后该手机可直接连接此应用。":"请核对窗口。");
    }
    TideWindow(string id,string file){
        path=Path.GetFullPath(file);channel=id;
        grant=new WindowTrust(id,Environment.GetEnvironmentVariable("TIDE_WINDOW_BINDING"),null);
        Environment.SetEnvironmentVariable("TIDE_WINDOW_BINDING",null);
        product=id=="agy"?"Antigravity":id=="buddycn"?"WorkBuddy":"WorkBuddyAI";
        label=id=="agy"?"反重力":id=="buddycn"?"WorkBuddy 国内版":"WorkBuddy 国际版";
        if(!String.Equals(Path.GetFileName(path),product+".exe",StringComparison.OrdinalIgnoreCase)||path.StartsWith(@"\\")||!File.Exists(path))
            throw new ArgumentException();
        Font=new Font("Microsoft YaHei UI",10);Text="潮汐互联 · "+label;
        FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=MinimizeBox=false;StartPosition=FormStartPosition.CenterScreen;
        TopMost=true;AutoScaleMode=AutoScaleMode.None;
        ClientSize=new Size(520,226);description.SetBounds(18,12,484,96);picker.SetBounds(18,110,484,32);
        picker.DropDownStyle=ComboBoxStyle.DropDownList;
        picker.SelectedIndexChanged+=delegate{allow.Enabled=picker.SelectedIndex>=0;};
        allow.Text="仅此一次";stop.Text="拒绝";refresh.Text="刷新";remember.Text="允许并记住";
        allow.SetBounds(215,162,126,44);refresh.SetBounds(18,162,89,44);stop.SetBounds(115,162,92,44);remember.SetBounds(351,162,151,44);
        Controls.AddRange(new Control[]{description,picker,allow,refresh,stop,remember});CancelButton=stop;
        picker.SelectedIndexChanged+=delegate{remember.Enabled=picker.SelectedIndex>=0;};
        refresh.Click+=delegate{Scan();};stop.Click+=delegate{Close();};
        allow.Click+=delegate{AcceptWindow(false,false);};
        remember.Click+=delegate{AcceptWindow(true,false);};
        TideMaterial.Attach(this);
        Shown+=delegate{Activate();stop.Focus();};
        FormClosing+=delegate{closed=true;};
        FormClosed+=delegate{
            timer.Stop();sharing.Visible=false;sharing.Dispose();
            if(presence!=null)presence.Dispose();
            Application.ExitThread();
        };
        timer.Interval=500;
        timer.Tick+=delegate{
            if(clock.ElapsedMilliseconds>deadline||approved&&!Same()){Close();return;}
            if(!approved&&picker.Items.Count==0&&++missing%3==0)Scan();
            if(approved&&persistent&&!grant.Allows(imagePath)){Close();return;}
            if(approved){
                string status="潮汐互联 · "+label+(Active()?" · 共享中":" · 已暂停");
                if(sharing.Text!=status)sharing.Text=status;
            }
        };
        timer.Start();
        Microsoft.Win32.SystemEvents.SessionSwitch+=delegate(object sender,Microsoft.Win32.SessionSwitchEventArgs e){
            if(e.Reason==Microsoft.Win32.SessionSwitchReason.SessionLock||e.Reason==Microsoft.Win32.SessionSwitchReason.SessionLogoff||
               e.Reason==Microsoft.Win32.SessionSwitchReason.RemoteDisconnect||e.Reason==Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect){
                closed=true;try{BeginInvoke((Action)Close);}catch{}
            }
        };
    }
    static bool Solid(Bitmap b){
        int v=b.GetPixel(0,0).ToArgb();
        for(int y=3;y<b.Height;y+=31)for(int x=3;x<b.Width;x+=31)if(b.GetPixel(x,y).ToArgb()!=v)return false;
        return true;
    }
    string Frame(){
        if(!Active()){previous=null;lastInput=0;return "inactive";}
        var hwnd=chosen.Handle;Rectangle r;
        if(!GetClientRect(hwnd,out r)||r.Width<300||r.Height<180||r.Width>8192||r.Height>5120||r.Width*r.Height>18000000)
            return "paused";
        var prior=previous;previous=null;
        using(var src=new Bitmap(r.Width,r.Height,PixelFormat.Format24bppRgb)){
            using(var g=Graphics.FromImage(src)){
                IntPtr dc=g.GetHdc();try{if(!PrintWindow(hwnd,dc,3))return "blank";}finally{g.ReleaseHdc(dc);}
            }
            if(!Active())return "inactive";
            double scale=Math.Min(1,Math.Min(1740.0/r.Width,1600.0/r.Height));
            using(var b=new Bitmap((int)(r.Width*scale),(int)(r.Height*scale),PixelFormat.Format24bppRgb)){
                using(var g=Graphics.FromImage(b)){
                    g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                    g.DrawImage(src,0,0,b.Width,b.Height);
                }
                if(Solid(b))return "blank";
                using(var ms=new MemoryStream()){
                    b.Save(ms,ImageFormat.Jpeg);
                    if(ms.Length>1760000||!Active())return "paused";
                    previous=ms.ToArray();lastShot=clock.ElapsedMilliseconds;
                    bool same=r==size&&prior!=null&&previous.SequenceEqual(prior);size=r;
                    return same?"same":"jpg:"+Convert.ToBase64String(previous);
                }
            }
        }
    }
    static IntPtr Pack(Point p){return new IntPtr((p.X&65535)|((p.Y&65535)<<16));}
    bool Deliver(uint code,int w,IntPtr param){
        return !closed&&GetForegroundWindow()==chosen.Handle&&PostMessage(chosen.Handle,code,new IntPtr(w),param);
    }
    string Input(string line,bool panelAction=false){
        if(!Active())return "inactive";
        Rectangle r;
        if((!panelAction&&previous==null)||clock.ElapsedMilliseconds-lastShot>5500||!GetClientRect(chosen.Handle,out r)||r!=size)return "stale";
        previous=null;
        string[] parts=line.Split(' ');bool ok=false;
        if(parts.Length==3&&(parts[0]=="tap"||parts[0]=="up"||parts[0]=="down")){
            int u=int.Parse(parts[1]),v=int.Parse(parts[2]);
            if(u<0||v<0||u>=10000||v>=10000)return "stale";
            var pt=new Point(u*r.Width/10000,v*r.Height/10000);
            if(pt.Y<32*GetDpiForWindow(chosen.Handle)/96)return "stale";
            var desktop=pt;
            if(!ClientToScreen(chosen.Handle,ref desktop)||GetAncestor(WindowFromPoint(desktop),2)!=chosen.Handle)return "stale";
            if(parts[0]=="tap"){
                ok=Deliver(0x200,0,Pack(pt))&&Deliver(0x201,1,Pack(pt))&&Deliver(0x202,0,Pack(pt));
                lastInput=(int)clock.ElapsedMilliseconds;
            }else ok=Deliver(0x20A,(parts[0]=="up"?120:-120)<<16,Pack(desktop));
        }else if(lastInput>0&&clock.ElapsedMilliseconds-lastInput<120000){
            if(parts.Length==2&&parts[0]=="text"){
                string text=new UTF8Encoding(false,true).GetString(Convert.FromBase64String(parts[1]));
                if(text.Length==0||text.Length>512||text.Any(char.IsControl))return "stale";
                ok=true;foreach(char c in text)if(!Deliver(0x102,c,new IntPtr(1))){ok=false;break;}
            }else if(line=="enter"||line=="erase"){
                int key=line=="enter"?13:8;
                ok=Deliver(0x100,key,new IntPtr(1))&&Deliver(0x101,key,new IntPtr(unchecked((int)0xc0000001)));
            }
        }
        return ok?"ok":"stale";
    }
    void Loop(){
        // The WinForms picker is system-DPI aware. Its worker must use the
        // target monitor's physical client pixels for BOTH capture and events.
        IntPtr old=IntPtr.Zero;
        try{
            old=SetThreadDpiAwarenessContext(new IntPtr(-4));
            if(old==IntPtr.Zero)return;
            string line;
            while(!closed&&(line=input.ReadLine())!=null){
                if(!approved||!Same())break;
                if(line=="full")previous=null;
                string answer;
                if(line=="panel"){previous=null;answer=ReadVisiblePanel();}
                else if(line.StartsWith("choose ",StringComparison.Ordinal))answer=SelectVisible(line);
                else{forgetPanel();answer=line=="view"||line=="full"?Frame():Input(line);}
                if(closed)break;
                output.WriteLine(answer);
            }
        }catch{}finally{
            if(old!=IntPtr.Zero)SetThreadDpiAwarenessContext(old);
            try{BeginInvoke((Action)Close);}catch{}
        }
    }
    [STAThread] static void Main(string[] args){
        if(args.Length==1&&args[0]=="--permissions"){
            SetProcessDPIAware();Application.EnableVisualStyles();WindowTrust.Manage();return;
        }
        if(args.Length!=2||!new[]{"agy","buddycn","buddyglobal"}.Contains(args[0]))return;
        SetProcessDPIAware();Application.EnableVisualStyles();
        try{
            using(var form=new TideWindow(args[0],args[1])){
                SetWindowDisplayAffinity(form.Handle,17);
                form.Scan();
                if(!form.approved)form.Show();
                Task.Run((Action)form.Loop);
                Application.Run();
            }
        }catch{}
    }
}
