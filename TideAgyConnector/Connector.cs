using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;

// Antigravity App sidecar. No HTTP endpoint, background screen capture, service,
// shell, token lookup, conversation creation or CLI fallback. One app command
// per connection from the installed TideWake host in this Windows session.
internal static class Connector {
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint pid);
    static readonly string Profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static readonly string Local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string Home=Path.Combine(Local,"TideWake");
    static readonly string Folder=Path.Combine(Profile,@".gemini\config\sidecars\tide-link");
    static readonly string Host=Path.Combine(Home,@"app\TideWake.exe");
    static readonly UTF8Encoding Strict=new UTF8Encoding(false,true);
    static bool Eq(string x,string y){return String.Equals(x,y,StringComparison.OrdinalIgnoreCase);}
    static bool Plain(string file){
        var f=new FileInfo(file);
        if(!f.Exists||(f.Attributes&FileAttributes.ReparsePoint)!=0)return false;
        for(var dir=f.Directory;dir!=null;dir=dir.Parent)
            if((dir.Attributes&FileAttributes.ReparsePoint)!=0)return false;
        return true;
    }
    static string Agent(out string kind){
        kind="missing";
        // Windows 2.41.1 supplies a .bat which forwards to the signed bundled
        // language_server.exe agentapi. Match only that exact shim; never
        // interpolate a prompt into a shell, resolve a command via PATH or
        // execute configuration text.
        var root=Path.Combine(Local,@"Programs\antigravity\resources\bin");
        var bin=Path.Combine(Profile,@".gemini\antigravity\bin");
        foreach(string raw in (Environment.GetEnvironmentVariable("PATH")??"").Split(';')){
            try{
                string path=raw.Trim().Trim('"');
                if(path.Length<3||path[1]!=':'||path[2]!='\\'||!Char.IsLetter(path[0]))continue;
                path=Path.GetFullPath(path);
                if(!Eq(path.TrimEnd('\\'),bin)&&!Eq(path.TrimEnd('\\'),root))continue;
                var file=Path.Combine(path,"agentapi.exe");
                if(File.Exists(file)){
                    kind="unexpected-path";
                    if(!Plain(file))continue;
                    kind="ready";return file;
                }
                var shim=Path.Combine(path,"agentapi.bat");
                if(Plain(shim)&&new FileInfo(shim).Length<2048){
                    kind="script";
                    var exe=Path.Combine(root,"language_server.exe");
                    var wrapper=File.ReadAllLines(shim);
                    if(Plain(exe)&&wrapper.Length==2&&Eq(wrapper[0].Trim(),"@echo off")&&
                       Eq(wrapper[1].Trim(),"\""+exe+"\" agentapi %*")){
                        kind="ready";return exe;
                    }
                }
            }catch(Exception){}
        }
        return null;
    }
    static bool Peer(NamedPipeServerStream server){
        uint pid;
        if(!GetNamedPipeClientProcessId(server.SafePipeHandle,out pid)||pid>Int32.MaxValue)return false;
        using(var other=Process.GetProcessById((int)pid))
        using(var me=Process.GetCurrentProcess())
            return me.SessionId==other.SessionId&&Eq(other.MainModule.FileName,Host)&&Plain(Host)&&!other.HasExited;
    }
    static string Quote(string s){
        var b=new StringBuilder("\"");int n=0;
        foreach(var c in s){
            if(c=='\\'){n++;continue;}
            if(c=='"')b.Append('\\',n*2+1);
            else b.Append('\\',n);
            b.Append(c);n=0;
        }
        return b.Append('\\',n*2).Append('"').ToString();
    }
    static bool Target(string uuid,long stamp){
        Guid id;
        if(!Guid.TryParseExact(uuid,"D",out id)||id==Guid.Empty||id.ToString("D")!=uuid)return false;
        var file=Path.Combine(Profile,@".gemini\antigravity\brain",uuid,@".system_generated\logs\transcript.jsonl");
        return Plain(file)&&File.GetLastWriteTimeUtc(file).Ticks==stamp;
    }
    static async Task<string> Serve(NamedPipeServerStream pipe,string exe,string status){
        if(!Peer(pipe))return "denied";
        using(var r=new StreamReader(pipe,Strict,false,512,true)){
            var text=await r.ReadLineAsync().ConfigureAwait(false);
            if(text=="probe")return status;
            if(exe==null||text==null||text.Length>65000)return "unavailable";
            var fields=text.Split('|');
            long stamp;
            if(fields.Length==2&&fields[0]=="choice"){
                Guid id;
                if(!Guid.TryParseExact(fields[1],"D",out id)||id==Guid.Empty||id.ToString("D")!=fields[1])return "stale";
                return "selected:";
            }
            bool explicitModel=fields.Length==5&&fields[0]=="v2";
            if((!explicitModel&&(fields.Length!=4||fields[0]!="v1"))||!Int64.TryParse(fields[2],out stamp)||!Target(fields[1],stamp))return "stale";
            if(explicitModel&&(!System.Text.RegularExpressions.Regex.IsMatch(fields[4],@"\A[A-Za-z0-9][A-Za-z0-9._/+:-]{0,126}\z")||
                fields[4].Contains("..")||fields[4].Contains("://")))return "unsupported";
            var flags=explicitModel?"--model="+fields[4]+" ":"";
            var body=Strict.GetString(Convert.FromBase64String(fields[3]));
            if(String.IsNullOrWhiteSpace(body)||body.Length>14000||body.IndexOf('\0')>=0||body.TrimStart().StartsWith("-"))return "unsupported";
            var command=Eq(Path.GetFileName(exe),"language_server.exe")?"agentapi ":"";
            var start=new ProcessStartInfo(exe,command+"send-message --as-user "+flags+fields[1]+" "+Quote(body)){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,WorkingDirectory=Folder
            };
            if(!Plain(exe)||!Peer(pipe)||!Target(fields[1],stamp))return "stale";
            using(var child=Process.Start(start)){
                child.StandardInput.Close();
                child.BeginOutputReadLine();
                child.BeginErrorReadLine();
                if(!child.WaitForExit(30000)){
                    try{child.Kill();}catch(Exception){}
                    return "unknown";
                }
                return child.ExitCode==0?"accepted":"unknown";
            }
        }
    }
    static int Main(){
        try{
            if(!Eq(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'),Folder))return 1;
            var user=WindowsIdentity.GetCurrent().User;
            var acl=new PipeSecurity();
            acl.SetAccessRuleProtection(true,false);
            acl.AddAccessRule(new PipeAccessRule(user,PipeAccessRights.FullControl,AccessControlType.Allow));
            string status;string exe=Agent(out status);
            Console.WriteLine("Tide connector v1: "+status);
            string name="TideAgyApp.v1."+user.Value+"."+Process.GetCurrentProcess().SessionId;
            using(var server=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,4096,4096,acl)){
                while(true){
                    server.WaitForConnection();
                    try{
                        var result=Serve(server,exe,status);
                        if(result.Wait(36000)){
                            var bytes=Encoding.ASCII.GetBytes(result.Result+"\n");
                            server.Write(bytes,0,bytes.Length);
                            server.WaitForPipeDrain();
                        }else return 2;
                    }catch(Exception){}
                    finally{try{server.Disconnect();}catch(Exception){}}
                }
            }
        }catch(Exception){return 1;}
    }
}
