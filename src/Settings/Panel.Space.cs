using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Security.Cryptography;
using System.Diagnostics;
using Microsoft.VisualBasic.FileIO;

namespace TidePanel;
sealed partial class Panel {
    sealed record Candidate(string Path,long Bytes,DateTime Changed,string Kind);
    static bool Regular(FileInfo f){
        if(!f.Exists||(f.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)return false;
        for(var dir=f.Directory;dir!=null;dir=dir.Parent)if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
        return true;
    }
    static List<Candidate> ScanSpace(){
        var result=new List<Candidate>();
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var opts=new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=8,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Offline};
        foreach(var root in new[]{Path.GetTempPath(),Path.Combine(local,"CrashDumps"),Path.Combine(local,"D3DSCache"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads")}){
            try{
                if(!Directory.Exists(root))continue;
                bool downloads=Path.GetFileName(root)=="Downloads";
                foreach(var f in new DirectoryInfo(root).EnumerateFiles("*",opts).Take(12000)){
                    try{
                        if(f.Length<1024*1024 || !Regular(f))continue;
                        var ext=f.Extension.ToLowerInvariant();
                        string kind=downloads?"下载文件":root.EndsWith("CrashDumps")&&ext==".dmp"?"崩溃转储":
                            root.EndsWith("D3DSCache")?"图形缓存":ext is ".tmp" or ".etl" or ".log"?"临时文件":"";
                        if(kind==""||(!downloads&&f.LastWriteTimeUtc>DateTime.UtcNow.AddDays(-7)))continue;
                        result.Add(new(f.FullName,f.Length,f.LastWriteTimeUtc,kind));
                    }catch{}
                }
            }catch{}
        }
        long remaining=512L*1024*1024;
        var dup=new HashSet<string>();
        foreach(var group in result.Where(x=>x.Kind=="下载文件").GroupBy(x=>x.Bytes).Where(g=>g.Count()>1)){
            var hashes=new Dictionary<string,string>();
            foreach(var file in group){
                if(file.Bytes>remaining)continue;
                remaining-=file.Bytes;
                try{
                    using var stream=File.OpenRead(file.Path);
                    var hash=Convert.ToHexString(SHA256.HashData(stream));
                    if(hashes.TryGetValue(hash,out var prior)){dup.Add(prior);dup.Add(file.Path);}
                    else hashes[hash]=file.Path;
                }catch{}
            }
        }
        return result.Select(f=>dup.Contains(f.Path)?f with {Kind="重复下载"}:f)
            .OrderBy(x=>x.Kind=="下载文件").ThenByDescending(x=>x.Bytes).Take(25).ToList();
    }
    bool scanningSpace;
    void DiskManager(){
        var body=new StackPanel{Spacing=5};
        var scan=new Button{Content="扫描"};
        var status=Text("只读扫描，下载文件仅支持定位。",12);
        var drives=Text("",13);body.Children.Add(drives);body.Children.Add(status);
        var rows=new StackPanel{Spacing=6};body.Children.Add(rows);
        Card("\uEDA2","磁盘空间管家","显示本机固定磁盘余量。检查 7 天前的大型临时文件、转储、图形缓存和用户下载目录，最多展示 25 项。",scan,body);
        async Task Update(){
            drives.Text=await Task.Run(()=>{
                var list=new List<string>();
                foreach(var d in DriveInfo.GetDrives())try{
                    if(d.DriveType==DriveType.Fixed)list.Add($"{d.Name[..2]} 余 {d.AvailableFreeSpace/1073741824d:0.0} GB");
                }catch{}
                return string.Join("    ",list);
            });
        }
        _=Update();
        scan.Click+=async(_,_)=>{
            if(scanningSpace)return;
            scanningSpace=true;scan.IsEnabled=false;rows.Children.Clear();status.Text="正在扫描…";
            try{
                var files=await Task.Run(ScanSpace);
                status.Text=$"显示 {files.Count} 项 ≥ 1 MB · 同大小下载文件限量校验 · 移入回收站后需清空才释放空间";
                foreach(var f in files){
                    var line=new StackPanel{Spacing=3};
                    line.Children.Add(Text($"{f.Kind} · {f.Bytes/1048576d:0.0} MB · {f.Path}",12));
                    var bar=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};
                    var locate=new Button{Content="定位"};
                    locate.Click+=(_,_)=>{try{Process.Start(new ProcessStartInfo("explorer.exe","/select,\""+f.Path+"\""){UseShellExecute=true});}catch{status.Text="定位失败";}};
                    bar.Children.Add(locate);
                    if(!f.Kind.Contains("下载")){
                        var trash=new Button{Content="移到回收站"};
                        trash.Click+=async(_,_)=>{
                            var dialog=new ContentDialog{XamlRoot=body.XamlRoot,Title="确认移到回收站？",Content=f.Path,PrimaryButtonText="移到回收站",CloseButtonText="取消",DefaultButton=ContentDialogButton.Close};
                            if(await dialog.ShowAsync()!=ContentDialogResult.Primary)return;
                            try{
                                var fi=new FileInfo(f.Path);
                                if(!Regular(fi)||fi.Length!=f.Bytes||fi.LastWriteTimeUtc!=f.Changed)throw new IOException();
                                using(var handle=fi.Open(FileMode.Open,FileAccess.Read,FileShare.None)){}
                                FileSystem.DeleteFile(f.Path,UIOption.AllDialogs,RecycleOption.SendToRecycleBin,UICancelOption.ThrowException);
                                rows.Children.Remove(line);
                            }catch{status.Text="文件已变化、被占用或已取消，未完成清理。";}
                        };
                        bar.Children.Add(trash);
                    }
                    line.Children.Add(bar);rows.Children.Add(line);
                }
                await Update();
            }finally{scanningSpace=false;scan.IsEnabled=true;}
        };
    }
}
