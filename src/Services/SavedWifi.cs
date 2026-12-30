using System.Runtime.InteropServices;
using System.Text;

namespace TideDock.Services;

internal static class SavedWifi {
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Entry {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Profile;
        public uint Length;
        [MarshalAs(UnmanagedType.ByValArray,SizeConst=32)] public byte[] Ssid;
        public uint Type,Count,Connectable,Reason,PhyCount;
        [MarshalAs(UnmanagedType.ByValArray,SizeConst=8)] public uint[] Phys;
        public uint More,Signal,Secure,Auth,Cipher,Flags,Reserved;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Request {
        public int Mode;
        public string Profile;
        public nint Ssid,Bssids;
        public uint Type,Flags;
    }
    [DllImport("wlanapi")] static extern uint WlanOpenHandle(uint version,nint reserved,out uint negotiated,out nint handle);
    [DllImport("wlanapi")] static extern uint WlanCloseHandle(nint handle,nint reserved);
    [DllImport("wlanapi")] static extern void WlanFreeMemory(nint memory);
    [DllImport("wlanapi")] static extern uint WlanGetAvailableNetworkList(nint handle,ref Guid id,uint flags,nint reserved,out nint list);
    [DllImport("wlanapi")] static extern uint WlanConnect(nint handle,ref Guid id,ref Request request,nint reserved);
    [DllImport("wlanapi")] static extern uint WlanQueryInterface(nint handle,ref Guid id,int opcode,nint reserved,out uint size,out nint data,nint type);

    public static Dictionary<(string,bool),string> Profiles(Guid id){
        var result=new Dictionary<(string,bool),string>();
        if(WlanOpenHandle(2,0,out _,out var h)!=0)return result;
        try{
            if(WlanGetAvailableNetworkList(h,ref id,0,0,out var list)!=0)return result;
            try{
                int count=Marshal.ReadInt32(list);
                for(int i=0;i<count;i++){
                    var e=Marshal.PtrToStructure<Entry>(list+8+i*Marshal.SizeOf<Entry>());
                    if(e.Type!=1 || e.Length is 0 or >32 || (e.Flags&2)==0 || string.IsNullOrEmpty(e.Profile))continue;
                    var name=Encoding.UTF8.GetString(e.Ssid,0,(int)e.Length);
                    if(!name.Contains('\uFFFD'))result.TryAdd((name,e.Secure!=0),e.Profile);
                }
            }finally{WlanFreeMemory(list);}
        }finally{WlanCloseHandle(h,0);}
        return result;
    }
    // A successful WlanConnect only means queued. Check the actual interface and profile.
    public static async Task<bool> Connect(Guid id,string profile){
        if(WlanOpenHandle(2,0,out _,out var h)!=0)return false;
        try{
            var request=new Request{Profile=profile,Type=1};
            if(WlanConnect(h,ref id,ref request,0)!=0)return false;
            for(int i=0;i<32;i++){
                await Task.Delay(250).ConfigureAwait(false);
                if(WlanQueryInterface(h,ref id,7,0,out var size,out var data,0)!=0)continue;
                try{
                    if(size>=520 && Marshal.ReadInt32(data)==1)
                        return Marshal.PtrToStringUni(data+8)==profile;
                }finally{WlanFreeMemory(data);}
            }
            return false;
        }finally{WlanCloseHandle(h,0);}
    }
}
