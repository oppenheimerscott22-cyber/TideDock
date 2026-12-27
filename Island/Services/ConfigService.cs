using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace AI_Island.Services;

public static class ConfigService
{
	private static Dictionary<string, string>? _cfg;

	private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Island", "config.json");

	private static Dictionary<string, string> Load()
	{
		if (_cfg != null)
		{
			return _cfg;
		}
		try
		{
			if (File.Exists(FilePath))
			{
				_cfg = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? new Dictionary<string, string>();
			}
		}
		catch
		{
		}
		if (_cfg == null)
		{
			_cfg = new Dictionary<string, string>();
		}
		
		return _cfg;
	}

	public static string? Get(string key)
	{
		Load().TryGetValue(key, out string value);
		return value;
	}

	public static void Set(string key, string value)
	{
		Load()[key] = value;
		Save();
	}

	private static void Save()
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
			File.WriteAllText(FilePath, JsonSerializer.Serialize(_cfg, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
		}
		catch
		{
		}
	}
}
