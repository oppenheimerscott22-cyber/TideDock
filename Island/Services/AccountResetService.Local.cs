using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace AI_Island.Services;

internal sealed partial class AccountResetService
{
    internal bool IsBuddy => this==Buddy || this==BuddyAI;
    internal string Help => Id switch{
        "codex"=>"在 Codex 登录或切换账号，再点「识别当前」。同一账号的不同工作区分开记录。",
        "agy"=>"在反重力 CLI 登录并切号，再点「识别当前」。按模型和周期同步。",
        "claude"=>"Claude Code 订阅账号运行一次请求后，读取状态栏提供的 5 小时和每周用量。不使用 API 消费额推算。",
        "buddy" or "buddy-ai"=>"点客户端头像查看余量，点「积分余额」同步基础积分与重置时间。总余量含奖励，关闭页面后显示上次记录。",
        _=>"为暂未接入的智能体新增账号，用别名区分软件和套餐。手填额度不会自动扣减。"
    };

    static string Home=>Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string ClaudeDir=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AI-Island","claude-plans");
    string BuddyPath=>Path.Combine(Home,this==BuddyAI?".workbuddy-ai":".workbuddy","storage","skeleton","account-snapshot.json");
    bool LocalAvailable()=>this==Claude?Directory.Exists(ClaudeDir):IsBuddy && File.Exists(BuddyPath);

