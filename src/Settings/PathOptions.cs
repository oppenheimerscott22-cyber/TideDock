using System;
using System.IO;
using System.Text;

namespace TidePanel;
internal static class PathOptions {
    internal const string Direct="lan.enabled", Alternate="backup.origin";
    internal const int Port=48177;
    internal static string Safe(string root,string name){
        var d=new DirectoryInfo(root);
        var f=new FileInfo(Path.Combine(root,name));
        if(!d.Exists||d.LinkTarget!=null||d.Attributes.HasFlag(FileAttributes.ReparsePoint)||
            f.LinkTarget!=null||Directory.Exists(f.FullName)||f.Exists&&f.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("互联配置路径异常。");
        return f.FullName;
    }
    internal static bool Lan(string root){
        var f=new FileInfo(Safe(root,Direct));
        return f.Exists&&f.Length==1&&File.ReadAllBytes(f.FullName) is [49];
    }
    internal static bool AlternateValid(string address,string primary)=>
        FixedLink.TryNormalize(address,out var normal)&&normal==address&&address!=primary&&
        !address.EndsWith(".workers.dev",StringComparison.Ordinal)&&address!="https://workers.dev";
    internal static string Read(string root){
        var f=new FileInfo(Safe(root,Alternate));
        if(!f.Exists)return "";
        if(f.Length is <1 or >264)throw new InvalidDataException();
        var origin=File.ReadAllText(f.FullName).Trim();
        if(!AlternateValid(origin,""))throw new InvalidDataException();
        return origin;
    }
    internal static void Write(string root,string name,string value){
        if(name==Direct?value is not ("" or "1"):name!=Alternate||value!=""&&!AlternateValid(value,FixedLink.Read(root)))
            throw new InvalidDataException();
        var path=Safe(root,name);
        if(value==""){File.Delete(path);return;}
        var tmp=Safe(root,name+"."+Guid.NewGuid().ToString("N")+".stage");
        try{
            using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                f.Write(Encoding.ASCII.GetBytes(value));f.Flush(true);
            }
            File.Move(tmp,path,true);
        }finally{File.Delete(tmp);}
    }
}
