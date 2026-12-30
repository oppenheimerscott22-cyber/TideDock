// One-shot, same-user accessibility adapter. No network, clipboard, screen
// capture, arbitrary window selector, logging or persisted window handles.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.IO;
using System.Web.Script.Serialization;
using Accessibility;
using System.Text.RegularExpressions;

internal sealed partial class BuddyPanel {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr w);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr w,out int p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr w,uint flag);
    static JavaScriptSerializer json=new JavaScriptSerializer();
    internal sealed class Input {
        public string agent{get;set;} public int pid{get;set;} public string exe{get;set;}
        public string[] names{get;set;} public string mode{get;set;} public string title{get;set;} public string previous{get;set;}
        public string text{get;set;} public string currentModel{get;set;} public string model{get;set;}
        public string effort{get;set;} public string currentEffort{get;set;} public bool navigate{get;set;}
    }
    static void Write(object result){Console.WriteLine(json.Serialize(result));Console.Out.Flush();}
    static void Require(bool ok,string key){if(!ok)throw new Guard(key);}
    class Guard:Exception{public Guard(string s):base(s){}}
    readonly IntPtr window;
    readonly Input request;
    readonly Process process;
    bool Owned(){
        int pid;
        return !process.HasExited&&window!=IntPtr.Zero&&GetWindowThreadProcessId(window,out pid)!=0&&pid==request.pid;
    }
    BuddyPanel(Input x){
        request=x;
        Require(x.agent=="buddycn"||x.agent=="buddyglobal","edition");
        process=Process.GetProcessById(x.pid);
        var expected=(x.agent=="buddycn"?"WorkBuddy":"WorkBuddyAI")+"-app";
        Require(process.SessionId==Process.GetCurrentProcess().SessionId&&process.ProcessName==expected&&
            String.Equals(process.MainModule.FileName,x.exe,StringComparison.OrdinalIgnoreCase)&&
            String.Equals(Path.GetFileName(x.exe),expected+".exe",StringComparison.OrdinalIgnoreCase)&&
            Directory.GetParent(x.exe).Parent.Name=="versions","identity");
        window=process.MainWindowHandle;
        Require(Owned()&&IsWindowVisible(window),"window");
    }
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr hwnd,uint id,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out IAccessible obj);
    [DllImport("oleacc.dll")] static extern int AccessibleChildren(IAccessible root,int from,int len,[Out,MarshalAs(UnmanagedType.LPArray,SizeParamIndex=2)]object[] children,out int returned);
    const int Button=43,Edit=42,Text=41,Item=34,Sep=21;
    class Node{
        internal IAccessible el;internal int child;internal string name;internal int role,state;
        internal bool enabled{get{return (state&1)==0;}}
        internal bool off{get{return (state&0x18000)!=0;}}
        internal bool Is(int t){return role==t;}
        internal string Val(){return el.get_accValue(child);}
    }
    static string Clean(string value){return (value??"").Replace("\uFEFF","").Replace("\u200b","").Replace("\r\n","\n").Trim();}
    int visits;
    void Visit(IAccessible e,int child,int depth,List<Node> nodes){
        Require(++visits<6000&&depth<100,"complex");
        var role=Convert.ToInt32(e.get_accRole(child));
        if(role==Button||role==Edit||role==Text||role==Item||role==Sep||role==12||role==36||role==37){
            var n=new Node{el=e,child=child,role=role,name=Clean(e.get_accName(child)),state=Convert.ToInt32(e.get_accState(child))};
            nodes.Add(n);
        }
        if(child!=0)return;
        var len=e.accChildCount;
        if(len<=0)return;
        Require(len<6000,"complex");
        var rows=new object[len];int read;
        Require(AccessibleChildren(e,0,len,rows,out read)>=0,"changed");
        for(int i=0;i<read;i++){
            if(rows[i] is IAccessible)Visit((IAccessible)rows[i],0,depth+1,nodes);
            else if(rows[i] is int&&(int)rows[i]>0)Visit(e,(int)rows[i],depth+1,nodes);
        }
    }
    List<Node> Read(){
        Require(Owned(),"window");visits=0;
        var iid=typeof(IAccessible).GUID;IAccessible root;
        Require(AccessibleObjectFromWindow(window,0xfffffffcU,ref iid,out root)==0&&root!=null,"provider");
        var nodes=new List<Node>(); Visit(root,0,0,nodes); return nodes;
    }
    static bool Picker(Node n){return n.Is(Button)&&n.name.StartsWith("Select model: ",StringComparison.Ordinal);}
    static bool Send(Node n){return n.Is(Button)&&(n.name=="发送"||n.name=="Send");}
    static bool Empty(string s){return s!=null&&(Clean(s)==""||Clean(s)=="今天帮你做些什么？@ 添加上下文，/调用技能与指令"||Clean(s)=="今天帮你做些什么？ @ 添加上下文，/调用技能与指令");}
    static bool IsItem(Node n){return n.Is(Item);}
    static bool NameMatch(Node n,string key){
        if(!IsItem(n)||String.IsNullOrWhiteSpace(key))return false;
        return Regex.IsMatch(n.name,@"(?:^|\s)"+Regex.Escape(key)+@"(?=\s|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    }
    static Node Unique(IEnumerable<Node> nodes,Func<Node,bool> match,string fault){
        var found=nodes.Where(match).Take(2).ToArray();
        Require(found.Length==1,fault);
        return found[0];
    }
    void Invoke(Node n){
        Require(Owned()&&!IsIconic(window)&&n.enabled,"inactive");
        n.el.accDoDefaultAction(n.child);
    }
    static List<Node> TaskArea(List<Node> nodes){
        var ix=nodes.FindIndex(n=>n.Is(Sep));
        Require(ix>=0&&ix+2<nodes.Count,"layout");
        return nodes.Skip(ix+1).ToList();
    }
    void Bound(List<Node> nodes,bool foreground=true){
        Require(Owned()&&!IsIconic(window),"window");
        Require(!foreground||GetForegroundWindow()==window,"focus");
        var a=TaskArea(nodes);
        Require(a[0].Is(Text)&&a[0].name==request.title&&a[1].Is(Button)&&
            (a[1].name=="对话内搜索"||a[1].name.StartsWith("Search",StringComparison.OrdinalIgnoreCase)),"thread");
        Require(!String.IsNullOrWhiteSpace(request.previous)&&
            a.TakeWhile(n=>!Composer(n)).Any(n=>n.Is(Text)&&n.name==request.previous),"anchor");
    }
    // WorkBuddy exposes code previews as non-focusable MSAA edit nodes.
    // Only a unique editable, focusable field before the model/send controls can be the composer.
    static bool Composer(Node x){return x.Is(Edit)&&!x.off&&x.enabled&&(x.state&0x100040)==0x100000;}
    Node Editor(List<Node> a){
        var area=TaskArea(a);
        var field=Unique(area,Composer,"editor");
        Require(area.IndexOf(field)<area.IndexOf(Unique(area,Picker,"picker"))&&
                area.IndexOf(field)<area.IndexOf(Unique(area,Send,"send")),"editor");
        return field;
    }
    void Idle(List<Node> nodes){
        // The button can stay enabled briefly while Electron finishes painting the previous answer.
        // Never wait out a real draft or change task/focus while checking a transient button state.
        Require(Empty(Editor(nodes).Val()),"draft");
        if(!Unique(TaskArea(nodes),Send,"send").enabled)return;
        var front=GetForegroundWindow();
        Thread.Sleep(320);
        var refreshed=Read();
        Bound(refreshed,false);
        Require(front==GetForegroundWindow(),"focus-changed");
        Require(Empty(Editor(refreshed).Val())&&!Unique(TaskArea(refreshed),Send,"send").enabled,"draft");
        nodes.Clear();nodes.AddRange(refreshed);
    }
    static bool Selected(List<Node> all,string name){
        if(String.IsNullOrWhiteSpace(name))return false;
        var actual=Unique(all,Picker,"picker").name;
        return String.Equals(actual,"Select model: "+name,StringComparison.OrdinalIgnoreCase)||
            (name.IndexOf(':')>0&&String.Equals(actual,"Select model: "+name.Split(':')[0],StringComparison.OrdinalIgnoreCase));
    }
    List<Node> Open(List<Node> all){
        Require(!all.Any(IsItem),"menu-open");
        Invoke(Unique(all,Picker,"picker"));
        Thread.Sleep(220);
        var shown=Read();
        Require(shown.Count(IsItem)>0&&shown.Count(Picker)==1,"picker");return shown;
    }
    void Close(List<Node> all){
        if(all.Any(IsItem)&&all.Count(Picker)==1)Invoke(all.Single(Picker));
    }
    void Menu(List<Node> all){
        if(IsIconic(window)){Raise();all=Read();}
        Require(request.names!=null&&request.names.Length>0&&request.names.Length<=300,"catalog");
        var shown=Open(all);
        string[] choices;
        try{
            choices=shown.Where(n=>IsItem(n)&&n.enabled)
                .Select(n=>request.names.Where(k=>NameMatch(n,k)).OrderByDescending(k=>k.Length).FirstOrDefault())
                .Where(k=>k!=null).ToArray();
        }finally{Close(shown);}
        Write(new{state="menu",choices=choices});
    }
    [DllImport("user32.dll")]static extern bool SetForegroundWindow(IntPtr w);
    [DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr w,IntPtr after,int x,int y,int cx,int cy,uint flags);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")]static extern int GetWindowLong(IntPtr w,int index);
    [DllImport("user32.dll")]static extern bool ShowWindowAsync(IntPtr w,int mode);
    [DllImport("user32.dll")]static extern IntPtr WindowFromPoint(System.Drawing.Point p);
    [DllImport("user32.dll")]static extern bool GetCursorPos(out System.Drawing.Point p);
    [DllImport("user32.dll")]static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]static extern void mouse_event(uint flags,int x,int y,uint data,UIntPtr extra);
    void Raise(){
        Require(Owned(),"window");
        var start=GetForegroundWindow();
        if(IsIconic(window)){ShowWindowAsync(window,9);Thread.Sleep(350);}
        if(GetForegroundWindow()!=window){SetForegroundWindow(window);Thread.Sleep(250);}
        Require(Owned()&&!IsIconic(window),"window");
        if(request.mode!="prepare"||GetForegroundWindow()==window)return;
        // Windows may leave a background host behind the active program.
        // Only activate a verified empty editor in this exact original task.
        var tree=Read();Bound(tree,false);Idle(tree);
        Require(Selected(tree,request.currentModel)&&GetForegroundWindow()==start,"focus-origin");
        SetWindowPos(window,IntPtr.Zero,0,0,0,0,0x0043);Thread.Sleep(220);
        if(GetForegroundWindow()==window)return;
        tree=Read();Bound(tree,false);Idle(tree);
        var editor=Editor(tree);
        int x,y,w,h;editor.el.accLocation(out x,out y,out w,out h,editor.child);
        var pos=new System.Drawing.Point(x+w/2,y+h/2);
        System.Drawing.Point cur;
        Require(w>1&&h>1&&GetForegroundWindow()==start,"focus-changed");
        bool lifted=false;
        try{
            // Temporarily reveal only the authorised editor; never send a
            // click to an overlying window or change its position.
            if(GetAncestor(WindowFromPoint(pos),2)!=window&&(GetWindowLong(window,-20)&8)==0){
                lifted=SetWindowPos(window,new IntPtr(-1),0,0,0,0,0x0013);
                Thread.Sleep(145);
            }
            Require(Owned()&&GetAncestor(WindowFromPoint(pos),2)==window,"covered");
            Require((GetAsyncKeyState(1)&0x8000)==0&&(GetAsyncKeyState(2)&0x8000)==0&&
                GetCursorPos(out oldPos)&&SetCursorPos(pos.X,pos.Y),"focus-blocked");
            placed=pos;moved=true;
            Thread.Sleep(85);
            Require(Owned()&&GetCursorPos(out cur)&&cur==pos&&GetAncestor(WindowFromPoint(pos),2)==window&&
                (GetAsyncKeyState(1)&0x8000)==0&&GetForegroundWindow()==start,"focus-loss");
            mouse_event(6,0,0,0,UIntPtr.Zero);Thread.Sleep(180);
        }finally{
            RestorePointer();
            if(lifted&&Owned())SetWindowPos(window,new IntPtr(-2),0,0,0,0,0x0013);
        }
        Require(GetForegroundWindow()==window,"focus-unavailable");
    }
    bool Target(System.Drawing.Point p){
        return Owned()&&GetForegroundWindow()==window&&GetAncestor(WindowFromPoint(p),2)==window&&
            (GetAsyncKeyState(1)&0x8000)==0&&(GetAsyncKeyState(2)&0x8000)==0;
    }
    System.Drawing.Point oldPos,placed;
    bool moved;
    void Point(Node n,bool click){
        Require(n.enabled&&!n.off,"hidden");
        int x,y,w,h;n.el.accLocation(out x,out y,out w,out h,n.child);
        Require(w>1&&h>1&&w<4096&&h<512,"layout");
        var p=new System.Drawing.Point(x+w/2,y+h/2);
        System.Drawing.Point cur;
        Require(GetCursorPos(out cur)&&Target(p)&&(!moved||cur==placed),"foreground");
        if(!moved)oldPos=cur;
        Require(SetCursorPos(p.X,p.Y),"pointer");placed=p;moved=true;
        if(!click)return;
        Thread.Sleep(85);
        Require(GetCursorPos(out cur)&&cur==placed&&Target(placed),"foreground");
        mouse_event(6,0,0,0,UIntPtr.Zero);
    }
    void RestorePointer(){
        System.Drawing.Point cur;
        if(moved&&GetCursorPos(out cur)&&cur==placed&&Target(cur))SetCursorPos(oldPos.X,oldPos.Y);
        moved=false;
    }
    static bool Reason(Node n){return n.Is(Text)&&(n.name=="思考强度"||n.name=="Reasoning effort"||n.name=="Thinking effort");}
    void Adjust(List<Node> nodes){
        var shown=Open(nodes);
        try{
            var row=Unique(shown,x=>NameMatch(x,request.model),"row");
            Require(row.enabled,"locked");
            if(row.off){
                row.el.accSelect(1,row.child);Thread.Sleep(180);
                shown=Read();row=Unique(shown,x=>NameMatch(x,request.model),"row");
            }
            Point(row,false);Thread.Sleep(440);
            shown=Read();Bound(shown);
            var trigger=Unique(shown,Reason,"level-menu");
            Point(trigger,true);Thread.Sleep(300);
            shown=Read();Bound(shown);
            int idx=shown.FindLastIndex(Reason);
            Require(idx>=0&&shown.Count(Reason)>=2,"levels");
            var level=Unique(shown.Skip(idx+1).Take(16),x=>x.Is(Text)&&!x.off&&x.name==request.effort,"level");
            Point(level,true);Thread.Sleep(290);
            shown=Read();Bound(shown);
        }finally{RestorePointer();Close(shown);}
    }
    void Prepare(){
        Raise();var a=Read();
        Require(!String.IsNullOrWhiteSpace(request.title)&&!String.IsNullOrWhiteSpace(request.text)&&
          request.text.Length<=32768&&request.text.TrimStart()[0]!='/'&&!request.text.Any(Char.IsControl),"input");
        if(request.navigate&&TaskArea(a)[0].name!=request.title){
            Idle(a);
            var nav=a.TakeWhile(n=>!n.Is(Sep));
            var opening=Unique(nav,n=>n.Is(Button)&&(n.name==request.title||
                n.name.StartsWith(request.title+" ",StringComparison.Ordinal)),"thread");
            Invoke(opening);Thread.Sleep(660);a=Read();
        }
        Bound(a); Idle(a);
        Require(Selected(a,request.currentModel),"stale");
        if(request.model!=request.currentModel||!Selected(a,request.model)){
            var shown=Open(a);Bound(shown);
            var option=Unique(shown,n=>NameMatch(n,request.model),"choice");
            Invoke(option);Thread.Sleep(350);a=Read();Bound(a);
            Require(Selected(a,request.model)&&!a.Any(IsItem),"choice");
        }
        if(!String.IsNullOrEmpty(request.effort)&&
          (request.effort!=request.currentEffort||request.model!=request.currentModel)){
            Adjust(a);Thread.Sleep(250);a=Read();Bound(a);
            Require(Selected(a,request.model),"model-after-adjust");Require(!a.Any(IsItem),"opened-after-adjust");
        }
        Idle(a);
        Write(new{state="selected"});
        Require(Console.ReadLine()=="compose","stopped");
        a=Read();Bound(a);Idle(a);Require(Selected(a,request.model),"stale");
        var field=Editor(a);
        EnterText(field);
        Thread.Sleep(260);a=Read();
        Confirm(a);
        Write(new{state="ready"});
        Require(Console.ReadLine()=="commit","stopped");
        a=Read();Confirm(a);
        Invoke(Unique(TaskArea(a),Send,"send"));
        Write(new{state="sent"});
    }
    [StructLayout(LayoutKind.Explicit,Size=40)]struct Stroke{
        [FieldOffset(0)]internal uint kind;
        [FieldOffset(10)]internal ushort code;
        [FieldOffset(12)]internal uint flags;
    }
    [DllImport("user32.dll")]static extern uint SendInput(uint count,Stroke[] entries,int size);
    void EnterText(Node field){
        Require(field.enabled&&!field.off&&Empty(field.Val())&&Owned()&&GetForegroundWindow()==window,"focus");
        if((Convert.ToInt32(field.el.get_accState(field.child))&4)==0){
            try{Point(field,true);}finally{RestorePointer();}
            Thread.Sleep(180);
        }
        var a=Read();Bound(a);
        var current=Editor(a);
        Require((current.state&4)!=0&&Empty(current.Val())&&!Unique(TaskArea(a),Send,"send").enabled,"focus-editor");
        // Electron rich-text editors ignore writes to accValue. Use real
        // Unicode input, without ever issuing Return, a shortcut or a paste.
        Require(request.text.All(c=>!Char.IsControl(c)),"multiline");
        var strokes=new Stroke[request.text.Length*2];
        int at=0;
        foreach(var c in request.text){
            strokes[at++]=new Stroke{kind=1,code=c,flags=4};
            strokes[at++]=new Stroke{kind=1,code=c,flags=6};
        }
        Require(strokes.Length>0&&Owned()&&GetForegroundWindow()==window&&
            new int[]{16,17,18,91,92}.All(k=>(GetAsyncKeyState(k)&0x8000)==0)&&
            (Convert.ToInt32(current.el.get_accState(current.child))&4)!=0&&Empty(current.Val()),"focus");
        Require(SendInput((uint)strokes.Length,strokes,Marshal.SizeOf(typeof(Stroke)))==strokes.Length,"no-input");
    }
    void Confirm(List<Node> a){
        Bound(a);
        Require(Selected(a,request.model)&&!a.Any(IsItem),"stale");
        Require(Clean(Editor(a).Val())==Clean(request.text),"not-ready");
        Require(Unique(TaskArea(a),Send,"send").enabled,"inactive-send");
    }
    void Execute(){
        if(request.mode=="prepare"){Prepare();return;}
        var all=Read();
        if(all.Count<3){Thread.Sleep(450);all=Read();}

        if(request.mode=="menu"){Menu(all);return;}
        if(request.mode=="read"){
            bool match=false;
            if(!string.IsNullOrEmpty(request.title)&&GetForegroundWindow()==window&&!all.Any(IsItem)){
                Bound(all);
                Idle(all);
                match=Selected(all,request.currentModel);
            }
            Write(new{state="observed",matched=match,pickers=all.Count(Picker),send=all.Count(Send),items=all.Count(IsItem),front=GetForegroundWindow()==window,levels=all.Count(Reason),active=Selected(all,request.currentModel)});
            return;
        }
        throw new Guard("mode");
    }
    [STAThread] static void Main(){
        Console.SetIn(new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false,true)));
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true});
        try{
            SetProcessDpiAwarenessContext(new IntPtr(-4));
            var line=Console.ReadLine();
            if(String.IsNullOrEmpty(line)||line.Length>160000)return;
            var req=json.Deserialize<Input>(line);
            new BuddyPanel(req).Execute();
        }catch(Guard e){Write(new{state=e.Message});}
        catch(Exception e){Write(new{state="unavailable",type=e.GetType().Name});}
    }
}
