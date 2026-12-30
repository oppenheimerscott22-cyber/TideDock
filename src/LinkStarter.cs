using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Tide.Desktop;

// Both the settings button and the login path use one per-user starter. It
// does not need PowerShell, a Windows service, elevation or a startup task.
internal static class LinkStarter {
    static bool Running(string exe){
        foreach(var p in Process.GetProcessesByName("TideWake")){
            using(p)try{
                if(!p.HasExited&&string.Equals(p.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase))return true;
            }catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
        }
        return false;
    }
    static void Package(ProcessStartInfo info,string variable,string family){
        info.Environment.Remove(variable);
        try{
            var pm=new Windows.Management.Deployment.PackageManager();
            foreach(var package in pm.FindPackagesForUser("",family)){
                if(package.IsResourcePackage||package.IsFramework)continue;
                string path=package.InstalledLocation.Path;
                if(Directory.Exists(path)){info.Environment[variable]=path;break;}
            }
        }catch(Exception e)when(e is not OutOfMemoryException){ /* optional Store app */ }
    }
    internal static Task StartAsync(string home,bool fromLogin,CancellationToken ct=default)=>Task.Run(async ()=>{
        var folder=Path.Combine(home,"app");
        var exe=Path.Combine(folder,"TideWake.exe");
        bool Enabled()=>!fromLogin||File.Exists(Path.Combine(home,"restore.enabled"));
        if(!Enabled()||Running(exe))return;
        if(!File.Exists(exe))throw new FileNotFoundException("请安装含互联组件的潮汐桌面。");
        foreach(var path in new[]{home,folder,exe})
            if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException("互联目录异常。");
        var file=Path.Combine(home,"service.starting");
        if(new FileInfo(file).LinkTarget!=null)throw new InvalidDataException();
        FileStream? guard=null;
        for(int i=0;i<30;i++){
            ct.ThrowIfCancellationRequested();
            try{guard=new FileStream(file,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);break;}
            catch(IOException){if(Running(exe))return;await Task.Delay(100,ct).ConfigureAwait(false);}
        }
        if(guard==null)throw new IOException("服务正在启动。");
        using(guard){
            if(!Enabled()||Running(exe))return;
            var start=new ProcessStartInfo(exe){WorkingDirectory=folder,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
            Package(start,"TIDE_CODEX_ROOT","OpenAI.Codex_2p2nqsd0c76g0");
            Package(start,"TIDE_CLAUDE_ROOT","Claude_pzs8sxrjxfjjc");
            ct.ThrowIfCancellationRequested();
            if(!Enabled()||Running(exe))return;
            using var child=Process.Start(start)??throw new InvalidOperationException("服务未启动。");
        }
    },ct);
}
