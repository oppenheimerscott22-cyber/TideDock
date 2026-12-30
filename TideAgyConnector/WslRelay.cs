using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

// Child of the current Antigravity App sidecar. WSL interop transports only
// stdin/stdout. No inbound socket, login material, shell or persistent log.
internal static class WslRelay {
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle h,out uint pid);
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TideWake");
    static readonly string Host=Path.Combine(Root,@"app\TideWake.exe");
    static readonly string Relay=Path.Combine(Root,@"Connectors\Antigravity\TideWslRelay.exe");
    static bool Plain(string name){
        var f=new FileInfo(name);
        if(!f.Exists||(f.Attributes&FileAttributes.ReparsePoint)!=0)return false;
        for(var d=f.Directory;d!=null;d=d.Parent)if((d.Attributes&FileAttributes.ReparsePoint)!=0)return false;
        return true;
    }
    static bool Same(string a,string b){return string.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
    static bool Trusted(NamedPipeServerStream pipe){
        uint pid;
        if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out pid)||pid>int.MaxValue)return false;
        using(var p=Process.GetProcessById((int)pid))
        using(var me=Process.GetCurrentProcess())
            return p.SessionId==me.SessionId&&!p.HasExited&&Same(p.MainModule.FileName,Host)&&Plain(Host);
    }
    static async Task<string> Request(NamedPipeServerStream pipe){
        using(var reader=new StreamReader(pipe,new UTF8Encoding(false,true),false,1024,true)){
            var buffer=new char[65540];int n=0;
            while(n<buffer.Length){
                int count=await reader.ReadAsync(buffer,n,buffer.Length-n).ConfigureAwait(false);
                if(count<=0)return null;
                int pos=Array.IndexOf(buffer,'\n',n,count);
                if(pos>=0)return pos==n+count-1?new string(buffer,0,pos):null;
                n+=count;
            }
            return null;
        }
    }
    static int Run(){
        using(var me=Process.GetCurrentProcess()){
            if(!Same(me.MainModule.FileName,Relay)||!Plain(Relay))return 2;
            var sid=WindowsIdentity.GetCurrent().User;
            var acl=new PipeSecurity();
            acl.SetAccessRuleProtection(true,false);
            acl.AddAccessRule(new PipeAccessRule(sid,PipeAccessRights.FullControl,AccessControlType.Allow));
            string name="TideAgyWsl.v1."+sid.Value+"."+me.SessionId;
            using(var input=new StreamReader(Console.OpenStandardInput(),Encoding.ASCII,false,16384))
            using(var output=new StreamWriter(Console.OpenStandardOutput(),Encoding.ASCII,4096)){
                output.NewLine="\n";output.AutoFlush=true;
                // If the App shuts down, EOF closes the relay even with no clients.
                var next=input.ReadLineAsync();
                // Do not reuse a broken instance. A phone can cancel a read
                // when the active agent changes, even before its first byte.
                while(true)using(var pipe=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,4096,4096,acl)){
                    var wait=pipe.WaitForConnectionAsync();
                    if(Task.WaitAny(next,wait)!=1)return 0;
                    try{
                        wait.GetAwaiter().GetResult();
                        var incoming=Request(pipe);
                        if(!incoming.Wait(2500))continue;
                        var msg=incoming.Result;
                        if(string.IsNullOrEmpty(msg)||msg.IndexOfAny(new[]{'\r','\n','\0'})>=0)continue;
                        if(msg!="probe"&&msg!="stats"&&!Trusted(pipe))continue;
                        output.WriteLine(msg);
                        if(!next.Wait(33000)||next.Result==null||next.Result.Length>4194304)return 3;
                        var response=Encoding.ASCII.GetBytes(next.Result+"\n");
                        next=input.ReadLineAsync();
                        if(!pipe.WriteAsync(response,0,response.Length).Wait(5500))continue;
                        // DisconnectNamedPipe discards unread bytes. Wait for the
                        // reader to close (or acknowledge), bounded even if idle.
                        try{
                            pipe.ReadAsync(new byte[1],0,1).Wait(1500);
                        }catch(AggregateException){/* client closed normally */}
                    }catch(AggregateException){if(next.IsFaulted)return 5;}
                    catch(IOException){if(next.IsFaulted)return 5;}
                    catch(System.ComponentModel.Win32Exception){/* caller closed before identification */}
                    catch(InvalidOperationException){if(next.IsFaulted)return 5;}
                }
            }
        }
    }
    static int Main(){try{return Run();}catch(Exception){return 1;}}
}
