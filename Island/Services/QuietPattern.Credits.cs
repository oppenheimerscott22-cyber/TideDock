using System.Runtime.InteropServices;

namespace AI_Island.Services;

// Independent UIA3 client with short RPC timeouts, used only in the one-shot reader.
// UIAutomationClient.h: IUIAutomation2, IUIAutomationElement, IUIAutomationElementArray.
internal static partial class QuietPattern
{
    [DllImport("user32.dll")] static extern bool EnumChildWindows(nint parent,ChildProc callback,nint value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(nint hwnd,System.Text.StringBuilder name,int size);
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(nint hwnd,uint id,in Guid iid,out nint accessible);
    delegate bool ChildProc(nint hwnd,nint value);
    // After a long idle, Chromium sometimes exposes just the top-level frame.
    // Request the standard accessibility provider of the already-visible renderer.
    static List<nint> Renderers(nint target){
        var children=new List<nint>();
        EnumChildWindows(target,(h,_)=>{
            var cls=new System.Text.StringBuilder(64);
            if(GetClassName(h,cls,64)>0 && cls.ToString()=="Chrome_RenderWidgetHostHWND")children.Add(h);
            return children.Count<4;
        },0);
        var iid=new Guid("618736e0-3c3d-11cf-810c-00aa00389b71");
        foreach(var child in children){
            if(AccessibleObjectFromWindow(child,0xfffffffc,iid,out var obj)>=0)Release(obj);
        }
        return children;
    }
    delegate int Nth(nint self,int index,out nint element);
    delegate int Bstr(nint self,[MarshalAs(UnmanagedType.BStr)]out string text);
    delegate int Both(nint self,nint left,nint right,out nint condition);
    delegate int PropertyEx(nint self,int property,[MarshalAs(UnmanagedType.Struct)]object value,int flags,out nint condition);
    delegate int Walk(nint self,nint from,out nint parent);
    delegate int Walker(nint self,out nint result);
    const int UIName=30005,UIType=30003,ButtonType=50000,MenuItemType=50011,TextType=50020,PaneType=50033;
    static string NameOf(nint node,int property=23) =>
        node!=0 && Method<Bstr>(node,property)(node,out var s)>=0?s??"":"";

    internal static BuddySettings.Balance? Credits(nint[] windows,string nickname,Func<bool> live){
        nint api=0;
        List<nint> refs=[];
        nint Hold(nint value){if(value!=0)refs.Add(value);return value;}
        try{
            if(CoCreateInstance(Automation8,0,1,Client2,out api)<0 || api==0)return null;
            if(Method<Put>(api,61)(api,500)<0 || Method<Put>(api,63)(api,750)<0)return null;
            nint Eq(int key,object value)=>Method<Equal>(api,23)(api,key,value,out var result)<0?0:Hold(result);
            nint Filter(int type,string name){
                var ty=Eq(UIType,type);var key=Eq(UIName,name);
                return ty==0 || key==0 || Method<Both>(api,25)(api,ty,key,out var both)<0?0:Hold(both);
            }
            nint Search(nint root,nint condition,bool all=false){
                if(root==0 || condition==0 || !live())return 0;
                return Method<First>(root,all?6:5)(root,4,condition,out var item)<0?0:Hold(item);
            }
            bool HasIdentity(nint root){
                nint hit=Search(root,Filter(MenuItemType,nickname+" "+nickname));
                if(hit==0)hit=Search(root,Filter(MenuItemType,nickname));
                return hit!=0 && NameOf(hit,29).StartsWith("wb-popover-trigger",StringComparison.Ordinal);
            }
            BuddySettings.Balance? ReadMenu(nint root){
                // Some Electron builds expose the balance as the accessible name of
                // a single button but no longer expose its text children to UIA3.
                // Filter in the provider, then require the complete official row.
                BuddySettings.Balance? FromButton(string title){
                    var type=Eq(UIType,ButtonType);
                    if(type==0 || Method<PropertyEx>(api,24)(api,UIName,title,2,out var part)<0 ||
                        Hold(part)==0 || Method<Both>(api,25)(api,type,part,out var filter)<0)return null;
                    var button=Search(root,Hold(filter));
                    if(button==0)return null;
                    var balance=BuddySettings.FromMenu(NameOf(button));
                    BuddySettings.Trace("UIA3 direct menu parsed="+(balance!=null));
                    return balance;
                }
                if((FromButton("积分余额")??FromButton("Credit balance")) is {} entry)return entry;
                var label=Search(root,Filter(TextType,"积分余额"));
                if(label==0)label=Search(root,Filter(TextType,"Credit balance"));
                if(label==0)label=Search(root,Filter(ButtonType,"刷新"));
                if(label==0)label=Search(root,Filter(ButtonType,"Refresh"));
                if(label==0)return null;
                if(Method<Walker>(api,14)(api,out var walker)<0 || Hold(walker)==0)return null;
                nint node=label;
                for(int step=0;step<3 && live();step++){
                    if(Method<Walk>(walker,3)(walker,node,out var parent)<0 || Hold(parent)==0)break;
                    if(Method<Get>(parent,21)(parent,out var type)<0)break;
                    if(type!=ButtonType){node=parent;continue;}
                    var answer=BuddySettings.FromMenu(NameOf(parent));
                    // Some Chromium builds put the amount in the adjacent text control
                    // rather than the button name. Require the official refresh control.
                    if(answer==null && NameOf(label) is "积分余额" or "Credit balance" &&
                        Search(parent,Filter(ButtonType,"刷新"))!=0 &&
                        Method<Walk>(walker,6)(walker,label,out var sibling)>=0 && Hold(sibling)!=0 &&
                        Method<Get>(sibling,21)(sibling,out int siblingType)>=0 && siblingType==TextType)
                        answer=BuddySettings.FromAdjacent(NameOf(sibling));
                    BuddySettings.Trace("UIA3 menu button parsed="+(answer!=null));
                    return answer;
                }
                BuddySettings.Trace("UIA3 balance label without expected button");
                return null;
            }
            nint ReadPane(nint root){
                if(Search(root,Filter(ButtonType,"Close settings"))==0 &&
                   Search(root,Filter(ButtonType,"关闭设置"))==0)return 0;
                return Search(root,Filter(PaneType,"credits-usage"));
            }
            nint main=0,mainWindow=0,panel=0;
            var front=AI_Island.Native.Win32.GetForegroundWindow();
            foreach(var h in windows.OrderByDescending(h=>h==front)){
                if(!live() || Method<FromHandle>(api,6)(api,h,out var raw)<0 || raw==0)continue;
                var root=Hold(raw);
                if(HasIdentity(root)){
                    if(main!=0)return null;
                    main=root;mainWindow=h;
                    if(h==front && ReadMenu(root) is {} quick && HasIdentity(root))return quick;
                    continue;
                }
                if(windows.Length<2)continue;
                var page=ReadPane(root);
                if(page==0 && h==front && live()){
                    var frames=Renderers(h);
                    BuddySettings.Trace("UIA3 reader frames="+frames.Count);
                    foreach(var f in frames){
                        if(!live() || Method<FromHandle>(api,6)(api,f,out var embedded)<0 || Hold(embedded)==0)continue;
                        page=ReadPane(embedded);
                        if(page!=0)break;
                    }
                }
                if(page==0)continue;
                if(panel!=0)return null;
                panel=page;
            }
            BuddySettings.Trace("UIA3 account="+(main!=0)+" credits="+(panel!=0)+" focused="+(mainWindow==front));
            if(main==0 || !live())return null;
            if(panel==0)return mainWindow!=front && ReadMenu(main) is {} result && HasIdentity(main)?result:null;
            // Read text only under the official credit pane; never request the main document's text.
            var items=Search(panel,Eq(UIType,TextType),true);
            if(items==0 || Method<Get>(items,3)(items,out var count)<0)return null;
            List<string> labels=[];
            for(int i=0;i<Math.Min(120,count) && live();i++){
                if(Method<Nth>(items,4)(items,i,out var label)<0 || Hold(label)==0)return null;
                labels.Add(NameOf(label).Trim());
            }
            var info=BuddySettings.ParsePage(labels.ToArray());
            BuddySettings.Trace("UIA3 fields="+labels.Count+" parsed="+(info!=null));
            // An empty label travels only between the private reader and its parent. It requests
            // another bounded read while the official pane is loading, never a zero balance.
            return live() && HasIdentity(main)?info??new BuddySettings.Balance(""):null;
        }finally{
            for(int i=refs.Count-1;i>=0;i--)Release(refs[i]);
            Release(api);
        }
    }
}
