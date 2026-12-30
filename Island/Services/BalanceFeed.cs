using TideAccounts;
using AI_Island.Views;
using System.IO;
using System.Text.Json;
namespace AI_Island.Services;
internal static class BalanceFeed {
    internal record Sample(double Value,long Time);
    internal record Line(string Book,double Value,double Today,double Week,double Month,long Time);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,Line> cache=new();
    private static readonly object gate=new();
    private static readonly Dictionary<string,long> alerts=new();
    private static int started;
    // One worker owns the history files. Wake it only for the affected account
    // after a save; changing one credential must not requery unrelated services.
    static readonly SemaphoreSlim pulse=new(0,1);
    static readonly HashSet<string> pending=new();
    internal static void Wake(string? key){
        if(!SuiteLink.Balances || key is "DeepSeek" or "Aliyun")return; // Vault.Write already signals those readers
        if(key==null && Volatile.Read(ref started)!=0){
            foreach(bool ali in new[]{false,true}){
                try{using var signal=EventWaitHandle.OpenExisting(Vault.Signal(ali));signal.Set();}catch(WaitHandleCannotBeOpenedException){}
                catch(UnauthorizedAccessException){}
            }
        }
        lock(pending){
            pending.Add(key??"*");
            if(pulse.CurrentCount==0)pulse.Release();
        }
    }
    internal static Line? Get(string key,string book)=>cache.TryGetValue(key,out var l)&&l.Book==book?l:null;
    private static readonly Dictionary<string,double> previous=new();
    internal static void Budget(string key,string book,double balance,double today){
        if(!SuiteLink.Balances||Vault.Manual(key))return;
        var rule=BalanceOptions.Load().For(key);
        string id=key+book;
        string? text=null;
        lock(gate){
            double drop=previous.GetValueOrDefault(id,balance)-balance;
            previous[id]=balance;
            long day=DateTime.Today.Ticks;
            if(rule.Budget>0 && today>=rule.Budget && alerts.GetValueOrDefault("daily"+id)!=day){
                alerts["daily"+id]=day;
                text="今日已用 "+Vault.Display(key,today)+"，已达预算";
            }
            if(rule.Spike>0 && drop>=rule.Spike)text=(text==null?"":text+" · ")+"余额下降 "+Vault.Display(key,drop);
        }
        if(text!=null)MsgPopupWindow.Show(Vault.Catalog[key].title+" · 预算提醒",text,10,true);
    }
    internal static void Alert(string key,string book,double value){
        if(!SuiteLink.Balances||!double.IsFinite(value))return;
        var prefs=BalanceOptions.Load();var rule=prefs.For(key);
        string id=key+book;
        lock(gate){
            if(!rule.Warn||value>=rule.Limit){alerts.Remove(id);return;}
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if(now-alerts.GetValueOrDefault(id)<Math.Clamp(prefs.Cooldown,15,1440)*60)return;
            alerts[id]=now;
        }
        var meta=Vault.Catalog[key];
        MsgPopupWindow.Show(meta.title+" · 低余额", (Vault.Manual(key)?"手动记录 ":"剩余 ")+Vault.Display(key,value)+" · 点击充值",10,true,()=>App.OpenEdge(meta.link));
    }
    internal static void Start(){
        if(Interlocked.Exchange(ref started,1)!=0)return;
        _=Task.Run(async ()=>{
            long next=0;
            while(!App.ShuttingDown){
                var wait=(int)Math.Clamp(next-Environment.TickCount64,0,120000);
                await pulse.WaitAsync(wait);
                if(App.ShuttingDown)return;
                string[] dirty;
                lock(pending){dirty=pending.ToArray();pending.Clear();}
                bool all=Environment.TickCount64>=next || dirty.Contains("*");
                if(all)next=Environment.TickCount64+120000;
                if(SuiteLink.Balances){
                    foreach(var key in Vault.Catalog.Keys.Skip(2)){
                        if(!SuiteLink.Balances||App.ShuttingDown)break;
                        if(!all && !dirty.Contains(key))continue;
                        try{
                            var entry=Vault.Safe(key);
                            if(entry?.Ready!=true){cache.TryRemove(key,out _);continue;}
                            var n=Vault.Verify(key,entry);
                            if(n is not double value||!double.IsFinite(value))continue;
                            var active=Vault.Safe(key);
                            if(active?.Ready!=true||active.Book!=entry.Book||!SuiteLink.Balances)continue;
                            var line=History(key,entry.Book,value);
                            cache[key]=line;
                            Alert(key,entry.Book,value);
                            Budget(key,entry.Book,value,line.Today);
                        }catch{}
                    }
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(PopupPageWindow.UpdateBalances));
                }
            }
        });
    }
    static Line History(string key,string book,double n){
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if(Vault.Manual(key))return new(book,n,0,0,0,now);
        string file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AI-Island","usage-"+key+"-"+book+".json");
        List<Sample> rows=File.Exists(file)?JsonSerializer.Deserialize<List<Sample>>(File.ReadAllText(file))??new():new();
        if(rows.Count==0||rows[^1].Value!=n||now-rows[^1].Time>=86400){
            rows.Add(new(n,now));rows.RemoveAll(x=>x.Time<now-32*86400);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file+".tmp",JsonSerializer.Serialize(rows));
            File.Move(file+".tmp",file,true);
        }
        double Spend(long from){
            double total=0;
            for(int j=1;j<rows.Count;j++)if(rows[j].Time>=from)total+=Math.Max(0,rows[j-1].Value-rows[j].Value);
            return total;
        }
        return new(book,n,Spend(new DateTimeOffset(DateTime.Today).ToUnixTimeSeconds()),Spend(now-604800),Spend(now-2592000),now);
    }
}
