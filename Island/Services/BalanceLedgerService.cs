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

	private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Island", "balance_ledger.json");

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
			File.WriteAllText(FilePath, JsonSerializer.Serialize(new LedgerFile
			{
				Entries = Load()
			}, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
			_lastWrite = DateTime.Now;
		}
		catch
		{
		}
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

	private static void Loop()
	{
		while (!App.ShuttingDown)
		{
			try
			{
				PollOnce();
			}
			catch
			{
			}
			for (int i = 0; i < 1; i++)
			{
				if (App.ShuttingDown)
				{
					break;
				}
				Thread.Sleep(60000);
			}
		}
	}

	private static void PollOnce()
	{
        if(!SuiteLink.Balances)return;
		double? num = QueryBalance();
		if (!num.HasValue)
		{

			return;
		}

		List<BalanceEntry> list = Load();
		lock (Lock)
		{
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
			if (Math.Abs(num3 - num.Value) < 0.005)
			{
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
		bool flag = num.Value < 10.0;
		long num4 = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		if (flag)
		{
			if (num4 - _lastLowAlert >= 1800)
			{
				_lastLowAlert = num4;
				UIBridge.BalanceNotice?.Invoke(num.Value, arg2: true);
			}
		}
		else
		{
			UIBridge.BalanceNotice?.Invoke(num.Value, arg2: false);
		}
	}

	private static double? QueryBalance()
	{
		try
		{
			string apiKey = VisionService.ApiKey;
			if (string.IsNullOrEmpty(apiKey))
			{

				return null;
			}

			using HttpClient httpClient = new HttpClient(new HttpClientHandler
			{
				UseProxy = false,
				Proxy = null
			})
			{
				Timeout = TimeSpan.FromSeconds(20L)
			};
			httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
			using HttpResponseMessage httpResponseMessage = httpClient.GetAsync("https://api.deepseek.com/user/balance").Result;
			string result = httpResponseMessage.Content.ReadAsStringAsync().Result;
			if (!httpResponseMessage.IsSuccessStatusCode)
			{

				return null;
			}
			using JsonDocument jsonDocument = JsonDocument.Parse(result);
			if (!jsonDocument.RootElement.TryGetProperty("balance_infos", out var value))
			{
				return null;
			}
			foreach (JsonElement item in value.EnumerateArray())
			{
				if (item.TryGetProperty("currency", out var value2) && value2.GetString() == "CNY" && item.TryGetProperty("total_balance", out var value3))
				{
					string s = ((value3.ValueKind == JsonValueKind.String) ? value3.GetString() : value3.GetRawText());
					if (double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var result2))
					{
						return result2;
					}
				}
			}
			return null;
		}
		catch (Exception ex)
		{

			return null;
		}
	}

	public static (double? balance, double today, double d7, double d30) Summary()
	{
        if(!SuiteLink.Balances)return (null,0,0,0);
		List<BalanceEntry> list = Load();
		lock (Lock)
		{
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
		int val = ((list.Count > 0) ? 1 : 0);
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
		return Math.Round(num, 2);
	}
}
