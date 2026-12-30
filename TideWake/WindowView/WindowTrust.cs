using System;
using System.IO;
using System.IO.Pipes;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Collections.Generic;
using System.Text;
using System.Linq;
using System.Diagnostics;
using System.Drawing;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using System.Runtime.InteropServices;

// Stored only by the interactive PC chooser. A paired device cannot set this flag over HTTP.
sealed class WindowTrust {
    static readonly string[] Agents={"agy","buddycn","buddyglobal"};
    static readonly string[] Names={"反重力","WorkBuddy 国内版","WorkBuddy 国际版"};
    static readonly byte[] Purpose=Encoding.UTF8.GetBytes("TideWake/window/1");
    readonly string file,scope;
    static string Root {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake","Link");}}
    internal WindowTrust(string id,string binding,string root){
        if(!Agents.Contains(id)||binding==null||binding.Length!=64||!binding.All(Uri.IsHexDigit))throw new ArgumentException();
        scope=binding+"\n";file=Path.Combine(root??Root,"window-"+id+".policy");
    }
    static bool Regular(string path){return (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;}
    string Read(){
        try{
            var meta=new FileInfo(file);
            if(!meta.Exists||meta.Length<32||meta.Length>8192||!Regular(meta.DirectoryName)||!Regular(file))return "";
            var bytes=ProtectedData.Unprotect(File.ReadAllBytes(file),Purpose,DataProtectionScope.CurrentUser);
            var text=Encoding.UTF8.GetString(bytes);
            if(text.StartsWith(scope,StringComparison.Ordinal))return text.Substring(scope.Length);
        }catch{}
        return "";
    }
    internal int Mode {get{var t=Read();return t=="auto"?2:t=="ask"?0:1;}}
    internal bool Allows(string image){
        var t=Read();return t=="auto"||t=="saved:"+Path.GetFullPath(image).ToUpperInvariant();
    }
    internal bool SetMode(int n){return n>=0&&n<=2&&Write(n==2?"auto":n==1?"needed":"ask");}
    internal bool Save(string image){return Mode==1&&Write("saved:"+Path.GetFullPath(image).ToUpperInvariant());}
    bool Write(string text){
        string tmp=file+"."+Guid.NewGuid().ToString("N");
        try{
            string folder=Path.GetDirectoryName(file);Directory.CreateDirectory(folder);
            if(!Regular(folder)||File.Exists(file)&&!Regular(file))return false;
            var bytes=Encoding.UTF8.GetBytes(scope+text);
            File.WriteAllBytes(tmp,ProtectedData.Protect(bytes,Purpose,DataProtectionScope.CurrentUser));
            if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
            return Read()==text;
        }catch{return false;}finally{try{File.Delete(tmp);}catch{}}
    }
    static string[] Bindings(){
        var result=new string[Agents.Length];
        try{
            string service=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"TideWake.exe");
            var pi=new ProcessStartInfo(service,"--window-bindings"){CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true};
            using(var p=Process.Start(pi)){
                if(!p.WaitForExit(5000))return result;
                string line;
                while((line=p.StandardOutput.ReadLine())!=null){
                    var pair=line.Split(':');int i=Array.IndexOf(Agents,pair[0]);
                    if(i>=0&&pair.Length==2&&pair[1].Length==64&&pair[1].All(Uri.IsHexDigit))result[i]=pair[1];
                }
            }
        }catch{}
        return result;
    }
    internal static void Manage(){
        using(var form=new Form()){
            form.Text="潮汐互联 · 原窗口权限";form.Font=new Font("Microsoft YaHei UI",10);
            form.AutoScaleMode=AutoScaleMode.None;
            form.StartPosition=FormStartPosition.CenterScreen;form.FormBorderStyle=FormBorderStyle.FixedDialog;
            form.MaximizeBox=false;form.ClientSize=new Size(674,386);
            var title=new Label{Text="原窗口连接",Font=new Font(form.Font.FontFamily,14,FontStyle.Bold)};
            title.SetBounds(22,18,310,34);form.Controls.Add(title);
            var badge=new Label{Text="仅当前配对手机  /  即时保存",TextAlign=ContentAlignment.MiddleRight};
            badge.SetBounds(343,18,305,34);form.Controls.Add(badge);
            var note=new Label{Text="直接连接：包括首次，可查看、操作和发送，不再弹出确认。\n必要时授权：首次或身份变化时确认，可记住。每次授权：每次连接都确认。\n有多个候选窗口时仍需选择。切回「每次授权」即撤销免确认。"};
            note.SetBounds(24,65,627,82);form.Controls.Add(note);
            var bindings=Bindings();
            var state=new Label{Text="勾选的是当前方式。手机未配对或电脑端未安装的应用不可选。"};
            state.SetBounds(24,325,628,50);form.Controls.Add(state);
            string[] modes={"每次授权","必要时授权","直接连接"};
            for(int i=0;i<Agents.Length;i++){
                int row=i;
                string key=Agents[i],binding=bindings[i];
                var grant=binding==null?null:new WindowTrust(key,binding,null);
                var label=new Label{Text=Names[i],TextAlign=ContentAlignment.MiddleLeft};
                label.SetBounds(24,153+i*56,183,43);form.Controls.Add(label);
                var group=new Button[3];
                Action paint=delegate{
                    int selected=grant==null?-1:grant.Mode;
                    for(int j=0;j<3;j++){
                        group[j].Tag=selected==j?"selected":null;
                        group[j].Text=(selected==j?"✓  ":"")+modes[j];
                        group[j].AccessibleName=Names[row]+" · "+modes[j]+(selected==j?" · 已选中":"");
                    }
                    TideMaterial.Refresh(form);
                };
                for(int k=0;k<3;k++){
                    int choice=k;
                    var b=group[k]=new TideButton{Enabled=grant!=null};
                    b.SetBounds(211+k*149,153+i*56,141,43);form.Controls.Add(b);
                    b.Click+=delegate{
                        if(grant==null)return;
                        if(Bindings()[row]!=binding||!grant.SetMode(choice)){
                            state.Text="未能保存，请重新打开权限设置核对配对状态。";return;
                        }
                        paint();state.Text=Names[row]+" · 已保存为「"+modes[choice]+"」。"+
                            (choice==2?"这部手机下次可直接连接。":choice==0?"免确认已撤销。":"下次连接可选择记住。");
                    };
                }
                paint();
            }
            TideMaterial.Attach(form);
            Application.Run(form);
        }
    }
}
sealed partial class TideWindow {
    readonly Button remember=new TideButton();
    readonly WindowTrust grant;
    readonly NotifyIcon sharing=new NotifyIcon();
    readonly string channel;
    EventWaitHandle presence;
    string DockRequest(string op){
        using(var pipe=new NamedPipeClientStream(".","TideLink.Dock.01."+Environment.UserName,PipeDirection.InOut,PipeOptions.Asynchronous)){
            pipe.Connect(320);
            using(var w=new StreamWriter(pipe,new UTF8Encoding(false),1024,true))
            using(var r=new StreamReader(pipe,Encoding.UTF8,false,1024,true)){
                w.AutoFlush=true;w.WriteLine(op);
                var wait=r.ReadLineAsync();return wait.Wait(580)?wait.Result:null;
            }
        }
    }
    // At most one ordinary taskbar activation on the explicit connect gesture.
    // Never retry on pause or after the user switches to another app.
    void FocusOnce(){
        try{
            if(closed||!Same()||Active())return;
            var raw=DockRequest("list");
            if(raw==null||raw.Length>64000)return;
            var rows=new JavaScriptSerializer().Deserialize<Dictionary<string,object>[]>(raw);
            var row=rows.SingleOrDefault(r=>(string)r["agent"]==channel&&!(bool)r["tray"]);
            Guid app;
            if(row==null||!Guid.TryParseExact((string)row["id"],"N",out app))return;
            if(!closed&&Same()&&!Active()&&(!persistent||grant.Allows(imagePath)))DockRequest(app.ToString("N"));
        }catch{}
    }
    void ShareStatus(){
        // The island and notification area show which app is shared without
        // opening a second topmost dialog. Only settings change permissions.
        var menu=new ContextMenu();
        menu.MenuItems.Add("停止本次共享",delegate{Close();});
        menu.MenuItems.Add("原窗口权限…",delegate{
            Process.Start(new ProcessStartInfo(Application.ExecutablePath,"--permissions"){UseShellExecute=false});
        });
        sharing.ContextMenu=menu;sharing.Text="潮汐互联 · "+label+" · 正在连接";
        sharing.Icon=SystemIcons.Information;
        sharing.DoubleClick+=delegate{Close();};
        sharing.Visible=true;
        presence=new EventWaitHandle(true,EventResetMode.ManualReset,@"Local\TideLink.Window."+channel);
        if(Visible)Hide();
    }
    bool persistent;
    string imagePath;
    delegate bool Visitor(IntPtr handle,IntPtr data);
    [DllImport("user32")] static extern bool EnumWindows(Visitor visit,IntPtr data);
    bool UniqueMain(){
        if(picker.Items.Count!=1||chosen==null||!Same())return false;
        bool extra=false;
        bool scanned=EnumWindows(delegate(IntPtr h,IntPtr value){
            if(h==chosen.Handle||!IsWindowVisible(h))return true;
            int pid;Rectangle rect;
            if(GetWindowThreadProcessId(h,out pid)==0||pid!=chosen.Pid||!GetClientRect(h,out rect)||rect.Width<320||rect.Height<200)return true;
            var name=new StringBuilder(128);GetClassName(h,name,name.Capacity);
            if(name.ToString().StartsWith("Chrome_WidgetWin_",StringComparison.Ordinal)){extra=true;return false;}
            return true;
        },IntPtr.Zero);
        return scanned&&!extra;
    }
    void AcceptWindow(bool save,bool auto){
        if(closed||approved)return;
        chosen=picker.SelectedItem as Entry;
        if(!Same()){if(!auto)Scan();return;}
        try{using(var proc=Process.GetProcessById(chosen.Pid))imagePath=proc.MainModule.FileName;}
        catch{return;}
        if(auto&&(!grant.Allows(imagePath)||!UniqueMain()))return;
        if(save&&!grant.Save(imagePath)){
            description.Text="未能保存，请检查本地权限，或选择仅此一次。";return;
        }
        persistent=save||auto;
        if(!Same()||persistent&&!grant.Allows(imagePath)){Close();return;}
        approved=true;deadline=(int)clock.ElapsedMilliseconds+900000;
        ShareStatus();
        if(IsIconic(chosen.Handle))ShowWindowAsync(chosen.Handle,9);
        SetForegroundWindow(chosen.Handle);
        if(!Active()&&UniqueMain())Task.Run((Action)FocusOnce);
        output.WriteLine("ready");
    }
}