    FileSystemWatcher? watcher;
    DispatcherTimer? debounce;
    // Only runs after a completion, not for individual output tokens.
    bool trailing;
    internal async void Completed(){
        if(_lifetime==null || trailing)return;
        // A short task may finish inside a poll or throttle window. Queue one trailing read, don't drop it.
        var token=_lifetime.Token;
        var finished=DateTimeOffset.UtcNow;
        trailing=true;
        try{
            while(!token.IsCancellationRequested && _lastAttempt<=finished){
                var gap=_lastAttempt.AddSeconds(12)-DateTimeOffset.UtcNow;
                if(!IsRefreshing && gap<=TimeSpan.Zero)break;
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(gap.TotalMilliseconds,500,12000)),token);
            }
        }catch(OperationCanceledException){return;}
        finally{trailing=false;}
        if(!token.IsCancellationRequested && _lastAttempt<=finished)_=RefreshAsync(manual:true);
    }
    void WatchQuota(){
        if(!IsBuddy && this!=Claude && this!=Codex)return;
        // Watch the login file's metadata only. Only the official CLI supplies identity/limits.
        var folder=this==Codex?(Environment.GetEnvironmentVariable("CODEX_HOME")??Path.Combine(Home,".codex")):
            this==Claude?ClaudeDir:Path.GetDirectoryName(BuddyPath)!;
        try{
            if(!Directory.Exists(folder))return;
            var dispatcher=Dispatcher.CurrentDispatcher;
            debounce=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(550)};
            debounce.Tick+=async (_,_)=>{
                if(IsRefreshing)return;
                debounce?.Stop();
                await RefreshAsync(manual:true);
            };
            watcher=new FileSystemWatcher(folder,this==Codex?"auth.json":this==Claude?"*.json":"account-snapshot.json"){
                NotifyFilter=NotifyFilters.LastWrite|NotifyFilters.FileName
            };
            void Update(object sender,FileSystemEventArgs args){
                if(!dispatcher.HasShutdownStarted)dispatcher.InvokeAsync(()=>{
                    if(watcher!=sender)return;
                    if(this==Codex && IsRefreshing)return;
                    debounce?.Stop();debounce?.Start();
                });
            }
            watcher.Changed+=Update;watcher.Created+=Update;watcher.Renamed+=Update;watcher.Deleted+=Update;
            watcher.EnableRaisingEvents=true;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){
            watcher?.Dispose();watcher=null;
        }
    }
    static JsonElement Json(string path,int limit=65536){
        var f=new FileInfo(path);
        if(!f.Exists || f.Length>limit || (f.Attributes&FileAttributes.ReparsePoint)!=0)return default;
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var doc=JsonDocument.Parse(stream);
        return doc.RootElement.Clone();
    }
    AccountRead ReadLocal(){
        try{
            if(this==Claude)return ReadClaude();
            var primary=Field(Json(BuddyPath),"primary");
            var snapshot=BuddyAccount(primary);
            if(snapshot==null)return new(null,null,"未识别到本机账号");
            var shown=BuddySettings.TryRead(this==BuddyAI,Str(primary,"nickname"));
            if(BuddyAccount(Field(Json(BuddyPath),"primary"))?.AccountKey!=snapshot.AccountKey)
                return new(null,null,"账号已变更，请重新识别");
            if(shown!=null)
                snapshot=snapshot with{Credits=shown.Label,CheckedAt=DateTimeOffset.UtcNow,
                    Windows=shown.Reset is {} at?[new(0,at,null,"base-credits","基础积分",shown.Base)]:[]};
            return new(snapshot,null,shown!=null?"已读取可用积分":"已识别账号 · 打开套餐页以更新积分");
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentOutOfRangeException){
            return new(null,null,"本机记录暂不可用 · 仅显示缓存");
        }
    }
    AccountResetSnapshot? BuddyAccount(JsonElement primary){
        var uid=Str(primary,"uid")?.Trim();
        if(string.IsNullOrEmpty(uid)||uid.Length>256 || Field(primary,"savedAt") is not {ValueKind:JsonValueKind.Number} ms || !ms.TryGetInt64(out var stamp))return null;
        var checkedAt=DateTimeOffset.FromUnixTimeMilliseconds(stamp);
        if(stamp<1 || checkedAt>DateTimeOffset.UtcNow.AddMinutes(5))return null;
        var key=Fingerprint(Id+"|"+uid);
        var edition=Str(primary,"editionType")?.Trim();
        if(edition is not {Length:>0 and <=30} || edition.Any(char.IsControl))
            edition=Field(primary,"isPro").ValueKind==JsonValueKind.True?"Pro":null;
        return new AccountResetSnapshot(key,checkedAt,[],null,[],"账号 "+key[..6]){Plan=edition};
    }
    static AccountRead ReadClaude(){
        // Match the status-line sample to this CLI profile. Never substitute the desktop or API identity.
        var cfg=Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")??Path.Combine(Home,".claude");
        var file=Path.Combine(cfg,".claude.json");
        if(!File.Exists(file))file=Path.Combine(Home,".claude.json");
        string? Key(){
            var a=Field(Json(file,4*1024*1024),"oauthAccount");
            var id=Str(a,"accountUuid")??Str(a,"emailAddress")?.Trim().ToLowerInvariant();
            return string.IsNullOrWhiteSpace(id)?null:Fingerprint($"claude|{id}|{Str(a,"organizationUuid")}");
        }
        var key=Key();
        if(key==null)return new(null,null,"等待 Claude Code 订阅账号登录");
        var sample=Json(Path.Combine(ClaudeDir,key+".json"));
        var info=ParseClaude(key,sample);
        if(key!=Key())return new(null,null,"账号已变更，请重新识别");
        return new(info,null,info==null?"等待状态栏回传额度":"Claude Code 状态栏 · 最近一次请求");
    }
    static AccountResetSnapshot? ParseClaude(string key,JsonElement sample){
        if(Str(sample,"key")!=key || Field(sample,"checked") is not {ValueKind:JsonValueKind.Number} ms || !ms.TryGetInt64(out var stamp) ||
           Field(sample,"buckets") is not {ValueKind:JsonValueKind.Array} rows)return null;
        var time=DateTimeOffset.FromUnixTimeMilliseconds(stamp);
        if(stamp<=0 || time>DateTimeOffset.UtcNow.AddMinutes(5))return null;
        var windows=new List<AccountQuotaWindow>();
        foreach(var row in rows.EnumerateArray()){
            var period=Int(row,"minutes");
            var n=Field(row,"used");
            if(period is not (300 or 10080) || UnixTime(row,"reset") is not {} reset ||
               n.ValueKind!=JsonValueKind.Number || !n.TryGetDouble(out var used) || !(used>=0 && used<=100))continue;
            windows.Add(new(period.Value,reset,used));
        }
        return windows.Count>0 ? new(key,time,windows.DistinctBy(w=>w.Minutes).OrderBy(w=>w.Minutes).ToArray(),
            null,[],"账号 "+key[..6]) : null;
    }
}
