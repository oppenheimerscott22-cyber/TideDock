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
		"qwen_balance_ledger.json");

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
			File.WriteAllText(FilePath, JsonSerializer.Serialize(new LedgerFile
			{
				Entries = Load()
			}, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
		}
		catch
		{
		}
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
			for (int i = 0; i < PollSeconds; i++)
			{
				if (App.ShuttingDown)
				{
					break;
				}
				Thread.Sleep(1000);
			}
		}
	}

	private static void PollOnce()
	{
        if(!SuiteLink.Balances)return;
		double? value = QueryBalance();
		if (!value.HasValue)
		{

			return;
		}

		List<BalanceEntry> list = Load();
		lock (Lock)
		{
			double previous = list.Count > 0 ? list[list.Count - 1].Balance : double.MinValue;
			if (Math.Abs(previous - value.Value) < 0.005)
			{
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
	private static double? QueryBalance()
	{
		try
		{
			(string ak, string sk)? creds = ResolveCredentials();
			if (creds == null)
			{

				return null;
			}

			var parameters = new SortedDictionary<string, string>(StringComparer.Ordinal)
			{
				["AccessKeyId"] = creds.Value.ak,
				["Action"] = "QueryAccountBalance",
				["Format"] = "JSON",
				["SignatureMethod"] = "HMAC-SHA1",
				["SignatureNonce"] = Guid.NewGuid().ToString("N"),
				["SignatureVersion"] = "1.0",
				["Timestamp"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
				["Version"] = ApiVersion
			};
			string canonical = string.Join("&", parameters.Select(
				kv => Pct(kv.Key) + "=" + Pct(kv.Value)));
			string stringToSign = "GET&%2F&" + Pct(canonical);
			string signature;
			using (HMACSHA1 hmac = new HMACSHA1(Encoding.UTF8.GetBytes(creds.Value.sk + "&")))
			{
				signature = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(stringToSign)));
			}
			string url = Endpoint + "?" + canonical + "&Signature=" + Pct(signature);

			using HttpClient http = new HttpClient(new HttpClientHandler
			{
				UseProxy = false,
				Proxy = null
			})
			{
				Timeout = TimeSpan.FromSeconds(20L)
			};
			http.DefaultRequestHeaders.Add("User-Agent", "AI-Island/1.0");
			string body = http.GetStringAsync(url).Result;
			using JsonDocument doc = JsonDocument.Parse(body);
			if (!doc.RootElement.TryGetProperty("Data", out JsonElement data))
			{

				return null;
			}
			foreach (string field in new[] { "AvailableAmount", "AvailableCashAmount", "AvailableAmountInCNY" })
			{
				if (data.TryGetProperty(field, out JsonElement amount))
				{
					string text = amount.ValueKind == JsonValueKind.String ? amount.GetString() ?? "" : amount.GetRawText();
					if (double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out double parsed))
					{
						return parsed;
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

	/// <summary>RFC3986 百分号编码，等价于 Python urllib.parse.quote(s, safe="")。</summary>
	private static string Pct(string value)
	{
		return Uri.EscapeDataString(value);
	}

	private static string Head(string text)
	{
		return text.Length <= 160 ? text : text.Substring(0, 160);
	}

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
        List<BalanceEntry> list = Load();
		lock (Lock)
		{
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
		int start = 1;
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
		return Math.Round(total, 2);
	}
}
