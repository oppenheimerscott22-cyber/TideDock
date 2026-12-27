using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AI_Island.Services;

public static class ScheduleService
{
	private static readonly object Lock = new object();

	private static List<ScheduleItem>? _cache;

	private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Island", "schedule.json");

	private static List<ScheduleItem> Load()
	{
		if (_cache != null)
		{
			return _cache;
		}
		lock (Lock)
		{
			if (_cache != null)
			{
				return _cache;
			}
			try
			{
				if (File.Exists(FilePath))
				{
					_cache = JsonSerializer.Deserialize<List<ScheduleItem>>(File.ReadAllText(FilePath)) ?? new List<ScheduleItem>();
				}
			}
			catch
			{
			}
			if (_cache == null)
			{
				_cache = new List<ScheduleItem>();
			}
		}
		return _cache;
	}

	private static void Save()
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
			File.WriteAllText(FilePath, JsonSerializer.Serialize(Load(), new JsonSerializerOptions
			{
				WriteIndented = true
			}));
		}
		catch
		{
		}
	}

	public static List<ScheduleItem> All()
	{
		return (from x in Load()
			orderby x.Date, x.Title
			select x).ToList();
	}

	public static List<ScheduleItem> Today()
	{
		return (from x in Load()
			where x.Date == DateTime.Now.ToString("yyyy-MM-dd")
			orderby x.Done, x.Title
			select x).ToList();
	}

	public static List<ScheduleItem> Since(DateTime from)
	{
		return (from x in All()
			where DateTime.TryParse(x.Date, out var result) && result >= @from.Date
			select x).ToList();
	}

	public static void Add(ScheduleItem item)
	{
		Load().Add(item);
		Save();
	}

	public static void Update(ScheduleItem item)
	{
		List<ScheduleItem> list = Load();
		int num = list.FindIndex((ScheduleItem x) => x.Id == item.Id);
		if (num >= 0)
		{
			list[num] = item;
		}
		Save();
	}

	public static void Delete(string id)
	{
		Load().RemoveAll((ScheduleItem x) => x.Id == id);
		Save();
	}
}
