using System.Runtime.InteropServices;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;

namespace TideDock.Views;

internal sealed partial class DockSystemZone {
    internal static (int Level,bool Ac,bool Charging) QuickPower(){
        if(!GetSystemPowerStatus(out var p) || p.Flags==255 || (p.Flags&128)!=0 || p.Percent>100)return(-1,false,false);
        return (p.Percent,p.AC==1,(p.Flags&8)!=0);
    }
    // Resolve the current endpoint for each transaction. A device switch
    // while the panel is open must not keep a reference to the old speaker.
    internal static (int Level,bool Muted) QuickAudio(int? level=null,bool? mute=null){
        IDevices? devices=null;IDevice? device=null;object? endpoint=null;
        try{
            devices=(IDevices)new DeviceEnumerator();
            devices.GetDefaultAudioEndpoint(0,1,out device);
            Guid guid=typeof(IVolume).GUID;
            device.Activate(ref guid,1,0,out endpoint);
            var control=(IVolume)endpoint;
            if(level is int value){
                control.SetMasterVolumeLevelScalar(Math.Clamp(value,0,100)/100f,0);
                if(value>0)control.SetMute(false,0);
            }
            if(mute is bool state)control.SetMute(state,0);
            control.GetMasterVolumeLevelScalar(out float actual);
            control.GetMute(out bool muted);
            if(level.HasValue || mute.HasValue)Volatile.Write(ref sampleAfter,0);
            return ((int)Math.Round(actual*100),muted);
        }catch{return (-1,false);}
        finally{Release(endpoint);Release(device);Release(devices);}
    }

    // Only the active embedded panel reported by Windows. No DDC probing,
    // gamma filter, or change to the user's power scheme.
    internal static int QuickBrightness(int? requested=null){
        object? locator=null,services=null,rows=null;
        try{
            locator=Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator",true)!);
            services=((dynamic)locator!).ConnectServer(".", @"root\wmi");
            string name=requested.HasValue?"WmiMonitorBrightnessMethods":"WmiMonitorBrightness";
            rows=((dynamic)services).ExecQuery("SELECT * FROM "+name+" WHERE Active = TRUE");
            foreach(dynamic row in (System.Collections.IEnumerable)rows){
                try{
                    if(requested is not int value)return Convert.ToInt32(row.Properties_.Item("CurrentBrightness").Value);
                    dynamic input=row.Methods_.Item("WmiSetBrightness").InParameters.SpawnInstance_();
                    try{
                        input.Properties_.Item("Timeout").Value=0;
                        input.Properties_.Item("Brightness").Value=(byte)Math.Clamp(value,0,100);
                        dynamic result=row.ExecMethod_("WmiSetBrightness",input);
                        try{return Convert.ToInt32(result.Properties_.Item("ReturnValue").Value)==0?value:-1;}
                        finally{Release((object)result);}
                    }finally{Release((object)input);}
                }finally{Release((object)row);}
            }
        }catch{}
        finally{Release(rows);Release(services);Release(locator);}
        return -1;
    }
}

internal static class QuickDevices {
    [ComImport,Guid("DB3AFBFB-08E6-46C6-AA70-BF9A34C30AB7"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IRadioManager {
        void IsRMSupported(out uint supported);
        void GetUIRadioInstances(out nint radios);
        void GetSystemRadioState(out int enabled,out int hardware,out int reason);
        void SetSystemRadioState(int enabled);
    }
    // Airplane mode is the inverse of the system-wide radio switch.
    // Do not fake it by disabling all individual adapters.
    internal static bool? Airplane(bool? desired=null){
        object? api=null;
        try{
            api=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("581333F6-28DB-41BE-BC7A-FF201F12F3F6"),true)!);
            var m=(IRadioManager)api!;
            m.IsRMSupported(out var ok);
            if(ok!=1)return null;
            m.GetSystemRadioState(out var on,out _,out _);
            if(on is not (0 or 1))return null;
            if(desired is bool airplane && airplane!=(on==0)){
                m.SetSystemRadioState(airplane?0:1);
                m.GetSystemRadioState(out on,out _,out _);
            }
            return on==0;
        }catch{return null;}
        finally{if(api!=null && Marshal.IsComObject(api))Marshal.ReleaseComObject(api);}
    }
    internal sealed record State(bool? Wifi,bool? Bluetooth,string Network,string Device);
    static Radio? Find(IEnumerable<Radio> radios,RadioKind kind)=>radios
        .Where(r=>r.Kind==kind && r.State is RadioState.On or RadioState.Off)
        .OrderByDescending(r=>r.State==RadioState.On).FirstOrDefault();

