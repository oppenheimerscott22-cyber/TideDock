using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace AI_Island.Services;

public static class VisionService
{
	private static readonly HttpClient Http = new HttpClient(new HttpClientHandler
	{
		AllowAutoRedirect = false,
        UseProxy = false,
		Proxy = null
	})
	{
		Timeout = TimeSpan.FromSeconds(120L)
	};


	private static string? _baseUrl;

	private static string? _apiKey;

	private static string? _model;

	public static string BaseUrl => _baseUrl ?? (_baseUrl = ReadBaseUrl());

	public static string ApiKey => _apiKey ?? (_apiKey = ReadKey());

	public static string Model => _model ?? (_model = ReadModel());

	private static string ReadBaseUrl()
	{
		string text = ConfigService.Get("baseURL");
		if (!string.IsNullOrEmpty(text))
		{
			return text;
		}
		text = Environment.GetEnvironmentVariable("DEEPSEEK_BASE_URL");
		if (!string.IsNullOrEmpty(text))
		{
			return text;
		}
		return "https://api.deepseek.com/anthropic";
	}

	private static string ReadModel()
	{
		string text = ConfigService.Get("model");
		if (!string.IsNullOrEmpty(text))
		{
			return text;
		}
		return "deepseek-v4-flash-vision-exp";
	}

	private static string ReadKey() => ConfigService.Get("apiKey") ?? Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY") ?? "";

	public static async Task<(string text, string usage)> AnalyzeAsync(string imageB64, string prompt)
	{
		if(!SuiteLink.Cloud || !SuiteLink.Messages)throw new InvalidOperationException("请先开启云端识别");
        string key = ApiKey;
		if (string.IsNullOrEmpty(key))
		{
			throw new InvalidOperationException("未找到 API Key(AI-Island/config.json 或环境变量)");
		}
		string baseUrl = BaseUrl.TrimEnd('/');
		if(!Uri.TryCreate(baseUrl,UriKind.Absolute,out var uri) || uri.Scheme!="https" || uri.Host!="api.deepseek.com" || !uri.IsDefaultPort || uri.UserInfo.Length!=0)
            throw new InvalidOperationException("云端识别仅支持 DeepSeek 官方接口");
        var body = new
		{
			model = Model,
			max_tokens = 1024,
			messages = new[]
			{
				new
				{
					role = "user",
					content = new object[2]
					{
						new
						{
							type = "text",
							text = prompt
						},
						new
						{
							type = "image",
							source = new
							{
								type = "base64",
								media_type = "image/jpeg",
								data = imageB64
							}
						}
					}
				}
			}
		};
		HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/v1/messages")
		{
			Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
		};
		req.Headers.TryAddWithoutValidation("x-api-key", key);
		req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
		using HttpResponseMessage resp = await Http.SendAsync(req);
		string raw = await resp.Content.ReadAsStringAsync();
		if (!resp.IsSuccessStatusCode)
		{
			throw new InvalidOperationException($"API 请求失败 HTTP {(int)resp.StatusCode}: {Trunc(raw, 400)}");
		}
		using JsonDocument doc = JsonDocument.Parse(raw);
		StringBuilder sb = new StringBuilder();
		if (doc.RootElement.TryGetProperty("content", out var content))
		{
			foreach (JsonElement b in content.EnumerateArray())
			{
				if (b.TryGetProperty("type", out var t) && t.GetString() == "text" && b.TryGetProperty("text", out var tx))
				{
					sb.Append(tx.GetString());
				}
				t = default(JsonElement);
				tx = default(JsonElement);
			}
		}
		string text = sb.ToString().Trim();
		if (text.Length == 0)
		{
			throw new InvalidOperationException("API 返回空内容");
		}
		string usage = (doc.RootElement.TryGetProperty("usage", out var u) ? u.GetRawText() : "{}");
		return (text: text, usage: usage);
	}

	private static string Trunc(string s, int n)
	{
		return (s.Length <= n) ? s : s.Substring(0, n);
	}
}
