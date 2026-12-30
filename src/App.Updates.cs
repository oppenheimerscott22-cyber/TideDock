using TideDock.Services;

namespace TideDock;

internal sealed partial class App {
    readonly CancellationTokenSource updateLifetime=new();
#if TIDE_STORE
    // Packaged installations must remain on the Store servicing channel.
    void StartUpdateCheck(){}
    void NotifyRelease(){}
    object? UpdateFrame()=>null;
#else
    DesktopRelease? offer;
#if TIDE_DEVELOPMENT
    static bool LocalChannel=>true;
#else
    static bool LocalChannel=>false;
#endif
    CancellationTokenSource? downloadCancel;
    string updateStatus="可手动检查正式版本。";
    string announced="";
    bool checking,installing,showIgnored;
    int updatePercent=-1;
    bool Skipped=>offer!=null && prefs.IgnoredRelease==offer.Number.ToString();
    object UpdateFrame()=>new {
        version=offer?.Number.ToString()??"",
        notes=offer?.Notes??"",
        channel=prefs.ReleaseChannel,status=updateStatus,progress=updatePercent,
        busy=checking || installing,cancel=downloadCancel!=null,
        ignored=Skipped,canInstall=offer!=null && (!Skipped || showIgnored) && !checking && !installing
    };
    void SetAutomaticCheck(bool on){
        prefs.CheckAtStartup=on;
        if(!on){
            island?.Send("release:");
            if(offer==null && !checking)updateStatus="启动时不检查更新，可手动检查。";
        }else if(!checking && !installing)_=CheckRelease(false);
    }
    async void StartUpdateCheck(){
        if(LocalChannel){updateStatus="本地开发通道";return;}
        _=Task.Run(async ()=>{
            await Task.Delay(TimeSpan.FromSeconds(30),updateLifetime.Token);
            ReleaseFeed.TrimCache(Path.Combine(Home,"updates"),ReleaseFeed.Current);
        });
        if(!prefs.CheckAtStartup){updateStatus="启动时不检查更新，可手动检查。";return;}
        try{
            // Do not put network I/O on the taskbar/Explorer startup path.
            await Task.Delay(TimeSpan.FromSeconds(9),updateLifetime.Token);
            if(!prefs.CheckAtStartup || hasChecked)return;
            await CheckRelease(false);
            // A temporarily offline boot must not silence updates until the next reboot.
            foreach(int seconds in new[]{60,300}){
                if(!retryCheck || !prefs.CheckAtStartup)return;
                await Task.Delay(TimeSpan.FromSeconds(seconds),updateLifetime.Token);
                if(!retryCheck || !prefs.CheckAtStartup || checking || installing)return;
                await CheckRelease(false);
            }
        }catch(OperationCanceledException){}
    }
    bool hasChecked,retryCheck;
    async Task CheckRelease(bool manual){
        if(LocalChannel)return;
        if(checking || installing || updateLifetime.IsCancellationRequested)return;
        checking=true;hasChecked=true;retryCheck=false;
        updateStatus="正在检查正式版本…";SyncPanel();
        try{
            var latest=await ReleaseFeed.CheckChannel(prefs.ReleaseChannel,updateLifetime.Token);
            if(updateLifetime.IsCancellationRequested)return;
            offer=latest;
            showIgnored=manual;
            if(offer==null){
                updateStatus="当前没有更高版本。";
                announced="";island?.Send("release:");
            }else if(!ReleaseFeed.Offer(offer.Number,ReleaseFeed.Current,prefs.IgnoredRelease,manual)){
                updateStatus="已忽略 "+offer.Number+"，手动检查可重新查看。";
            }else{
                updateStatus=Skipped?"已忽略此版本，仍可手动安装。":"发现正式版 "+offer.Number+"。";
                if(!manual)NotifyRelease();
            }
            if(offer!=null)updateStatus+=offer.Domestic?" · 国内 CNB":" · GitHub";
            Log("release check "+ReleaseFeed.Current+" "+(offer?.Number.ToString()??"current"));
        }catch(Exception ex){
            if(updateLifetime.IsCancellationRequested)return;
            retryCheck=!manual && ex is (System.Net.Http.HttpRequestException or OperationCanceledException or IOException);
            updateStatus=ex is InvalidDataException or KeyNotFoundException or System.Text.Json.JsonException
                ?"发布信息不完整，暂不安装。":"暂时无法连接发布服务，请稍后重试。";
            offer=null;
            island?.Send("release:");
            Log("release check "+ex.GetType().Name);
        }finally{
            checking=false;
            if(!updateLifetime.IsCancellationRequested)SyncPanel();
        }
    }
    void NotifyRelease(){
        if(offer==null || !prefs.CheckAtStartup || showIgnored || Skipped || installing ||
           island?.Ready!=true || announced==offer.Number.ToString())return;
        var line=offer.Notes.Split('\n',StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s=>s.TrimStart('#','-','*',' ')).FirstOrDefault(s=>s!="")??"查看本次更新";
        if(line.Length>24)line=line[..23]+"…";
        if(island.Send("release:"+offer.Number+"|"+line))announced=offer.Number.ToString();
    }
    void IgnoreRelease(string? version){
        if(checking || installing || offer==null || version!=offer.Number.ToString())return;
        bool ignore=!Skipped;
        prefs.IgnoredRelease=ignore?version:"";
        showIgnored=false;
        updateStatus=ignore?"已忽略 "+version+"，后续更高版本仍会提醒。":"已恢复此版本提醒。";
        island?.Send("release:");
        Save();
    }
    async Task InstallRelease(string? version){
        if(LocalChannel)return;
        var release=offer;
        if(release==null || checking || installing || release.Number.ToString()!=version ||
           !ReleaseFeed.Offer(release.Number,ReleaseFeed.Current,prefs.IgnoredRelease,showIgnored))return;
        using var session=CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token);
        installing=true;downloadCancel=session;updatePercent=0;
        updateStatus=release.Domestic?"正在连接国内镜像…":"正在连接 GitHub…";island?.Send("release:");SyncPanel();
        string? exe=null;
        bool handedOff=false;
        try{
            var progress=new Progress<int>(pct=>{
                if(downloadCancel!=session || session.IsCancellationRequested)return;
                updatePercent=pct;
                updateStatus=pct==100?"正在校验 SHA-256…":$"下载 {release.Number}  ·  {pct}%";
                SyncPanel();
            });
            string root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
            if(!Directory.EnumerateFiles(root,"unins*.exe").Any() ||
                !Path.GetFileName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)).Equals("app",StringComparison.OrdinalIgnoreCase)){
                updateStatus="非安装版请通过发布页下载安装包。";return;
            }
            exe=await Task.Run(()=>ReleaseFeed.Download(release,Path.Combine(Home,"updates"),progress,session.Token),session.Token);
            session.Token.ThrowIfCancellationRequested();
            downloadCancel=null;
            updateStatus="已校验，正在等待安装程序启动…";SyncPanel();
            if(deferred.IsEnabled)Save();
            handedOff=await Task.Run(()=>ReleaseFeed.Handoff(release,exe,root,session.Token),session.Token);
            if(handedOff){Quit();return;}
            updateStatus="安装程序未启动，当前版本继续运行。";
        }catch(OperationCanceledException){
            updateStatus=session.IsCancellationRequested?"已取消下载。":"下载超时，请重试。";
        }catch(Exception ex){
            updateStatus=ex switch{
                InvalidDataException=>"安装包大小、版本或 SHA-256 校验失败，已停止安装。",
                IOException {Message:"space"}=>"安装位置空间不足，请先清理磁盘。",
                System.ComponentModel.Win32Exception {NativeErrorCode:1223}=>"已取消安装。",
                _=>"下载或启动安装程序失败，当前版本继续运行。"
            };
            Log("release install "+ex.GetType().Name);
        }finally{
            downloadCancel=null;installing=false;updatePercent=-1;
            if(!handedOff && exe!=null)try{File.Delete(exe);}catch(IOException){}catch(UnauthorizedAccessException){}
            if(!handedOff && !updateLifetime.IsCancellationRequested)SyncPanel();
        }
    }
#endif
}
