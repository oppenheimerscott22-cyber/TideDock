using System.Runtime.InteropServices;
using Windows.Networking.Connectivity;

namespace TideDock.Services;

// The dock shows the local connection, not the VPN's current default route.
internal readonly record struct NetworkLink(string Icon,string Name)
{
    internal const string Ethernet="\uE839";
    const string Globe="\uE774";

    // One process-wide status signal, not one subscription per monitor.
    // The callback only invalidates the cache. Enumeration stays on the
    // shared read worker and the timeout also covers missed notifications.
    static long nextCheck;
    static readonly int pollMs;
    static NetworkLink(){
        try {
            NetworkInformation.NetworkStatusChanged+=_=>Volatile.Write(ref nextCheck,0);
            pollMs=3000;
        }catch{pollMs=1600;}
    }
    internal static void Invalidate()=>Volatile.Write(ref nextCheck,0);
    internal static bool Due=>Environment.TickCount64>=Volatile.Read(ref nextCheck);

    // Windows SDK netioapi.h: MIB_IF_ROW2 (x64). GetIfEntry2 writes the entire
    // structure including counters; expose only the fields used here.
    [StructLayout(LayoutKind.Explicit,Size=1352)]
    struct IfRow {
        [FieldOffset(0)] internal ulong Luid;
        [FieldOffset(1128)] internal uint Type;
        [FieldOffset(1152)] internal byte Flags;
        [FieldOffset(1156)] internal uint OperStatus;
        [FieldOffset(1164)] internal uint MediaConnectState;
    }
    [DllImport("iphlpapi.dll")] static extern uint ConvertInterfaceGuidToLuid(in Guid id,out ulong luid);
    [DllImport("iphlpapi.dll")] static extern uint GetIfEntry2(ref IfRow row);

    static bool Wired(NetworkAdapter? adapter){
        if(adapter?.IanaInterfaceType!=6)return false;
        var row=new IfRow();
        const int hardware=1,filter=2,disconnected=16;
        return ConvertInterfaceGuidToLuid(adapter.NetworkAdapterId,out row.Luid)==0 &&
            GetIfEntry2(ref row)==0 && row.Type==6 && row.OperStatus==1 && row.MediaConnectState==1 &&
            (row.Flags&(hardware|filter|disconnected))==hardware;
    }

    internal static NetworkLink Read(){
        Volatile.Write(ref nextCheck,Environment.TickCount64+pollMs);
        var primary=NetworkInformation.GetInternetConnectionProfile();
        ConnectionProfile? wifi=null,ethernet=null;
        // An associated WLAN is intentional even if Ethernet or a VPN owns the route.
        void Consider(ConnectionProfile p){
            try{
                var level=p.GetNetworkConnectivityLevel();
                if(level==NetworkConnectivityLevel.None)return;
                if(p.IsWlanConnectionProfile){
                    if(wifi==null||level==NetworkConnectivityLevel.InternetAccess)wifi=p;
                }else if(Wired(p.NetworkAdapter)&&(ethernet==null||level==NetworkConnectivityLevel.InternetAccess))ethernet=p;
            }catch{ /* An adapter can disappear during enumeration. */ }
        }
        if(primary!=null)Consider(primary);
        foreach(var p in NetworkInformation.GetConnectionProfiles())Consider(p);
        var current=wifi??ethernet??primary;
        var access=current?.GetNetworkConnectivityLevel()??NetworkConnectivityLevel.None;
        if(access==NetworkConnectivityLevel.None)return new(Globe,"未连接网络");
        var suffix=access==NetworkConnectivityLevel.InternetAccess?"":" · 连接受限";
        if(wifi==null&&ethernet!=null)return new(Ethernet,"有线网络"+suffix);
        if(wifi==null)return new(Globe,"网络"+suffix);
        byte? bars=null;
        try{bars=wifi.GetSignalBars();}catch{}
        string icon=bars switch { <=1=>"\uE872",2=>"\uE873",3=>"\uE874",_=>"\uE701" };
        return new(icon,"无线网络"+(bars.HasValue?" · 信号 "+bars+"/5":"")+suffix);
    }
}
