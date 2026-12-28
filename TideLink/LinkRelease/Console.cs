using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;
using QRCoder;

class LinkPanel : Form {
    static readonly string here = AppDomain.CurrentDomain.BaseDirectory;
    static readonly string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake");
    const string run = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run";
    const string hash = "6957105ACAF646BD45A85F651057BDE93738A7124DC41D6324F8ABFE530A7264";
    static string H(string name){return Path.Combine(home,name);}
    static string Read(string name){try{return File.ReadAllText(H(name)).Trim();}catch(IOException){return "";}}
    static string Hex(byte[] b){return BitConverter.ToString(b).Replace("-","");}
    static bool Up(Process p){return p!=null&&!p.HasExited;}
    static string Session(){
        var a=Read("phone.session").Split(':');
        return a.Length==2&&a[0]==long.MaxValue.ToString()&&Regex.IsMatch(a[1],"^[A-F0-9]{64}$")?a[1]:"";
    }
    static bool Valid(string name,string id,int seconds){
        return id!=""&&Read("Link/"+name)==id&&File.GetLastWriteTimeUtc(H("Link/"+name))>DateTime.UtcNow.AddSeconds(-seconds);
    }
    static bool stale;
    static string Url(){
        try{
            using(var f=File.Open(H("phone-tunnel.log"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var r=new StreamReader(f)){
                var log=r.ReadToEnd();
                var ok=log.LastIndexOf("Registered tunnel connection",StringComparison.OrdinalIgnoreCase);
                stale=log.LastIndexOf("Tunnel not found",StringComparison.OrdinalIgnoreCase)>ok;
                return stale||ok<0?"":Regex.Match(log,@"https://[a-z0-9-]+\.trycloudflare\.com\b").Value;
            }
        }catch(IOException){return "";}
    }
    static Process Launch(string file,string args){
        string exe=Path.Combine(here,file);
        var info=new ProcessStartInfo(exe,args){WorkingDirectory=Path.GetDirectoryName(exe),UseShellExecute=false,CreateNoWindow=true};
        if(file.EndsWith("TideWake.exe"))info.EnvironmentVariables["TIDELINK_PANEL"]="1";
        return Process.Start(info);
    }
    readonly Label status=new Label(),hint=new Label();
    readonly PictureBox qr=new PictureBox();
    readonly Timer timer=new Timer{Interval=1200};
    readonly NotifyIcon tray=new NotifyIcon{Icon=SystemIcons.Application,Text="潮汐互联"};
    readonly CheckBox auto=new CheckBox();
    Button start,pair,accept,revoke,sync;
    Process server,tunnel;
    string issued="",origin="",pending="";
    long expires;
    bool requested,exiting,checkedBin;
    DateTime retry;
    Button ActionButton(string title,int x,int y,int w,Action action){
        var btn=new Button{Text=title,FlatStyle=FlatStyle.Flat,ForeColor=ForeColor,BackColor=Color.FromArgb(29,48,58),Location=new Point(x,y),Size=new Size(w,40),Cursor=Cursors.Hand};
        btn.FlatAppearance.BorderColor=Color.FromArgb(61,86,94);
        btn.Click+=(o,e)=>{try{action();RefreshPanel();}catch(Exception ex){MessageBox.Show(this,ex.Message,Text);}};
        Controls.Add(btn);return btn;
    }
    void Info(Label l,string t,int x,int y,int w,int h){
        l.Text=t;l.Location=new Point(x,y);l.Size=new Size(w,h);Controls.Add(l);
    }
    void ClearQr(){
        if(issued!=""&&Read("phone.pair")==issued)File.Delete(H("phone.pair"));
        issued="";var old=qr.Image;qr.Image=null;if(old!=null)old.Dispose();qr.Visible=false;
    }
    void Generate(){
        var url=Url();if(url==""||!Up(tunnel)||!Up(server))return;
        if(MessageBox.Show(this,"仅供自己的手机扫描。配对后手机可长期查看应用状态、唤起应用。新配对会替换原手机；文件和记忆另行确认。继续？",Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        ClearQr();
        WriteQr(url);
    }
    void WriteQr(string url){
        byte[] key=new byte[32];using(var rng=RandomNumberGenerator.Create())rng.GetBytes(key);
        string code=Hex(key);
        using(var data=QRCodeGenerator.GenerateQrCode(url+"#pair="+code,QRCodeGenerator.ECCLevel.M))
        using(var png=new PngByteQRCode(data))
        using(var stream=new MemoryStream(png.GetGraphic(6)))
        using(var image=Image.FromStream(stream))qr.Image=new Bitmap(image);
        origin=url;expires=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+120;
        using(var sha=SHA256.Create())issued=expires+":"+Hex(sha.ComputeHash(Encoding.ASCII.GetBytes(code)))+":keep";
        File.WriteAllText(H("phone.pair"),issued);
        File.WriteAllText(H("remember.enabled"),"1");qr.Visible=true;
    }
    void Grant(){
        var id=pending;
        if(id==""||Session()!=id||!Valid("request",id,120))return;
        if(MessageBox.Show(this,"允许这部手机在 8 小时内收发互联文件与共享记忆、发送对话到电脑，并请求智能体任务？不开放电脑历史。",Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        if(Session()!=id||!Valid("request",id,120))return;
        File.WriteAllText(H("Link/accepted"),id);File.Delete(H("Link/request"));
    }
    void AllowSync(){
        var id=Session();if(id=="")return;
        if(Read("Link/history-device")==id){File.Delete(H("Link/history-device"));return;}
        if(MessageBox.Show(this,"允许当前配对手机同步电脑 Codex、DSH 的会话列表和正文，接收手机主动同步的对话？重启后保持，直到撤销。",Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes&&Session()==id)
            File.WriteAllText(H("Link/history-device"),id);
    }
    void Revoke(){
        if(MessageBox.Show(this,"撤销本机手机配对和共享权限？已接收的文件会保留。",Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        ClearQr();
        foreach(string name in new[]{"phone.session","Link/accepted","Link/agent-allow","Link/history-device","Link/history-allow","Link/request","Link/invite"})File.Delete(H(name));
    }
    void Shut(){
        requested=false;timer.Stop();ClearQr();
        foreach(var p in new[]{tunnel,server})try{if(Up(p)){p.Kill();p.WaitForExit(2500);}}catch(InvalidOperationException){}
        if(!exiting)timer.Start();
    }
    void Begin(){
        if(!checkedBin){
            using(var f=File.OpenRead(Path.Combine(here,"cloudflared.exe")))
            using(var sha=SHA256.Create())if(Hex(sha.ComputeHash(f))!=hash)throw new InvalidDataException("隧道组件校验失败");
            checkedBin=true;
        }
        if(!Up(server)){
            if(Process.GetProcessesByName("TideWake").Any()||System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e=>e.Port==48176)){
                requested=false;throw new InvalidOperationException("已有互联服务或端口占用。请使用原来的互联面板，勿重复启动。");
            }
            server=Launch(@"app\TideWake.exe","");
        }
        requested=true;retry=DateTime.UtcNow.AddSeconds(20);
    }
    void RefreshPanel(){
        if(requested&&!Up(server)){Shut();status.Text="服务已停止，请重新开启。";}
        if(requested&&!Up(tunnel)&&DateTime.UtcNow>=retry){
            retry=DateTime.UtcNow.AddSeconds(25);
            File.WriteAllText(H("phone-tunnel.log"),"");
            tunnel=Launch("cloudflared.exe","tunnel --no-autoupdate --protocol http2 --logfile \""+H("phone-tunnel.log")+"\" --url http://127.0.0.1:48176");
        }
        var url=Up(tunnel)?Url():"";
        var id=Session();var left=expires-DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if(issued!=""&&(left<=0||url!=origin||Read("phone.pair")!=issued))ClearQr();
        bool ready=Up(server)&&url!="";
        start.Text=requested?"停止服务":"开启互联";
        pair.Enabled=ready;pair.Text=issued!=""?"收起二维码":"扫码配对";
        pending=ready&&Valid("request",id,120)?id:"";accept.Enabled=pending!="";
        revoke.Enabled=Up(server)&&Read("phone.session")!="";
        sync.Enabled=Up(server)&&id!="";
        sync.Text=id!=""&&Read("Link/history-device")==id?"停止对话同步":"允许对话同步";
        status.Text=!requested?"服务未启动":!ready?"正在建立临时隧道…":issued!=""?"二维码剩余 "+left+" 秒":id==""?"等待配对":pending!=""?"手机请求共享":Valid("accepted",id,28800)?"已配对 · 共享中":"已配对 · 共享未开启";
        hint.Text=issued!=""?"手机端 → 互联设置 → 扫码配对":pending!=""?"核对手机后点击「允许共享」":"每次只保留一部手机。关闭窗口将收至托盘。";
        if(requested&&stale){status.Text="临时隧道已失效";hint.Text="请停止服务，再开启互联。保留配对，手机将重新获取地址。";}
    }
    void Bring(){Show();WindowState=FormWindowState.Normal;Activate();}
    LinkPanel(bool quiet){
        Directory.CreateDirectory(H("Link"));
        Text="潮汐互联  /  0.8";Font=new Font("Microsoft YaHei UI",10);BackColor=Color.FromArgb(15,25,32);ForeColor=Color.WhiteSmoke;
        ClientSize=new Size(656,446);MaximizeBox=false;FormBorderStyle=FormBorderStyle.FixedSingle;StartPosition=FormStartPosition.CenterScreen;
        var title=new Label();Info(title,"潮汐互联",26,22,280,42);title.Font=new Font(Font.FontFamily,20,FontStyle.Bold);
        Info(status,"",28,78,310,29);status.ForeColor=Color.Aquamarine;
        Info(new Label(),"开启后通过 Cloudflare 临时隧道连接，\nntfy 仅接收加密地址。无需注册。",28,114,313,56);
        start=ActionButton("开启互联",28,178,140,()=>{if(requested)Shut();else{Begin();retry=DateTime.MinValue;}});
        pair=ActionButton("扫码配对",180,178,141,()=>{if(issued!="")ClearQr();else Generate();});
        accept=ActionButton("允许共享",28,231,140,Grant);
        revoke=ActionButton("解除配对",180,231,141,Revoke);
        sync=ActionButton("允许对话同步",28,284,293,AllowSync);
        auto.SetBounds(28,341,320,30);auto.Text="登录 Windows 时自动开启互联";
        auto.Checked=Registry.GetValue(run,"TideLink08",null)!=null;
        auto.CheckedChanged+=(o,e)=>{
            using(var k=Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")){
                if(auto.Checked)k.SetValue("TideLink08","\""+Application.ExecutablePath+"\" /quiet");else k.DeleteValue("TideLink08",false);
            }
        };
        Controls.Add(auto);
        var guide=new Label();Info(guide,"01    开启互联\n\n02    用手机扫描配对码\n\n03    按需允许文件与记忆共享\n\n\n登录自启需保留本目录。",350,80,296,210);guide.ForeColor=Color.LightSteelBlue;
        qr.SetBounds(337,24,296,296);qr.SizeMode=PictureBoxSizeMode.Zoom;qr.Visible=false;Controls.Add(qr);qr.BringToFront();
        Info(hint,"",28,391,610,34);
        tray.ContextMenu=new ContextMenu(new[]{new MenuItem("打开潮汐互联",(o,e)=>Bring()),new MenuItem("退出并停止服务",(o,e)=>{exiting=true;Close();})});
        tray.DoubleClick+=(o,e)=>Bring();tray.Visible=true;
        FormClosing+=(o,e)=>{if(!exiting&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;ClearQr();Hide();}else{exiting=true;Shut();tray.Dispose();}};
        timer.Tick+=(o,e)=>{try{RefreshPanel();}catch(Exception){status.Text="暂时无法连接，请检查网络和文件权限。";}};timer.Start();RefreshPanel();
        Shown+=(o,e)=>{if(quiet&&auto.Checked){Hide();try{Begin();retry=DateTime.MinValue;}catch(Exception){Bring();}}};
    }
    [STAThread] static void Main(string[] args){
        bool fresh;
        using(var mutex=new System.Threading.Mutex(true,@"Local\TideLink08Window",out fresh)){
            if(!fresh){MessageBox.Show("请从系统托盘中打开潮汐互联。");return;}
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new LinkPanel(args.Contains("/quiet")));
        }
    }
}
