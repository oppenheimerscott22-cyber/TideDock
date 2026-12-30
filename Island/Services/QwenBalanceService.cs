using TideAccounts;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace AI_Island.Services;

/// <summary>
/// 千问（阿里云账户）余额账本。
///
/// 与 <see cref="BalanceLedgerService"/> 完全同构：每 120s 通过阿里云 BSS OpenAPI
/// 的 QueryAccountBalance 取一次账户可用余额，写入独立账本文件；再用余额差分
/// 算出「今日 / 7天 / 30天」的消耗。面板里与 DeepSeek 余额并排显示。
///
/// </summary>
public static class QwenBalanceService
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

	private static bool _started;


	/// <summary>轮询间隔（秒）。阿里云 BSS 有调用频率限制，这里比 DeepSeek 那路更保守。</summary>
	private const int PollSeconds = 120;

	/// <summary>阿里云 BSS 端点与固定参数。</summary>
	private const string Endpoint = "https://business.aliyuncs.com/";
	private const string ApiVersion = "2017-12-14";

	private static string FilePath => Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
		"AI-Island",
		"qwen_balance_ledger"+(book==""?"":"_"+book)+".json");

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
					_entries = JsonSerializer.Deserialize<LedgerFile>(File.ReadAllText(FilePath))?.Entries
						?? new List<BalanceEntry>();
				}
			}
			catch
			{
			}
			_entries ??= new List<BalanceEntry>();
			SortAndPrune();
		}
		return _entries;
	}

	private static void SortAndPrune()
	{
		if (_entries == null)
		{
			return;
		}
		_entries.Sort((BalanceEntry a, BalanceEntry b) => a.Ts.CompareTo(b.Ts));
		long cutoff = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 15724800;
		_entries.RemoveAll((BalanceEntry x) => x.Ts < cutoff);
	}

	private static void Save()
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
			File.WriteAllText(FilePath+".new", JsonSerializer.Serialize(new LedgerFile
			{
				Entries = Load()
			}, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
            File.Move(FilePath+".new",FilePath,true);
		}
		catch { Status+=" · 账本保存失败"; }
    }

    public static void Start()
	{
		if (_started)
		{
			return;
		}
		_started = true;
		Thread thread = new Thread(Loop)
		{
			IsBackground = true,
			Name = "QwenBalanceLedger"
		};
		thread.Start();
	}

	private static string book="";
    private static Entry Current(){
        if(Vault.Safe(true) is {} stored)return stored;
        var pair=ResolveCredentials(); return new Entry{Enabled=true,Id=pair?.ak??"",Secret=pair?.sk??""};
    }
    private static void SelectBook(string id){
        if(book==id)return;
        book=id;
        _entries=null;
    }
    internal static volatile string Status="等待查询";
    private static void Loop(){
        using var changed=new EventWaitHandle(false,EventResetMode.AutoReset,Vault.Signal(true));
        while(!App.ShuttingDown){
            try{PollOnce();}catch{Status="查询失败 · 请检查权限或网络";}
            if(SuiteLink.Balances)System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(()=>AI_Island.Views.PopupPageWindow.SyncOptions()));
            if(changed.WaitOne(120000)){
                UIBridge.QwenBalanceChanged?.Invoke(double.NaN);
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(()=>AI_Island.Views.PopupPageWindow.SyncOptions()));
            }
        }
    }
    private static void PollOnce(){
        if(!SuiteLink.Balances)return;
        var entry=Current();
        if(!entry.Ready){Status="未配置或已停用";return;}
        double? value=Vault.Verify(true,entry);
        if(!value.HasValue||!SuiteLink.Balances){Status="查询失败 · 显示上次记录";return;}
        
        lock(Lock){
            var latest=Current();
            if(!latest.Ready||latest.Book!=entry.Book)return;
            BalanceFeed.Alert("Aliyun",entry.Book,value.Value);
            SelectBook(entry.Book);
            List<BalanceEntry> list=Load();
            double change=list.Count>0?Math.Max(0,list[^1].Balance-value.Value):0;
            BalanceFeed.Budget("Aliyun",entry.Book,value.Value,SpendSince(list,new DateTimeOffset(DateTime.Today).ToUnixTimeSeconds())+change);
            var now=DateTimeOffset.Now;
            Status="已查询 "+now.ToString("MM-dd HH:mm:ss");
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(Path.ChangeExtension(FilePath,".last-ok"),now.ToString("O"));
            } catch { Status+=" · 无法写入查询时间"; }
            
			double previous = list.Count > 0 ? list[list.Count - 1].Balance : double.MinValue;
			if (Math.Abs(previous - value.Value) < 0.0000001)
			{
                // Keep one fresh baseline per day, not one duplicate ledger entry per poll.
                if(list.Count>0 && now.ToUnixTimeSeconds()-list[^1].Ts >= 86400){
                    list.Add(new BalanceEntry{Ts=now.ToUnixTimeSeconds(),Balance=value.Value});
                    SortAndPrune();
                    Save();
                }
                UIBridge.QwenBalanceChanged?.Invoke(value.Value);
                return;
			}
			list.Add(new BalanceEntry
			{
				Ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
				Balance = value.Value
			});
			SortAndPrune();
			Save();
		}
		UIBridge.QwenBalanceChanged?.Invoke(value.Value);
	}

	/// <summary>账户可用余额（人民币）。读不到凭据或请求失败时返回 null。</summary>
	private static (string ak, string sk)? ResolveCredentials()
	{
		string? ak = ConfigService.Get("qwenAccessKeyId");
		string? sk = ConfigService.Get("qwenAccessKeySecret");
		if (!string.IsNullOrWhiteSpace(ak) && !string.IsNullOrWhiteSpace(sk))
		{
			return (ak!.Trim(), sk!.Trim());
		}

		foreach ((string akName, string skName) in new[]
		{
			("ALIBABA_CLOUD_ACCESS_KEY_ID", "ALIBABA_CLOUD_ACCESS_KEY_SECRET"),
			("ALIYUN_ACCESS_KEY_ID", "ALIYUN_ACCESS_KEY_SECRET")
		})
		{
			string envAk = Environment.GetEnvironmentVariable(akName)?.Trim() ?? "";
			string envSk = Environment.GetEnvironmentVariable(skName)?.Trim() ?? "";
			if (envAk.Length > 0 && envSk.Length > 0)
			{
				return (envAk, envSk);
			}
		}

		return null;
    }

	/// <summary>余额 + 今日/7天/30天消耗，与 DeepSeek 账本同一口径。</summary>
	public static (double? balance, double today, double d7, double d30) Summary()
	{
		if(!SuiteLink.Balances)return (null,0,0,0);
        lock(Lock){
            var entry=Current();
            if(!entry.Ready)return (null,0,0,0);
            SelectBook(entry.Book);
            var list=Load();
			double? current = list.Count > 0 ? list[list.Count - 1].Balance : null;
			if (list.Count == 0)
			{
				return (current, 0.0, 0.0, 0.0);
			}
			double today = SpendSince(list, new DateTimeOffset(DateTime.Today).ToUnixTimeSeconds());
			double d7 = SpendSince(list, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 604800);
			double d30 = SpendSince(list, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 2592000);
			return (current, today, d7, d30);
		}
	}

	private static double SpendSince(List<BalanceEntry> list, long sinceSec)
	{
		double total = 0.0;
		int start = list.Count;
		for (int i = 0; i < list.Count; i++)
		{
			if (list[i].Ts >= sinceSec)
			{
				start = Math.Max(1, i);
				break;
			}
		}
		for (int j = Math.Max(1, start); j < list.Count; j++)
		{
			double drop = list[j - 1].Balance - list[j].Balance;
			if (drop > 0.0)
			{
				total += drop;
			}
		}
		return Math.Round(total, 4);
	}
}
