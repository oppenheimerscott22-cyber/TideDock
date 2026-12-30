using Accessibility;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Drawing;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

sealed partial class TideWindow {
    [DllImport("oleacc")] static extern int AccessibleObjectFromWindow(IntPtr h,uint id,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out IAccessible root);
    [DllImport("oleacc")] static extern int AccessibleChildren(IAccessible root,int from,int count,[Out,MarshalAs(UnmanagedType.LPArray,SizeParamIndex=2)]object[] kids,out int got);
    [DllImport("oleacc")] static extern int WindowFromAccessibleObject(IAccessible obj,out IntPtr window);
    sealed class Part {
        public IAccessible Node;
        public Rectangle Box;
        public string Name,Kind;
        public int Id,Role;
        public bool Check(Point origin,IntPtr hwnd){
            int x,y,w,h;
            if(((int)Node.get_accState(Id)&0x20018001)!=0||(int)Node.get_accRole(Id)!=Role)return false;
            IntPtr owner;
            if(WindowFromAccessibleObject(Node,out owner)!=0||owner==IntPtr.Zero||(owner!=hwnd&&GetAncestor(owner,2)!=hwnd))return false;
            Node.accLocation(out x,out y,out w,out h,Id);
            return new Rectangle(x-origin.X,y-origin.Y,w,h)==Box&&(Node.get_accName(Id)??"").Trim()==Name;
        }
    }
    readonly List<Part> elements=new List<Part>();
    readonly List<Part> targets=new List<Part>();
    readonly Stopwatch elapsed=new Stopwatch();
    int visits;Point origin;int sidebar;
    bool ag {get{return product=="Antigravity";}}
    const int Protected=0x20000000,Hidden=0x18000;
    static readonly Regex Approval=new Regex(@"^(Allow once|Allow this time|Only this time|Deny|Reject|Decline|允许一次|仅此一次|仅本次允许|拒绝|本次拒绝)$",RegexOptions.IgnoreCase);
    static readonly Regex Model=new Regex(@"\b(model|gemini|opus|sonnet|haiku|claude|gpt|hunyuan|deepseek|kimi|glm|qwen|mimo|hy[0-9]|doubao|auto|grok|codex|flash|mini|pro|high|medium|low)\b|模型|思考程度|推理强度|自动选择",RegexOptions.IgnoreCase);
    static readonly Regex Sensitive=new Regex(@"(?i)(bearer\s|password\s*[:=]|sk-[a-z0-9_-]{12,}|api[_-]?key\s*[:=]|#pair=|-----BEGIN .*? KEY|access_token=|验证码[:：])");
    void forgetPanel(){targets.Clear();elements.Clear();}
    void Visit(IAccessible node,int id,int depth){
        if(++visits>960||depth>58||elapsed.ElapsedMilliseconds>1600||closed)return;
        try{
            int role=(int)node.get_accRole(id);
            int x,y,w,h;node.accLocation(out x,out y,out w,out h,id);
            var box=new Rectangle(x-origin.X,y-origin.Y,w,h);
            if(depth>8&&w>0&&h>0&&!size.IntersectsWith(box))return;
            int state=(int)node.get_accState(id);
            if((state&Protected)!=0)return;
            if(depth>8&&box.Left>=0&&box.Top>0&&box.Left<25&&box.Width>=160&&box.Width<size.Width*.41&&box.Height>size.Height*.7&&role==20)
                sidebar=Math.Max(sidebar,box.Right);
            if((state&Hidden)==0&&w>=6&&h>=9&&box.Top>=30&&size.Contains(box)&&(role==30||role==41||role==42||role==43||role==46||role==57||role==12||role==34||role==37)){
                string name=(node.get_accName(id)??"").Trim();
                if(!Sensitive.IsMatch(name)&&name.Length<=4000)
                    elements.Add(new Part{Node=node,Id=id,Role=role,Name=name,Box=box});
            }
            if(id!=0||role==41||role==42||role==46||role==30)return;
            int count=Math.Min(node.accChildCount,128),got;if(count<=0)return;
            var children=new object[count];
            if(AccessibleChildren(node,0,count,children,out got)<0)return;
            foreach(var child in children){
                if(visits>960||elapsed.ElapsedMilliseconds>1600||closed)break;
                if(child is int)Visit(node,(int)child,depth+1);
                else if(child is IAccessible)Visit((IAccessible)child,0,depth+1);
            }
        }catch(COMException){}catch(InvalidCastException){}catch(ArgumentException){}catch(NullReferenceException){}
    }
    string ReadVisiblePanel(){
        forgetPanel();
        if(!Active()){lastInput=0;return "inactive";}
        try{
            if(!GetClientRect(chosen.Handle,out size))return "paused";
            origin=Point.Empty;
            if(!ClientToScreen(chosen.Handle,ref origin))return "paused";
            sidebar=0;visits=0;elapsed.Restart();
            Guid id=typeof(IAccessible).GUID;IAccessible root;
            if(AccessibleObjectFromWindow(chosen.Handle,0xfffffffc,ref id,out root)==0&&root!=null)Visit(root,0,0);
            if(!Active()){forgetPanel();return "inactive";}
            var actions=new List<object>();
            Action<Part,string,string> add=(p,kind,caption)=>{
                if(targets.Count>=70||caption.Length>160||targets.Contains(p))return;
                p.Kind=kind;targets.Add(p);
                actions.Add(new{kind=kind,label=caption,id=targets.Count-1});
            };
            if(sidebar==0){
                var nav=elements.FirstOrDefault(e=>e.Name=="New Conversation"||e.Name=="新建任务"||e.Name=="New Task"||e.Name=="新建对话");
                if(nav!=null&&nav.Box.Left<50)sidebar=nav.Box.Right+nav.Box.Left;
            }
            var fields=elements.Where(e=>(e.Role==42||e.Role==46)&&e.Box.Width>size.Width*.32&&e.Box.Bottom>size.Height*.68&&e.Box.Height>=24).ToList();
            var input=fields.OrderByDescending(e=>e.Box.Bottom).FirstOrDefault();
            // Combo boxes, read-only fields and search inputs are not chat composers.
            if(fields.Count==1&&input.Role==42&&((int)input.Node.get_accState(input.Id)&0x41)==0&&
               !Regex.IsMatch(input.Name,@"搜索|查找|筛选|\b(search|filter|find)\b",RegexOptions.IgnoreCase))
                add(input,"input","输入");
            var lines=new List<object>();int chars=0;
            foreach(var p in elements){
                var r=p.Box;string s=p.Name;
                if(s==""||r.Y<32)continue;
                if(sidebar>0&&r.Right<=sidebar+3){
                    if(s=="New Conversation"||s=="新建任务"||s=="New Task"||s=="新建对话")add(p,"new","新建会话");
                    else if(r.Width>sidebar*.56&&r.Bottom<size.Height-55&&
                         (ag?p.Role==30&&r.Y>150&&r.Height>=32:p.Role==43&&r.Y>200&&r.Height>=23&&r.Height<58))
                        add(p,"thread",s);
                    continue;
                }
                if(r.Left<Math.Max(72,sidebar-2))continue;
                if(p.Role==43||p.Role==57||p.Role==12||p.Role==34){
                    if(Approval.IsMatch(s)&&(p.Role==43||p.Role==12))add(p,"approval",s);
                    else if(Model.IsMatch(s)&&s.Length<=130&&r.Width>40&&r.Height>=17&&r.Height<=108){
                        if(r.Top>size.Height*.83&&(p.Role==57||p.Role==43))add(p,"model",s);
                        else if(p.Role==12||p.Role==34||p.Role==43)add(p,"option",s);
                    }
                }
                if(p.Role!=41||chars>28000||lines.Count>=140||r.Y<44||r.Bottom>(input==null?size.Height-60:input.Box.Top)||s.Length==0)continue;
                if(elements.Any(t=>t!=p&&(t.Role==43||t.Role==57||t.Role==12||t.Role==46)&&t.Box.Contains(r)))continue;
                chars+=s.Length;
                lines.Add(new{text=s,side=r.Left>sidebar+(size.Width-sidebar)*.59&&r.Width<size.Width*.4?"right":"left",y=r.Y});
            }
            if(!Active()){forgetPanel();return "inactive";}
            lastShot=clock.ElapsedMilliseconds;
            var payload=new JavaScriptSerializer().Serialize(new{actions=actions,lines=lines,submit=true,partial=visits>960||elapsed.ElapsedMilliseconds>=1600});
            elements.Clear();
            return "panel:"+Convert.ToBase64String(Encoding.UTF8.GetBytes(payload));
        }catch{forgetPanel();return "paused";}
    }
    string SelectVisible(string line){
        try{
            int idx;
            string[] tokens=line.Split(' ');
            if(tokens.Length!=3||!int.TryParse(tokens[1],out idx)||idx<0||idx>=targets.Count||!Active())return "stale";
            Part p=targets[idx];Point start=Point.Empty;
            if(!ClientToScreen(chosen.Handle,ref start)||start!=origin||!p.Check(origin,chosen.Handle))return "stale";
            Rectangle r=p.Box;
            int x=r.Left+r.Width/(p.Kind=="thread"?3:2),y=r.Top+r.Height/2;
            string tap="tap "+(x*10000/size.Width)+" "+(y*10000/size.Height);
            if(p.Kind!="input")return tokens[2]=="tap"?Input(tap,true):"stale";
            if(tokens[2]=="enter")return (((int)p.Node.get_accState(p.Id)&4)!=0)?Input("enter",true):"stale";
            bool submit=tokens[2].StartsWith("submit:",StringComparison.Ordinal);
            string data=submit?tokens[2].Substring(7):tokens[2];
            // A single send is only safe when the very same edit field can be read
            // back. Never combine a desktop draft and a phone message.
            if(submit&&p.Node.get_accValue(p.Id)!="")return "draft";
            if(Input(tap,true)!="ok")return "stale";
            Thread.Sleep(85);
            if(!Active()||!p.Check(origin,chosen.Handle)||((int)p.Node.get_accState(p.Id)&4)==0)return "stale";
            if(submit&&p.Node.get_accValue(p.Id)!="")return "draft";
            string written=Input("text "+data,true);
            if(!submit||written!="ok")return written;
            string expected=new UTF8Encoding(false,true).GetString(Convert.FromBase64String(data));
            for(int i=0;i<6;i++){
                Thread.Sleep(55);
                if(!Active()||!p.Check(origin,chosen.Handle)||((int)p.Node.get_accState(p.Id)&4)==0)return "verify";
                if(p.Node.get_accValue(p.Id)==expected)return Input("enter",true);
            }
            return "verify";
        }catch{return "stale";}finally{forgetPanel();}
    }
}