    internal static async Task<State> Read(){
        bool? wifi=null,bt=null;string network="",device="";
        try{
            var list=await Radio.GetRadiosAsync();
            if(Find(list,RadioKind.WiFi) is {} w)wifi=w.State==RadioState.On;
            if(Find(list,RadioKind.Bluetooth) is {} b)bt=b.State==RadioState.On;
        }catch{}
        try{
            if(wifi==true){
                var profile=NetworkInformation.GetConnectionProfiles().FirstOrDefault(p=>p.IsWlanConnectionProfile &&
                    p.GetNetworkConnectivityLevel()!=NetworkConnectivityLevel.None);
                network=profile?.ProfileName??"";
                try{network=profile?.WlanConnectionProfileDetails?.GetConnectedSsid()??network;}catch{}
            }
        }catch{}
        try{
            if(bt==true){
                var devices=await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
                device=devices.FirstOrDefault()?.Name??"";
                if(device==""){
                    var le=await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
                    device=le.FirstOrDefault()?.Name??"";
                }
            }
        }catch{}
        return new(wifi,bt,network,device);
    }
    // Only called by a click, not by opening the card.
    internal static async Task<bool> RadioSwitch(RadioKind kind,bool wanted){
        try{
            if(await Radio.RequestAccessAsync()!=RadioAccessStatus.Allowed)return false;
            var radio=Find(await Radio.GetRadiosAsync(),kind);
            if(radio==null)return false;
            var state=wanted?RadioState.On:RadioState.Off;
            if(radio.State==state)return true;
            if(await radio.SetStateAsync(state)!=RadioAccessStatus.Allowed)return false;
            for(int n=0;n<15 && radio.State!=state;n++)await Task.Delay(100);
            return radio.State==state;
        }catch{return false;}
    }
    internal sealed record Peer(DeviceInformation Info,bool Connected,string? Audio);
    internal static async Task<Peer[]> BluetoothList(bool paired){
        const string container="System.Devices.Aep.ContainerId",connected="System.Devices.Aep.IsConnected";
        string[] props=[container,connected,"System.Devices.Aep.DeviceAddress"];
        async Task<DeviceInformation[]> Find(string query){
            try{return (await DeviceInformation.FindAllAsync(query,props,DeviceInformationKind.AssociationEndpoint)).ToArray();}
            catch{return [];}
        }
        var classic=Find(BluetoothDevice.GetDeviceSelectorFromPairingState(paired));
        var le=Find(BluetoothLEDevice.GetDeviceSelectorFromPairingState(paired));
        var audio=new Dictionary<Guid,string>();
        if(paired)try{
            const string key="System.Devices.ContainerId";
            var endpoints=await DeviceInformation.FindAllAsync("System.Devices.InterfaceClassGuid:=\"{E6327CAD-DCEC-4949-AE8A-991E976A79D2}\"",new[]{key},DeviceInformationKind.DeviceInterface);
            foreach(var e in endpoints){
                if(!e.Properties.TryGetValue(key,out var value)||value is not Guid g||g==Guid.Empty)continue;
                int start=e.Id.IndexOf("{0.0.0.",StringComparison.OrdinalIgnoreCase),end=e.Id.IndexOf('#',Math.Max(0,start));
                if(start>=0&&end>start)audio.TryAdd(g,e.Id[start..end]);
            }
        }catch{}
        if(paired)try{
            const string key="System.Devices.ContainerId";
            var filters=await DeviceInformation.FindAllAsync("System.Devices.InterfaceClassGuid:=\"{6994AD04-93EF-11D0-A3CC-00A0C9223196}\"",new[]{key},DeviceInformationKind.DeviceInterface);
            foreach(var filter in filters){
                if(!filter.Id.StartsWith(@"\\?\BTHENUM#{0000110b-",StringComparison.OrdinalIgnoreCase)||!filter.Id.EndsWith(@"\SRC",StringComparison.OrdinalIgnoreCase))continue;
                if(filter.Properties.TryGetValue(key,out var raw)&&raw is Guid g&&g!=Guid.Empty)audio.TryAdd(g,filter.Id);
            }
        }catch{}
        var peers=(await classic).Concat(await le).Where(x=>!string.IsNullOrWhiteSpace(x.Name)&&(paired||x.Pairing.CanPair))
            .GroupBy(x=>x.Properties.TryGetValue(container,out var val)&&val is Guid g&&g!=Guid.Empty?g.ToString():x.Id)
            .Select(group=>{
                bool active=group.Any(x=>x.Properties.TryGetValue(connected,out var val)&&val is true);
                Guid.TryParse(group.Key,out var g);
                var info=group.FirstOrDefault(x=>x.Id.StartsWith("Bluetooth#",StringComparison.OrdinalIgnoreCase))??group.First();
                string? path=audio.GetValueOrDefault(g);
                if(path!=null&&info.Properties.TryGetValue("System.Devices.Aep.DeviceAddress",out var addr)&&addr is string mac)
                    path+="|"+mac.Replace(":","").Replace("-","");
                return new Peer(info,active,path);
            }).OrderByDescending(x=>x.Connected).ThenByDescending(x=>x.Audio!=null).ThenBy(x=>x.Info.Name).ToArray();
        // Collapse only paired, non-audio duplicates. Never merge independent pairing targets.
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return peers.Where(p=>!paired||p.Audio!=null||seen.Add(p.Info.Name.Trim())).ToArray();
    }
}

