using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TideDock.Space;

internal static class SpaceShell {
    const string Verb=@"Software\Classes\*\shell\TideDock.Space";
    static string Exe=>Environment.ProcessPath!;
    static string Name=>"TideSpace.Preview."+WindowsIdentity.GetCurrent().User!.Value+"."+Process.GetCurrentProcess().SessionId;
    internal static bool Valid(string path)=>path.Length is >3 and <4096&&SpaceIntake.Local(path)&&File.Exists(path);
    internal static bool Installed{
        get{using var key=Registry.CurrentUser.OpenSubKey(Verb);return key?.GetValue("Owner") as string==Exe;}
    }
    internal static void Register(bool on){
        using(var check=Registry.CurrentUser.OpenSubKey(Verb)){
            if(check!=null&&!Installed)throw new IOException("其他版本已注册");
        }
        if(!on){
            if(Installed){
                Registry.CurrentUser.DeleteSubKey(Verb+@"\command",false);
                Registry.CurrentUser.DeleteSubKey(Verb,false);
            }
            return;
        }
        using var key=Registry.CurrentUser.CreateSubKey(Verb);
        key.SetValue("Owner",Exe);key.SetValue("","潮汐 · 便捷收纳…");
        key.SetValue("Icon","\""+Exe+"\",0");key.SetValue("MultiSelectModel","Single");
        using var cmd=key.CreateSubKey("command");
        cmd.SetValue("","\""+Exe+"\" --space-file \"%1\"");
    }
    internal static void Send(string path){
        try{
            if(!Valid(path))return;
            using var p=new NamedPipeClientStream(".",Name,PipeDirection.Out,PipeOptions.CurrentUserOnly,TokenImpersonationLevel.Identification);
            p.Connect(2300);
            var bytes=Encoding.Unicode.GetBytes(path);
            p.Write(BitConverter.GetBytes(bytes.Length));p.Write(bytes);
        }catch(Exception e){App.Log("space shell "+e.GetType().Name);}
    }
    internal static void Listen(Action<string> receive,Dispatcher dispatcher){
        var stop=new CancellationTokenSource();
        dispatcher.ShutdownStarted+=(_,_)=>stop.Cancel();
        _=Task.Run(async()=>{
            while(!stop.IsCancellationRequested){
                try{
                    using var server=new NamedPipeServerStream(Name,PipeDirection.In,1,PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(stop.Token);
                    using var read=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    read.CancelAfter(1500);
                    byte[] header=new byte[4];
                    await server.ReadExactlyAsync(header,read.Token);
                    int n=BitConverter.ToInt32(header);
                    if(n is <8 or >8192||n%2!=0)continue;
                    var data=new byte[n];await server.ReadExactlyAsync(data,read.Token);
                    var path=Encoding.Unicode.GetString(data);
                    if(Valid(path))receive(path);
                }catch(OperationCanceledException){}catch{await Task.Delay(1000);}
            }
        });
    }
}
