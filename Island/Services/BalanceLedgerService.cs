using TideAccounts;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;

namespace AI_Island.Services;

public static class BalanceLedgerService
{
	private class LedgerFile
	{
		public List<BalanceEntry> Entries { get; set; } = new List<BalanceEntry>();
	}

	public class BalanceEntry
	{
		public long Ts { get; set; }

		public double Balance { get; set; }
	}

	private static readonly object Lock = new object();

	private static List<BalanceEntry>? _entries;

	private static DateTime _lastWrite;

	private static double? _currencyRate = 1.0;

	private static long _lastLowAlert;

	private static long _nextAttempt;

	private static bool _started;

	private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Island", "balance_ledger"+(book==""?"":"_"+book)+".json");

	private static List<BalanceEntry> Load()
	{
		if (_entries != null)
		{
			return _entries;
		}
		lock (Lock)
		{
			if (_entries != null)
			{
				return _entries;
			}
			try
			{
				if (File.Exists(FilePath))
				{
					_entries = JsonSerializer.Deserialize<LedgerFile>(File.ReadAllText(FilePath))?.Entries ?? new List<BalanceEntry>();
				}
			}
			catch
			{
			}
			if (_entries == null)
			{
				_entries = new List<BalanceEntry>();
			}
			SortAndPrune();
		}
		return _entries;
	}

	private static void SortAndPrune()
	{
		if (_entries != null)
		{
			_entries.Sort((BalanceEntry a, BalanceEntry b) => a.Ts.CompareTo(b.Ts));
			long cutoff = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 15724800;
			_entries.RemoveAll((BalanceEntry x) => x.Ts < cutoff);
		}
	}

	private static void Save()
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
			File.WriteAllText(FilePath+".new", JsonSerializer.Serialize(new LedgerFile
			{
				Entries = Load()
			}, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
            File.Move(FilePath+".new",FilePath,true);
			_lastWrite = DateTime.Now;
		}
		catch { Status+=" · 账本保存失败"; }
    }

    public static void Start()
	{
		if (!_started)
		{
			_started = true;
			Thread thread = new Thread(Loop)
			{
				IsBackground = true,
				Name = "BalanceLedger"
			};
			thread.Start();
		}
	}

	private static string book="";
    private static Entry Current(){
        if(Vault.Safe(false) is {} stored)return stored;
        return new Entry{Enabled=true,Secret=VisionService.ApiKey};
    }
    private static void SelectBook(string id){
        if(book==id)return;
        book=id;
        _entries=null;
    }
    internal static volatile string Status="等待查询";
    private static void Loop(){
        using var changed=new EventWaitHandle(false,EventResetMode.AutoReset,Vault.Signal(false));
        while(!App.ShuttingDown){
            try{PollOnce();}catch{Status="查询失败 · 请检查权限或网络";}
            if(SuiteLink.Balances)System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(()=>AI_Island.Views.PopupPageWindow.SyncOptions()));
            if(changed.WaitOne(60000)){
                UIBridge.BalanceChanged?.Invoke(double.NaN);
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(()=>AI_Island.Views.PopupPageWindow.SyncOptions()));
            }
        }
    }
    private static void PollOnce(){
        if(!SuiteLink.Balances)return;
        var entry=Current();
        if(!entry.Ready){Status="未配置或已停用";return;}
        double? num=Vault.Verify(false,entry);
        if(!num.HasValue||!SuiteLink.Balances){Status="查询失败 · 显示上次记录";return;}
        
        lock(Lock){
            var latest=Current();
            if(!latest.Ready||latest.Book!=entry.Book)return;
            BalanceFeed.Alert("DeepSeek",entry.Book,num.Value);
            SelectBook(entry.Book);
            List<BalanceEntry> list=Load();
            double change=list.Count>0?Math.Max(0,list[^1].Balance-num.Value):0;
            BalanceFeed.Budget("DeepSeek",entry.Book,num.Value,SpendSince(list,new DateTimeOffset(DateTime.Today).ToUnixTimeSeconds())+change);
            var now=DateTimeOffset.Now;
            Status="已查询 "+now.ToString("MM-dd HH:mm:ss");
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(Path.ChangeExtension(FilePath,".last-ok"),now.ToString("O"));
            } catch { Status+=" · 无法写入查询时间"; }
            
			double num2;
			if (list.Count <= 0)
			{
				num2 = double.MinValue;
			}
			else
			{
				num2 = list[list.Count - 1].Balance;
			}
			double num3 = num2;
			if (Math.Abs(num3 - num.Value) < 0.0000001)
			{
                // Keep one fresh baseline per day, not one duplicate ledger entry per poll.
                if(list.Count>0 && now.ToUnixTimeSeconds()-list[^1].Ts >= 86400){
                    list.Add(new BalanceEntry{Ts=now.ToUnixTimeSeconds(),Balance=num.Value});
                    SortAndPrune();
                    Save();
                }
                UIBridge.BalanceChanged?.Invoke(num.Value);
                return;
			}
			list.Add(new BalanceEntry
			{
				Ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
				Balance = num.Value
			});
			SortAndPrune();
			Save();
		}
		UIBridge.BalanceChanged?.Invoke(num.Value);
		
	}

	public static (double? balance, double today, double d7, double d30) Summary()
	{
        if(!SuiteLink.Balances)return (null,0,0,0);
		lock(Lock){
            var entry=Current();
            if(!entry.Ready)return (null,0,0,0);
            SelectBook(entry.Book);
            var list=Load();
			double? num;
			if (list.Count <= 0)
			{
				num = null;
			}
			else
			{
				num = list[list.Count - 1].Balance;
			}
			double? item = num;
			if (list.Count == 0)
			{
				return (balance: item, today: 0.0, d7: 0.0, d30: 0.0);
			}
			double item2 = SpendSince(list, new DateTimeOffset(DateTime.Today).ToUnixTimeSeconds());
			double item3 = SpendSince(list, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 604800);
			double item4 = SpendSince(list, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 2592000);
			return (balance: item, today: item2, d7: item3, d30: item4);
		}
	}

	private static double SpendSince(List<BalanceEntry> list, long sinceSec)
	{
		double num = 0.0;
		int val = list.Count;
		for (int i = 0; i < list.Count; i++)
		{
			if (list[i].Ts >= sinceSec)
			{
				val = Math.Max(1, i);
				break;
			}
		}
		for (int j = Math.Max(1, val); j < list.Count; j++)
		{
			double num2 = list[j - 1].Balance - list[j].Balance;
			if (num2 > 0.0)
			{
				num += num2;
			}
		}
		return Math.Round(num, 4);
	}
}