internal sealed partial class DockSystemZone {
    [ComImport,Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITopology {
        void GetConnectorCount(out uint n);
        void GetConnector(uint index,out IConnector connector);
    }
    [ComImport,Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IConnector {
        void Type();void Flow();void Connect();void Disconnect();void IsConnected();void ConnectedTo();void ConnectorId();
        void GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)]out string id);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct AudioRequest { public Guid Set;public uint Id,Flags; }
    [ComImport,Guid("28F54685-06FD-11D2-B27A-00A0C9223196"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioKs {
        [PreserveSig]int KsProperty(ref AudioRequest request,uint length,nint data,uint bytes,out uint returned);
    }
    [DllImport("BluetoothApis.dll")]static extern nint BluetoothFindFirstRadio(ref int size,out Microsoft.Win32.SafeHandles.SafeFileHandle radio);
    [DllImport("BluetoothApis.dll")]static extern bool BluetoothFindRadioClose(nint find);
    [DllImport("kernel32.dll")]static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle handle,uint code,ref ulong address,int size,nint output,int length,out uint bytes,nint overlap);
    internal static bool BluetoothAudio(string endpoint,bool disconnect){
        var parts=endpoint.Split('|');endpoint=parts[0];
        if(disconnect&&parts.Length==2&&parts[1].Length==12&&ulong.TryParse(parts[1],System.Globalization.NumberStyles.HexNumber,null,out ulong addr)&&addr!=0){
            int size=4;
            var search=BluetoothFindFirstRadio(ref size,out var radio);
            if(search!=0)try{using(radio)if(DeviceIoControl(radio,0x41000c,ref addr,8,0,0,out _,0))return true;}
            finally{BluetoothFindRadioClose(search);}
        }
        IDevices? devices=null;IDevice? render=null,adapter=null;IConnector? connector=null;
        object? topology=null,control=null;
        try{
            devices=(IDevices)new DeviceEnumerator();
            if(endpoint.StartsWith(@"\\?\BTHENUM#",StringComparison.OrdinalIgnoreCase)){
                devices.GetDevice("{2}."+endpoint.ToLowerInvariant(),out adapter);
            }else{
            devices.GetDevice(endpoint,out render);
            var iid=typeof(ITopology).GUID;
            render.Activate(ref iid,1,0,out topology);
            ((ITopology)topology).GetConnector(0,out connector);
            connector.GetDeviceIdConnectedTo(out var id);
            devices.GetDevice(id,out adapter);
            }
            var ks=typeof(IAudioKs).GUID;
            adapter.Activate(ref ks,1,0,out control);
            var request=new AudioRequest{Set=new Guid("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D"),Id=disconnect?1u:0u,Flags=1};
            return ((IAudioKs)control).KsProperty(ref request,(uint)Marshal.SizeOf<AudioRequest>(),0,0,out _)>=0;
        }catch{return false;}
        finally{Release(control);Release(adapter);Release(connector);Release(topology);Release(render);Release(devices);}
    }
}
