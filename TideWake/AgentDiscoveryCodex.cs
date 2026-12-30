using System.Runtime.InteropServices;
using System.Text;

// The startup environment may predate Store registration or a package update.
// Only ask Windows for the same package family the desktop shortcut targets.
internal static class CodexPackage {
    const string Family="OpenAI.Codex_2p2nqsd0c76g0";
    const int BufferRequired=122;
    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    static extern int GetPackagesByPackageFamily(string family,ref uint count,
        [Out] IntPtr[]? names,ref uint chars,IntPtr data);
    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    static extern int GetPackagePathByFullName(string fullName,ref uint chars,[Out] StringBuilder? path);

    internal static Version? MainVersion(string fullName){
        var parts=fullName.Split('_');
        if(parts.Length!=5||parts[0]!="OpenAI.Codex"||parts[3]!=""||parts[4]!="2p2nqsd0c76g0"||
           parts[2] is not ("x64" or "arm64" or "x86" or "neutral"))return null;
        return Version.TryParse(parts[1],out var version)?version:null;
    }
    internal static string RegisteredCli(){
        if(!OperatingSystem.IsWindows())return "";
        try{
            uint count=0,chars=0;
            if(GetPackagesByPackageFamily(Family,ref count,null,ref chars,IntPtr.Zero)!=BufferRequired||
               count is 0 or >128||chars is 0 or >65536)return "";
            IntPtr[] names=new IntPtr[count];
            var data=Marshal.AllocHGlobal((int)chars*2);
            try{
                if(GetPackagesByPackageFamily(Family,ref count,names,ref chars,data)!=0||count>names.Length)return "";
                Version? found=null;
                string cli="";
                for(int i=0;i<count;i++){
                    string full=Marshal.PtrToStringUni(names[i])??"";
                    if(MainVersion(full) is not {} version||found!=null&&version<=found)continue;
                    uint size=0;
                    if(GetPackagePathByFullName(full,ref size,null)!=BufferRequired||size is 0 or >32768)continue;
                    var buffer=new StringBuilder((int)size);
                    if(GetPackagePathByFullName(full,ref size,buffer)!=0)continue;
                    string root=buffer.ToString();
                    if(!Path.IsPathFullyQualified(root)||root.StartsWith(@"\\"))continue;
                    string path=Path.Combine(root,@"app\resources\codex.exe");
                    if(File.Exists(path)){found=version;cli=path;}
                }
                return cli;
            }finally{Marshal.FreeHGlobal(data);}
        }catch(Exception e)when(e is EntryPointNotFoundException or DllNotFoundException or
            IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return "";}
    }
}
