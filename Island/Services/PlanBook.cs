using System.Globalization;
using System.IO;
using System.Text.Json;

namespace AI_Island.Services;

// Preferences are separate from automatic snapshots: no account secrets and no edits to provider history.
internal sealed record PlanProfile(string Provider,string Key,string Alias,bool Visible,
    string? Value=null,string Unit="%",DateTimeOffset? Reset=null,DateTimeOffset Updated=default)
{
    internal bool Added => Key.StartsWith("manual:",StringComparison.Ordinal);
}

internal static class PlanBook
{
    static readonly string FileName=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AI-Island","plan-profiles.json");
    static bool blocked;
    static PlanProfile[] profiles=Load();
    internal static event Action? Changed;
    static PlanProfile[] Load(){
        try{
            if(!File.Exists(FileName))return [];
            var data=JsonSerializer.Deserialize<PlanProfile[]>(File.ReadAllText(FileName));
            if(data!=null && data.All(p=>p?.Key is {Length:>0} && p.Alias!=null && p.Provider!=null))return data;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){}
        blocked=true;
        return [];
    }
    internal static PlanProfile Profile(AccountResetService s,string key)=>
        profiles.FirstOrDefault(p=>p.Provider==s.Id && p.Key==key)??new(s.Id,key,"",true);

    internal static bool Store(PlanProfile p,bool remove=false){
        if(blocked)return false;
        var next=profiles.ToList();
        int i=next.FindIndex(x=>x.Provider==p.Provider && x.Key==p.Key);
        if(remove){if(i<0 || !p.Added)return false;next.RemoveAt(i);}
        else if(i<0)next.Add(p);
        else next[i]=p;
        string tmp=FileName+"."+Environment.ProcessId+".tmp";
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            File.WriteAllText(tmp,JsonSerializer.Serialize(next));
            File.Move(tmp,FileName,true);
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
        profiles=next.ToArray();
        Changed?.Invoke();
        return true;
    }

    internal static bool TryValue(string text,string unit,out string? value){
        value=null;
        if(text.Trim()=="")return true;
        if(unit is not ("%" or "积分" or "次" or "点" or "元" or "美元") ||
           !decimal.TryParse(text.Trim(),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount)
           || amount<0 || amount>9999999999m || unit=="%" && amount>100 ||
           unit=="次" && amount!=decimal.Truncate(amount))return false;
        value=amount.ToString("0.####",CultureInfo.InvariantCulture);
        return true;
    }

    internal static AccountResetSnapshot[] List(AccountResetService source){
        var items=source.Accounts.ToList();
        foreach(var p in profiles.Where(p=>p.Provider==source.Id)){
            int index=items.FindIndex(a=>a.AccountKey==p.Key);
            if(index<0 && !p.Added)continue;
            var a=index<0 ? new AccountResetSnapshot(p.Key,p.Updated,[],null,[],p.Alias) : items[index];
            if(p.Alias.Length>0)a=a with{MaskedName=p.Alias};
            // A manual fallback belongs only to this account and never replaces a provider balance.
            if(p.Added || a.Windows.Length==0 && a.Credits==null && (p.Value!=null || p.Reset!=null)){
                var label=p.Value==null?null:$"剩余 {p.Value}{p.Unit}";
                AccountQuotaWindow[] windows=p.Reset is {} at ?
                    [new(0,at,p.Unit=="%" && p.Value!=null && double.TryParse(p.Value,NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture,out var percent) ? 100-percent : null,Remaining:label)] : [];
                a=a with{CheckedAt=p.Updated,Windows=windows,Credits=p.Reset==null?label:null,Manual=true};
            }
            if(index<0)items.Add(a);else items[index]=a;
        }
        return items.ToArray();
    }

    internal static string Label(AccountResetService s,AccountResetSnapshot a){
        string name=a.MaskedName??"历史账号";
        var all=List(s);
        return all.Count(x=>x.MaskedName==a.MaskedName)>1
            ? $"{name} #{Array.FindIndex(all,x=>x.AccountKey==a.AccountKey)+1}" : name;
    }
    internal static string State(AccountResetService s,AccountResetSnapshot a)=>
        a.Manual?"手填":s.CurrentKey!=a.AccountKey?"缓存":s.IsBuddy?
            a.Credits==null?"已识别":DateTimeOffset.UtcNow-a.CheckedAt<TimeSpan.FromSeconds(45)?"刚读取":"上次记录":
            s==AccountResetService.Claude?"状态栏":"当前";
    internal static string Kind(AccountQuotaWindow w)=>
        string.Join(" · ",new[]{w.Group,w.Minutes==0?(w.Group==null?"套餐":""):w.Name}.Where(t=>!string.IsNullOrWhiteSpace(t)));
    internal static string Remaining(AccountQuotaWindow w,DateTimeOffset now){
        if(w.ResetsAt<=now)return "周期已过，待更新";
        if(w.UsedPercent is >=0 and <=100 and double used)return $"剩余 {100-used:0.##}%";
        return w.Remaining??"余量未知";
    }
    internal static string Metric(AccountResetSnapshot a,DateTimeOffset now){
        if(a.Credits!=null)return a.Windows.Length>0 && a.Windows.All(w=>w.ResetsAt<=now)?"待更新 · 周期已过":a.Credits;
        var next=a.Windows.FirstOrDefault(w=>w.ResetsAt>now)??a.Windows.FirstOrDefault();
        return next==null ? a.Credits??"余量未知" : Remaining(next,now);
    }
    internal static string Stamp(DateTimeOffset dt)=>ResetCalendarService.Beijing(dt).ToString("MM-dd HH:mm");
    internal static string Details(AccountResetSnapshot a,DateTimeOffset now)=>string.Join("\n",a.Windows.Select(w=>
        $"{Kind(w)} · {Remaining(w,now)} · {Stamp(w.ResetsAt)} 重置"));
}
