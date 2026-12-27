using System.Runtime.InteropServices;

namespace TideDock.Native;

// Optional compositor path. Only use a pristine, readable accent slot. No
// change to the client frame, paint functions, hit testing or window alpha.
internal static class ClassicAcrylic {
    [StructLayout(LayoutKind.Sequential)]
    struct Policy {
        public int State,Flags;
        public uint Color;
        public int Animation;
        public readonly bool Empty=>State==0&&Flags==0&&Color==0&&Animation==0;
        public readonly bool Ours=>State==4&&Flags==0&&Color==0x3A232323u&&Animation==0;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Data {public int Attribute;public nint Address;public nuint Size;}
    [DllImport("user32.dll",ExactSpelling=true)]static extern bool GetWindowCompositionAttribute(nint hwnd,ref Data data);
    [DllImport("user32.dll",ExactSpelling=true)]static extern bool SetWindowCompositionAttribute(nint hwnd,ref Data data);
    static bool unavailable;
    static bool Transfer(nint h,bool write,ref Policy policy){
        if(unavailable)return false;
        int bytes=Marshal.SizeOf<Policy>();
        var data=new Data{Attribute=19,Size=(nuint)bytes,Address=Marshal.AllocHGlobal(bytes)};
        try{
            Marshal.StructureToPtr(policy,data.Address,false);
            if(write)return SetWindowCompositionAttribute(h,ref data);
            if(!GetWindowCompositionAttribute(h,ref data)||data.Size!=(nuint)bytes)return false;
            policy=Marshal.PtrToStructure<Policy>(data.Address);return true;
        }catch(EntryPointNotFoundException){unavailable=true;return false;}
        finally{Marshal.FreeHGlobal(data.Address);}
    }
    internal static bool Owned(nint h){
        Policy v=new(){State=-1};
        return Transfer(h,false,ref v)&&v.Ours;
    }
    internal static bool TryApply(nint h){
        Policy before=new(){State=-1};
        if(!Transfer(h,false,ref before)||!before.Empty)return false;
        Policy next=new(){State=4,Color=0x3A232323u};
        if(!Transfer(h,true,ref next))return false;
        Policy after=new(){State=-1};
        if(Transfer(h,false,ref after))return after.Ours;
        Transfer(h,true,ref before);return false;
    }
    internal static void Restore(nint h){
        Policy initial=default;
        if(Owned(h))Transfer(h,true,ref initial);
    }
}
