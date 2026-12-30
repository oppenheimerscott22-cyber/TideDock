using System.Runtime.InteropServices;
namespace TideDock.Panels;

public sealed partial class DesktopPanel {
    const string Computer="此电脑",Pictures="图片",Videos="视频",Sources="媒体来源";
    static bool Virtual(string path)=>IsChannel(path)||path is Computer or Pictures or Videos or Sources or Inbox or InboxRoots or Global;
    public string[] MediaSources {get;set;}=[];
    public Action<string[]>? SourcesChanged {get;set;}
    static readonly StringComparer PathOrder=StringComparer.OrdinalIgnoreCase;
    static readonly HashSet<string> PhotoTypes=new(".jpg .jpeg .png .gif .webp .bmp .jfif .tif .tiff .svg .avif .heif .heic .dng .cr2 .cr3 .nef .arw .raw .raf .psd .jxl".Split(' '),PathOrder);
    static readonly HashSet<string> MovieTypes=new(".mp4 .m4v .mov .mkv .webm .avi .mpg .mpeg .flv .mts .m2ts .wmv .3gp .rmvb .mxf .vob .ogv".Split(' '),PathOrder);
    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath(in Guid id,uint flags,nint token,out nint path);
    static string DownloadsFolder(){
        if(SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"),0x4000,0,out var p)==0){
            try{return Marshal.PtrToStringUni(p)??"";}finally{Marshal.FreeCoTaskMem(p);}
        }
        return Path.Combine(Folder(Environment.SpecialFolder.UserProfile),"Downloads");
    }
    static bool ValidSource(string path)=>!string.IsNullOrWhiteSpace(path)&&Path.IsPathFullyQualified(path)
        && !path.StartsWith(@"\\") && !Path.EndsInDirectorySeparator(Path.TrimEndingDirectorySeparator(path));
    static IEnumerable<string> AutoFolders(){
        yield return Folder(Environment.SpecialFolder.MyPictures);
        yield return Folder(Environment.SpecialFolder.MyVideos);
        yield return Folder(Environment.SpecialFolder.DesktopDirectory);
        yield return DownloadsFolder();
        var cloud=Environment.GetEnvironmentVariable("OneDrive");
        foreach(var disk in DriveInfo.GetDrives().Where(x=>x.DriveType==DriveType.Fixed)){
            foreach(var sub in new[]{"Pictures","Videos","DCIM","图片","视频","照片","相册","Downloads","下载"}){
                yield return Path.Combine(disk.Name,sub);
                yield return Path.Combine(disk.Name,Environment.UserName,sub);
                yield return Path.Combine(disk.Name,"Users",Environment.UserName,sub);
            }
        }
        if(!string.IsNullOrWhiteSpace(cloud)){
            yield return Path.Combine(cloud,"Pictures");
            yield return Path.Combine(cloud,"Videos");
        }
    }
    static List<Item> Drives(){
        var rows=new List<Item>();
        foreach(var d in DriveInfo.GetDrives()){
            try{
                if(d.DriveType==DriveType.Network||!d.IsReady)continue;
                long free=d.AvailableFreeSpace,total=d.TotalSize;
                string label=d.VolumeLabel.Length>0?d.VolumeLabel:d.DriveType==DriveType.Removable?"可移动磁盘":"本地磁盘";
                rows.Add(new($"{label} ({d.Name[..2]})",d.Name,true,d.DriveFormat,
                    $"{SizeText(free)} 可用",SizeText(total),default,total){FreeBytes=free});
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
        return rows;
    }
    static List<Item> Library(string view,IEnumerable<string> roots,string[] manual,CancellationToken cancel){
        var result=new List<Item>();
        var types=view==Pictures?PhotoTypes:MovieTypes;
        var seen=new HashSet<string>(PathOrder);
        var pending=new Queue<string>(roots.Concat(manual).Where(ValidSource).Select(Path.TrimEndingDirectorySeparator));
        var options=new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.Hidden|FileAttributes.System};
        while(pending.TryDequeue(out string? path)){
            cancel.ThrowIfCancellationRequested();
            if(!seen.Add(path))continue;
            try{
                if(view==Sources){
                    bool added=manual.Contains(path,PathOrder),online=Directory.Exists(path);
                    if(online||added)result.Add(new(path,path,true,added?"手动添加":"自动识别",online?"可用":"暂不可用","",default,0));
                    continue;
                }
                if(!Directory.Exists(path))continue;
                foreach(var child in new DirectoryInfo(path).EnumerateFileSystemInfos("*",options)){
                    cancel.ThrowIfCancellationRequested();
                    if(child is DirectoryInfo folder){
                        if(!child.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                           !folder.Name.Equals("node_modules",StringComparison.OrdinalIgnoreCase))pending.Enqueue(folder.FullName);
                        continue;
                    }
                    if(child is not FileInfo f||!types.Contains(f.Extension))continue;
                    try{
                        long size=f.Length;var date=f.LastWriteTime;
                        result.Add(new(f.Name,f.FullName,false,Path.GetFileName(path),
                            date.ToString("yyyy/M/d  HH:mm"),SizeText(size),date,size));
                    }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
        return result;
    }
}
