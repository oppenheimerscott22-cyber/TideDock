using System.Runtime.InteropServices;
namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    bool copying;
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateDirectoryW(string path,nint security);
    static bool PlainFolder(string path){
        if(Virtual(path)||!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||!Directory.Exists(path))return false;
        for(DirectoryInfo? d=new(path);d!=null;d=d.Parent)
            if((d.Attributes&FileAttributes.ReparsePoint)!=0)return false;
        return true;
    }
    static string Destination(string parent,string name,int n,bool folder){
        if(n==1)return Path.Combine(parent,name);
        string ext=folder?"":Path.GetExtension(name);
        return Path.Combine(parent,$"{name[..(name.Length-ext.Length)]} ({n}){ext}");
    }
    // Atomically reserve each destination. Never merge trees or overwrite an
    // existing file, even when the two columns display the same directory.
    static string CopyOne(string from,string parent,bool folder){
        for(int n=1;n<=999;n++){
            string dst=Destination(parent,Path.GetFileName(from),n,folder);
            if(folder){
                if(CreateDirectoryW(dst,0))return dst;
                if(Marshal.GetLastWin32Error() is not (80 or 183))throw new IOException();
            }else{
                try{File.Copy(from,dst,false);return dst;}
                catch(IOException e) when((e.HResult&0xffff) is 80 or 183){}
            }
        }
        throw new IOException("目标目录重名过多");
    }
    static (int copied,int failed) CopyBatch(string[] paths,string target){
        target=Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        if(!PlainFolder(target))throw new IOException("请使用普通本地文件夹");
        var queue=new Queue<(string source,string parent)>();
        foreach(string path in paths.Distinct(PathOrder))queue.Enqueue((path,target));
        int copied=0,failed=0;
        while(queue.TryDequeue(out var pair)){
            try{
                if(!Path.IsPathFullyQualified(pair.source)||pair.source.StartsWith(@"\\"))
                    throw new IOException();
                string path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(pair.source));
                if(!ValidSource(path))throw new IOException();
                var attrs=File.GetAttributes(path);
                if((attrs&(FileAttributes.System|FileAttributes.ReparsePoint))!=0)throw new IOException();
                bool folder=attrs.HasFlag(FileAttributes.Directory);
                if(folder && (!PlainFolder(path)||PathOrder.Equals(target,path)||
                    target.StartsWith(path+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))throw new IOException();
                if(!folder){
                    CopyOne(path,pair.parent,false);copied++;continue;
                }
                var entries=Directory.GetFileSystemEntries(path);
                string root=CopyOne(path,pair.parent,true);
                if(entries.Length==0)copied++;
                foreach(string entry in entries)queue.Enqueue((entry,root));
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){
                failed++;
            }
        }
        return(copied,failed);
    }
    void EnableTransfer(FileSide side,Func<bool> paired){
        side.List.AllowDrop=true;
        side.List.PreviewDragOver+=(_,e)=>{
            e.Effects=DragDropEffects.None;e.Handled=true;
            try{
                if(!copying&&dragOrigin!=side.List&&paired()&&!Virtual(side.Path)&&!side.Path.StartsWith(@"\\")&&
                    e.AllowedEffects.HasFlag(DragDropEffects.Copy)&&e.Data.GetDataPresent(DataFormats.FileDrop,false))
                    e.Effects=DragDropEffects.Copy;
            }catch(COMException){}
            side.DropCue.Visibility=e.Effects==DragDropEffects.Copy?Visibility.Visible:Visibility.Collapsed;
        };
        side.List.PreviewDragLeave+=(_,_)=>side.DropCue.Visibility=Visibility.Collapsed;
        side.List.PreviewDrop+=async (_,e)=>{
            side.DropCue.Visibility=Visibility.Collapsed;
            e.Effects=DragDropEffects.None;e.Handled=true;
            if(copying||dragOrigin==side.List||!paired()||Virtual(side.Path)||!e.AllowedEffects.HasFlag(DragDropEffects.Copy))return;
            string target=side.Path;
            try{
                if(e.Data.GetData(DataFormats.FileDrop,false) is not string[] {Length:>0} paths)return;
                e.Effects=DragDropEffects.Copy;
                copying=true;
                Note("正在复制到 "+target+" · 同名保留两份");
                var result=await Task.Run(()=>CopyBatch(paths,target));
                if(dead)return;
                if(side.Path==target)side.Refresh();
                Note($"已复制 {result.copied} 项"+(result.failed>0?$" · {result.failed} 项未复制":""));
            }catch(Exception){if(!dead)Note("未能完成复制，请检查目录权限和可用空间");}
            finally{copying=false;}
        };
    }
}
