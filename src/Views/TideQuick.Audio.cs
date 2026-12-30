using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;

namespace TideDock.Views;

internal sealed partial class TideQuick {
    StackPanel? outputs;
    bool audioBusy;
    long audioDue;
    string? lastOutputs;
    void AudioPage(){
        var page=Subpage("声音输出");
        outputs=new StackPanel();
        var loading=Text("正在查找输出设备…");loading.Foreground=tone[4];outputs.Children.Add(loading);
        page.Children.Add(new ScrollViewer{Content=outputs,Height=268,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        Item(page,"\uE713","更多声音设置",()=>Settings("sound"),4);
        lastOutputs=null;audioDue=0;UpdateOutputs();
    }
    async void UpdateOutputs(){
        if(outputs is not {} list || audioBusy || Environment.TickCount64<audioDue)return;
        audioBusy=true;
        try{
            var result=await Task.Run(async ()=>{
                var devices=await DeviceInformation.FindAllAsync(DeviceClass.AudioRender);
                var current=MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default);
                return devices.Where(d=>d.IsEnabled && Endpoint(d.Id)!=null)
                    .Select(d=>(d.Id,d.Name,Chosen:string.Equals(d.Id,current,StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(d=>d.Name).ToArray();
            });
            if(list!=outputs||!Live)return;
            var key=string.Join("|",result.Select(d=>d.Id+d.Name+d.Chosen));
            if(lastOutputs==key)return;
            list.Children.Clear();
            if(result.Length==0){
                var empty=Text("没有可用的声音输出设备");empty.Foreground=tone[4];list.Children.Add(empty);
            }
            foreach(var d in result){
                var line=new Grid{Width=266};
                var mark=Icon(d.Chosen?"\uE73E":"\uE767",16);
                mark.HorizontalAlignment=HorizontalAlignment.Left;line.Children.Add(mark);
                var label=Text(d.Name,14);label.TextAlignment=TextAlignment.Left;
                label.Margin=new(31,0,0,0);line.Children.Add(label);
                var button=Button(line,d.Name+(d.Chosen?"，当前输出":""),()=>SwitchOutput(d.Id),tone[4]);
                button.ToolTip=d.Name;button.Height=46;button.Margin=new(0,4,0,0);
                if(d.Chosen){button.Background=Back;button.BorderBrush=Edge;button.BorderThickness=new(1);}
                list.Children.Add(button);
            }
            lastOutputs=key;
        }catch{if(outputs==list && Live && lastOutputs==null)Note("读取失败，请打开更多声音设置");}
        finally{audioBusy=false;audioDue=outputs==list?Environment.TickCount64+1200:0;}
    }
    static string? Endpoint(string id){
        int start=id.IndexOf("{0.0.0.",StringComparison.OrdinalIgnoreCase);
        int end=id.LastIndexOf("#{",StringComparison.Ordinal);
        return start>=0 && end>start?id[start..end]:null;
    }
    async void SwitchOutput(string id){
        if(outputs is not {} list || changing || Endpoint(id) is not {} endpoint)return;
        changing=true;list.IsEnabled=false;
        try{
            await Task.Run(()=>{
                object obj=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9"),true)!)!;
                try{
                    var policy=(IOutputPolicy)obj;
                    policy.SetDefaultEndpoint(endpoint,0);
                    policy.SetDefaultEndpoint(endpoint,1);
                }finally{Marshal.ReleaseComObject(obj);}
            });
        }catch{if(Live && outputs==list)Note("切换失败，请检查设备连接或打开更多声音设置");}
        finally{
            changing=false;list.IsEnabled=true;nextRefresh=audioDue=0;
            if(Live && outputs==list)UpdateOutputs();
        }
    }
    // IPolicyConfig: change normal playback, leave a dedicated communications endpoint intact.
    [ComImport,Guid("F8679F50-850A-41CF-9C72-430F290290C8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IOutputPolicy {
        void GetMixFormat();void GetDeviceFormat();void ResetDeviceFormat();void SetDeviceFormat();
        void GetProcessingPeriod();void SetProcessingPeriod();void GetShareMode();void SetShareMode();
        void GetPropertyValue();void SetPropertyValue();
        void SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)]string endpoint,int role);
    }
}
