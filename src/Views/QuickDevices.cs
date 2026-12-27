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
            }
        }catch{}
        try{
            if(bt==true){
                var devices=await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected));
                device=devices.FirstOrDefault()?.Name??"";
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
    internal static async Task<string[]> Paired(){
        try{
            var classic=await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true));
            var le=await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
            return classic.Concat(le).Select(x=>x.Name.Trim()).Where(x=>x.Length!=0)
                .Distinct(StringComparer.CurrentCultureIgnoreCase).Order().ToArray();
        }catch{return [];}
    }
}
