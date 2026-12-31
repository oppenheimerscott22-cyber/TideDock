using System;
using System.IO;
namespace AI_Island.Services;
internal static class LinkSession {
    static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake");
    internal static string Link(string file)=>Path.Combine(Home,"Link",file);
    internal static string Device(){
        try{
            if(File.Exists(Path.Combine(Home,"phone.revoked")))return "";
            var a=File.ReadAllText(Path.Combine(Home,"phone.session")).Split(':');
            if(a.Length is <2 or >3||a[1].Length!=64||long.Parse(a[0])<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())return "";
            if(a.Length==3&&a[2]!=Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters","BootId",null)?.ToString())return "";
            return a[1];
        }catch{return "";}
    }
    internal static string Key(){
        try{
            var id=Device();
            var when=File.GetLastWriteTimeUtc(Link("accepted"));
            return id!=""&&when>DateTime.UtcNow.AddHours(-8)&&File.ReadAllText(Link("accepted"))==id?id+"-"+when.Ticks:"";
        }catch{return "";}
    }
    internal static string Connection(){
        var id=Device();
        if(id=="")return "未配对";
        if(Key()!="")return "已连接";
        bool Fresh(string f)=>Valid(f,id,2);
        if(Fresh("request"))return "手机请求连接";
        return Fresh("invite")?"等待手机接受":"已配对";
    }
    internal static void Change(string action){
        Directory.CreateDirectory(Path.GetDirectoryName(Link("accepted"))!);
        var id=Device();
        if(action=="accept"&&(Connection()!="手机请求连接"||File.ReadAllText(Link("request"))!=id))return;
        if(action=="invite"&&Connection()!="已配对")return;
        if(action=="disconnect"){
            foreach(var f in new[]{"agent-native","agent-allow","history-allow","accepted"})File.Delete(Link(f));
            ForgetWindows();
        }
        foreach(var f in new[]{"request","invite"})File.Delete(Link(f));
        if(id!=""&&action=="accept"){
            File.Delete(Link("history-allow"));
            File.WriteAllText(Link("accepted"),id);
        }
        if(id!=""&&action=="invite")File.WriteAllText(Link("invite"),id);
    }
    internal static void ForgetWindows(){
        foreach(var leaf in new[]{"window-allow","window-agy.policy","window-buddycn.policy","window-buddyglobal.policy"})
            File.Delete(Link(leaf));
    }
    internal static bool Valid(string leaf,string id,int minutes){
        try{return id!=""&&File.GetLastWriteTimeUtc(Link(leaf))>DateTime.UtcNow.AddMinutes(-minutes)&&File.ReadAllText(Link(leaf))==id;}catch{return false;}
    }
}
