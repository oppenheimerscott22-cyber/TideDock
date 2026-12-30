using System.Runtime.InteropServices;
using System.Security.Cryptography;
namespace TideDock.Space;
internal sealed record BrokenLink(string FileName,string OldTarget,string Fingerprint);
internal static class SpaceRepairs {
    static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    static T WithLink<T>(string path,Func<dynamic,T> use){
        if(!SpaceLayout.Plain(path)||!Path.GetExtension(path).Equals(".lnk",StringComparison.OrdinalIgnoreCase)||
           new FileInfo(path).Length>1024*1024)throw new IOException();
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
        try{
            dynamic shortcut=shell.CreateShortcut(path);
            try{return use(shortcut);}finally{Marshal.FinalReleaseComObject(shortcut);}
        }finally{Marshal.FinalReleaseComObject(shell);}
    }
    internal static List<BrokenLink> Scan(IEnumerable<string> roots){
        List<BrokenLink> broken=[];
        foreach(var folder in roots.Distinct(StringComparer.OrdinalIgnoreCase)){
            if(!SpaceLayout.ValidFolder(folder))continue;
            try{
                foreach(var path in Directory.EnumerateFiles(folder,"*.lnk").Take(500)){
                    try{
                        string target=WithLink<string>(path,l=>(string)l.TargetPath);
                        if(!Path.IsPathFullyQualified(target)||!char.IsAsciiLetter(target[0])||
                           new DriveInfo(target).DriveType!=DriveType.Fixed||Path.Exists(target))continue;
                        broken.Add(new(path,target,Hash(path)));
                    }catch{}
                }
            }catch{}
        }
        return broken;
    }
    internal static void Repair(BrokenLink old,string replacement,string archive){
        if(!SpaceLayout.Plain(replacement)||!File.Exists(replacement)||Path.Exists(old.OldTarget)||
           !string.Equals(Path.GetExtension(old.OldTarget),Path.GetExtension(replacement),StringComparison.OrdinalIgnoreCase)||
           !SpaceLayout.Plain(old.FileName)||Hash(old.FileName)!=old.Fingerprint)throw new IOException();
        Directory.CreateDirectory(archive);
        if(!SpaceLayout.ValidFolder(archive))throw new IOException();
        File.Copy(old.FileName,Path.Combine(archive,Guid.NewGuid().ToString("N")+"-"+Path.GetFileName(old.FileName)));
        var temp=Path.Combine(Path.GetDirectoryName(old.FileName)!,"."+Guid.NewGuid().ToString("N")+".lnk");
        File.Copy(old.FileName,temp);
        try{
            WithLink<bool>(temp,l=>{
                l.TargetPath=replacement;
                if(string.Equals((string)l.WorkingDirectory,Path.GetDirectoryName(old.OldTarget),StringComparison.OrdinalIgnoreCase))
                    l.WorkingDirectory=Path.GetDirectoryName(replacement)!;
                l.Save();return true;
            });
            if(!string.Equals(WithLink<string>(temp,l=>(string)l.TargetPath),replacement,StringComparison.OrdinalIgnoreCase)||
               Hash(old.FileName)!=old.Fingerprint)throw new IOException();
            File.Replace(temp,old.FileName,null);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
