using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace AI_Island.Services;

// Managed UIA's Invoke()/Toggle() ask Windows to focus the target first,
// even on an iconic WS_EX_NOACTIVATE window. Use a private CUIAutomation8
// client, never change the user's focus or any process-wide accessibility
// option. Bind the new client to the *same* element, not just its name.
internal static partial class QuietPattern {
    static readonly Guid Automation8=new("e22ad333-b25f-460c-83d0-0581107395c9");
    static readonly Guid Client2=new("34723aff-0c9d-49d0-9896-7ab52df8cd8a");
    static readonly Guid Toggle=new("94cf8058-9b8d-4ab9-8bfd-4cd0a33c8c70");
    static readonly Guid Invoke=new("fb377fbe-8ea6-46d5-9c73-6499642d3059");
    [DllImport("ole32.dll",ExactSpelling=true)]
    static extern int CoCreateInstance(in Guid cls,nint outer,uint context,in Guid iid,out nint value);
    // Windows SDK UIAutomationClient.h: IUIAutomation2, IUIAutomationElement,
    // IUIAutomation{Toggle,Invoke}Pattern. Built-in COM ABI, no external DLL.
    static T Method<T>(nint self,int index) where T:Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self),index*IntPtr.Size));
    delegate int Put(nint self,int value);
    delegate int Get(nint self,out int value);
    delegate int FromHandle(nint self,nint hwnd,out nint root);
    delegate int Equal(nint self,int prop,[MarshalAs(UnmanagedType.Struct)]object value,out nint condition);
    delegate int First(nint self,int scope,nint condition,out nint element);
    delegate int Id(nint self,[MarshalAs(UnmanagedType.SafeArray,SafeArraySubType=VarEnum.VT_I4)]out int[] runtime);
    delegate int Pattern(nint self,int pattern,in Guid iid,out nint result);
    delegate int Act(nint self);
    static void Release(nint ptr){if(ptr!=0)Marshal.Release(ptr);}
    internal static bool Send(nint hwnd,AutomationElement target,ToggleState? expected,Func<bool> current){
        nint client=0,root=0,filter=0,element=0,action=0;
        try{
            int[] runtime=target.GetRuntimeId();
            if(runtime.Length is <2 or >128 || CoCreateInstance(Automation8,0,1,Client2,out client)<0 || client==0)return false;
            if(Method<Put>(client,59)(client,0)<0 || Method<Get>(client,58)(client,out int autoFocus)<0 || autoFocus!=0)return false;
            Method<Put>(client,61)(client,500); // ConnectionTimeout
            Method<Put>(client,63)(client,800); // TransactionTimeout
            if(Method<FromHandle>(client,6)(client,hwnd,out root)<0 || root==0 ||
                Method<Equal>(client,23)(client,AutomationElement.RuntimeIdProperty.Id,runtime,out filter)<0 || filter==0 ||
                Method<First>(root,5)(root,(int)TreeScope.Descendants,filter,out element)<0 || element==0 ||
                Method<Id>(element,4)(element,out var check)<0 || !runtime.SequenceEqual(check) ||
                Method<Get>(element,20)(element,out int pid)<0 || pid!=target.Current.ProcessId)return false;
            var pattern=Method<Pattern>(element,14);
            if(expected is {} state){
                if(pattern(element,TogglePattern.Pattern.Id,Toggle,out action)<0 || action==0 ||
                    Method<Get>(action,4)(action,out int value)<0 || value!=(int)state)return false;
            }else if(pattern(element,InvokePattern.Pattern.Id,Invoke,out action)<0 || action==0)return false;
            // From here on a timeout is uncertain: no retries, no local write.
            return current() && Method<Act>(action,3)(action)>=0;
        }finally{
            Release(action);Release(element);Release(filter);Release(root);Release(client);
        }
    }
}
