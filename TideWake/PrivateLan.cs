using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

// NLM GUIDs and vtable order from Windows SDK netlistmgr.h. Do not infer
// "trusted" from an RFC1918 address: hotel Wi-Fi also uses private IPs.
internal sealed record PrivateLan(IPAddress Address,int Prefix,Guid Adapter) {
    internal static bool Private(IPAddress ip)=>ip.GetAddressBytes() is [10,_,_,_] or [172,>=16 and <=31,_,_] or [192,168,_,_];
    internal bool Inside(IPAddress? peer){
        if(peer==null||Prefix is <8 or >30||!Private(Address)||!Private(peer)||peer.Equals(Address))return false;
        var a=Address.GetAddressBytes();var b=peer.GetAddressBytes();
        for(int i=0;i<4;i++){
            int bits=Math.Clamp(Prefix-8*i,0,8);
            if((a[i]>>(8-bits))!=(b[i]>>(8-bits)))return false;
        }
        return true;
    }

    [ComImport,Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface Manager {void Skip0();void Skip1();Connections GetNetworkConnections();}
    [ComImport,Guid("DCB00006-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface Connections {
        void Skip0();
        [PreserveSig] int Next(uint count,[MarshalAs(UnmanagedType.Interface)]out Connection result,out uint got);
    }
    [ComImport,Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface Connection {
        Profile GetNetwork();void Skip1();void Skip2();void Skip3();void Skip4();Guid GetAdapterId();
    }
    [ComImport,Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"),InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface Profile {
        void Skip0();void Skip1();void Skip2();void Skip3();void Skip4();void Skip5();
        void Skip6();void Skip7();void Skip8();void Skip9();void Skip10();int GetCategory();
    }
    [SupportedOSPlatform("windows")]
    internal static HashSet<Guid> Trusted(){
        var allowed=new HashSet<Guid>();var disallowed=new HashSet<Guid>();
        var mgr=(Manager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"),true)!)!;
        try{
            var all=mgr.GetNetworkConnections();
            try{
                while(true){
                    int hr=all.Next(1,out var connection,out var got);
                    if(hr<0)Marshal.ThrowExceptionForHR(hr);
                    if(got!=1)break;
                    try{
                        var profile=connection.GetNetwork();
                        try{(profile.GetCategory()==1?allowed:disallowed).Add(connection.GetAdapterId());}
                        finally{Marshal.ReleaseComObject(profile);}
                    }finally{Marshal.ReleaseComObject(connection);}
                }
            }finally{Marshal.ReleaseComObject(all);}
        }finally{Marshal.ReleaseComObject(mgr);}
        allowed.ExceptWith(disallowed);
        return allowed;
    }
    internal static PrivateLan? Select(){
        if(!OperatingSystem.IsWindows())return null;
        var allowed=Trusted();
        if(allowed.Count==0)return null;
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces().OrderBy(n=>n.Id,StringComparer.Ordinal)){
            if(nic.OperationalStatus!=OperationalStatus.Up||
               nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)||
               !Guid.TryParse(nic.Id,out var id)||!allowed.Contains(id))continue;
            var properties=nic.GetIPProperties();
            foreach(var ip in properties.UnicastAddresses){
                if(ip.Address.AddressFamily==AddressFamily.InterNetwork&&Private(ip.Address)&&ip.PrefixLength is >=8 and <=30)
                    return new(ip.Address,ip.PrefixLength,id);
            }
        }
        return null;
    }
}
