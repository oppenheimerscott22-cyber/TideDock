using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExcelDataReader;

namespace AI_Island.Services;

public static class TimetableService
{
	private static TimetableData? _cache;

	public static readonly string[] DayNames;

	private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Island", "timetable.json");

	static TimetableService()
	{
		DayNames = new string[7] { "周一", "周二", "周三", "周四", "周五", "周六", "周日" };
		try
		{
			Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		}
		catch
		{
		}
	}

	public static TimetableData Load()
	{
		if (_cache != null)
		{
			return _cache;
		}
		try
		{
			if (File.Exists(FilePath))
			{
				_cache = JsonSerializer.Deserialize<TimetableData>(File.ReadAllText(FilePath));
			}
		}
		catch
		{
		}
		if (_cache == null)
		{
			_cache = new TimetableData();
		}
		return _cache;
	}

	public static void Save(TimetableData data)
	{
		data.UpdatedAt = DateTime.Now;
		_cache = data;
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
			File.WriteAllText(FilePath, JsonSerializer.Serialize(data, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
		}
		catch
		{
		}
	}

	public static void AddCourse(CourseItem c)
	{
		TimetableData timetableData = Load();
		timetableData.Courses.Add(c);
		Save(timetableData);
	}

	public static void UpdateCourse(CourseItem c)
	{
		TimetableData timetableData = Load();
		int num = timetableData.Courses.FindIndex((CourseItem x) => x.Id == c.Id);
		if (num >= 0)
		{
			timetableData.Courses[num] = c;
		}
		Save(timetableData);
	}

	public static void DeleteCourse(string id)
	{
		TimetableData timetableData = Load();
		timetableData.Courses.RemoveAll((CourseItem x) => x.Id == id);
		Save(timetableData);
	}

	public static List<CourseItem> TodayOf(TimetableData data)
	{
		int day = (int)(DateTime.Now.DayOfWeek + 6) % 7;
		return (from c in data.Courses
			where c.Day == day
			orderby c.Slot
			select c).ToList();
	}

	public static TimetableData? ParseText(string text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}
		string[] array = (text.Contains("\r\n") ? text.Split(new string[1] { "\r\n" }, StringSplitOptions.None) : text.Split('\n'));
		List<string[]> list = new List<string[]>();
		string[] array2 = array;
		foreach (string text2 in array2)
		{
			if (text2.Trim().Length != 0)
			{
				list.Add(text2.Contains('\t') ? text2.Split('\t') : new string[1] { text2 });
			}
		}
		return ParseMatrix(list);
	}

	public static TimetableData? ReadFile(string path)
	{
		try
		{
			using FileStream fileStream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
			using IExcelDataReader excelDataReader = ExcelReaderFactory.CreateReader(fileStream);
			List<string[]> list = new List<string[]>();
			while (true)
			{
				if (excelDataReader.Read())
				{
					string[] array = new string[excelDataReader.FieldCount];
					for (int i = 0; i < excelDataReader.FieldCount; i++)
					{
						array[i] = CellToString(excelDataReader.GetValue(i));
					}
					list.Add(array);
				}
				else if (!excelDataReader.NextResult())
				{
					break;
				}
			}
			return ParseMatrix(list);
		}
		catch
		{
			return null;
		}
	}

	private static string CellToString(object? v)
	{
		if (1 == 0)
		{
		}
		string result = ((v == null) ? "" : ((v is string text) ? text : ((v is double num) ? ((num == Math.Floor(num)) ? ((long)num).ToString(CultureInfo.InvariantCulture) : num.ToString(CultureInfo.InvariantCulture)) : ((v is DateTime dateTime) ? dateTime.ToString("yyyy-MM-dd") : ((!(v is bool)) ? (v.ToString() ?? "") : (((bool)v) ? "TRUE" : "FALSE"))))));
		if (1 == 0)
		{
		}
		return result;
	}

	public static TimetableData? ParseMatrix(IReadOnlyList<string[]> rawRows)
	{
		List<string[]> list = rawRows.Select((string[] r) => (r ?? Array.Empty<string>()).Select((string c) => (c ?? "").Trim()).ToArray()).ToList();
		int dayStart = -1;
		int? num = FindHeader(list, out dayStart);
		if (!num.HasValue || dayStart < 0)
		{
			return null;
		}
		TimetableData timetableData = new TimetableData();
		for (int num2 = 0; num2 < num.Value; num2++)
		{
			string text = string.Join(" ", list[num2]).Trim();
			if (text.Length > 0)
			{
				ExtractInfo(timetableData, text);
			}
		}
		int num3 = -1;
		bool flag = dayStart > 0;
		for (int num4 = num.Value + 1; num4 < list.Count; num4++)
		{
			string[] array = list[num4];
			string text2 = ((array.Length != 0) ? array[0] : "");
			if (text2.Contains("备注"))
			{
				for (int num5 = 1; num5 < array.Length; num5++)
				{
					if (array[num5].Length > 0)
					{
						timetableData.Note = array[num5];
					}
				}
				continue;
			}
			bool flag2 = false;
			for (int num6 = 0; num6 < 7; num6++)
			{
				if (dayStart + num6 < array.Length && array[dayStart + num6].Length > 0)
				{
					flag2 = true;
				}
			}
			if (!flag2 && text2.Length == 0)
			{
				continue;
			}
			num3++;
			string item = ((flag && text2.Length > 0) ? text2 : $"第{num3 + 1}大节");
			if (!timetableData.SlotNames.Contains(item))
			{
				timetableData.SlotNames.Add(item);
			}
			for (int num7 = 0; num7 < 7; num7++)
			{
				int num8 = dayStart + num7;
				if (num8 >= array.Length || array[num8].Length == 0)
				{
					continue;
				}
				foreach (string[] item2 in SplitBlocks(array[num8]))
				{
					CourseItem courseItem = ParseBlock(item2);
					if (courseItem != null)
					{
						courseItem.Day = num7;
						courseItem.Slot = num3;
						timetableData.Courses.Add(courseItem);
					}
				}
			}
		}
		if (timetableData.SlotNames.Count == 0)
		{
			return null;
		}
		return timetableData;
	}

	private static int? FindHeader(IReadOnlyList<string[]> rows, out int dayStart)
	{
		dayStart = -1;
		for (int i = 0; i < rows.Count; i++)
		{
			string[] array = rows[i];
			int num = -1;
			int num2 = 0;
			for (int j = 0; j < array.Length; j++)
			{
				int num3 = DayIndex(array[j]);
				if (num3 >= 0)
				{
					if (num < 0)
					{
						num = j;
					}
					num2++;
				}
			}
			if (num2 < 4 || num < 0)
			{
				continue;
			}
			bool flag = true;
			for (int k = 0; k < num2; k++)
			{
				if (num + k >= array.Length || DayIndex(array[num + k]) != k)
				{
					flag = false;
					break;
				}
			}
			if (flag)
			{
				dayStart = num;
				return i;
			}
		}
		return null;
	}

	private static List<string[]> SplitBlocks(string cell)
	{
		List<string[]> list = new List<string[]>();
		List<string> list2 = new List<string>();
		string[] array = cell.Replace("\r", "").Split('\n');
		foreach (string text in array)
		{
			string text2 = text.Trim();
			if (text2.Length == 0)
			{
				if (list2.Count > 0)
				{
					list.Add(list2.ToArray());
					list2.Clear();
				}
			}
			else
			{
				list2.Add(text2);
			}
		}
		if (list2.Count > 0)
		{
			list.Add(list2.ToArray());
		}
		return list;
	}

	private static CourseItem? ParseBlock(string[] lines)
	{
		CourseItem courseItem = new CourseItem();
		bool flag = true;
		foreach (string text in lines)
		{
			if (text.Length == 0)
			{
				continue;
			}
			if (flag)
			{
				flag = false;
				if (text.Contains('周') && text.Length <= 20)
				{
					courseItem.Weeks = text;
				}
				else if (text.StartsWith("["))
				{
					courseItem.Periods = text;
				}
				else if (IsLocation(text))
				{
					courseItem.Location = text;
				}
				else
				{
					courseItem.Name = text;
				}
			}
			else if (courseItem.Weeks.Length == 0 && text.Contains('周'))
			{
				courseItem.Weeks = text;
			}
			else if (courseItem.Periods.Length == 0 && (text.StartsWith("[") || text.Contains('节')))
			{
				courseItem.Periods = text;
			}
			else if (courseItem.Teacher.Length == 0 && IsTeacher(text))
			{
				courseItem.Teacher = text;
			}
			else if (courseItem.Location.Length == 0 && IsLocation(text))
			{
				courseItem.Location = text;
			}
			else if (courseItem.Name.Length == 0)
			{
				courseItem.Name = text;
			}
			else if (courseItem.Teacher.Length == 0)
			{
				courseItem.Teacher = text;
			}
			else if (courseItem.Location.Length == 0)
			{
				courseItem.Location = text;
			}
		}
		if (courseItem.Name.Length == 0 && courseItem.Weeks.Length == 0 && courseItem.Periods.Length == 0 && courseItem.Location.Length == 0)
		{
			return null;
		}
		if (courseItem.Name.Length == 0)
		{
			courseItem.Name = ((courseItem.Teacher.Length > 0) ? courseItem.Teacher : "课程");
		}
		return courseItem;
	}

	private static bool IsLocation(string s)
	{
		if (s.Length == 0)
		{
			return false;
		}
		if (s.Contains("网课") || s.Contains("线上"))
		{
			return true;
		}
		if (s.Contains("教学楼") || s.Contains("码头") || s.Contains("操场") || s.Contains("球场"))
		{
			return true;
		}
		if (s.EndsWith("馆") && !s.Contains("员"))
		{
			return true;
		}
		return Regex.IsMatch(s, "^[A-Za-z]{1,3}\\d{1,2}-\\d{1,4}$");
	}

	private static bool IsTeacher(string s)
	{
		if (s.Length == 0)
		{
			return false;
		}
		if (s.Contains('(') || s.Contains('（') || s.Contains(')') || s.Contains('）'))
		{
			return true;
		}
		return s.Contains("教授") || s.Contains("老师") || s.Contains("讲师") || s.Contains("师");
	}

	private static void ExtractInfo(TimetableData data, string txt)
	{
		Match match = Regex.Match(txt, "(\\S+)\\s*学生个人课表");
		if (match.Success && data.Student.Length == 0)
		{
			data.Student = match.Groups[1].Value;
		}
		match = Regex.Match(txt, "学年学期：?(\\S+)");
		if (match.Success && data.Term.Length == 0)
		{
			data.Term = match.Groups[1].Value;
		}
		match = Regex.Match(txt, "班级：?(\\S+)");
		if (match.Success && data.ClassName.Length == 0)
		{
			data.ClassName = match.Groups[1].Value;
		}
		match = Regex.Match(txt, "学院：?(\\S+)");
		if (match.Success && data.Student.Length != 0)
		{
		}
	}

	public static int DayIndex(string s)
	{
		if (string.IsNullOrEmpty(s))
		{
			return -1;
		}
		string text = s.Trim();
		if (1 == 0)
		{
		}
		int result;
		switch (text)
		{
		case "周一":
		case "星期一":
		case "礼拜一":
		case "Mon":
		case "Monday":
			result = 0;
			break;
		case "周二":
		case "星期二":
		case "礼拜二":
		case "Tue":
		case "Tues":
		case "Tuesday":
			result = 1;
			break;
		case "周三":
		case "星期三":
		case "礼拜三":
		case "Wed":
		case "Wednesday":
			result = 2;
			break;
		case "周四":
		case "星期四":
		case "礼拜四":
		case "Thu":
		case "Thur":
		case "Thurs":
		case "Thursday":
			result = 3;
			break;
		case "周五":
		case "星期五":
		case "礼拜五":
		case "Fri":
		case "Friday":
			result = 4;
			break;
		case "周六":
		case "星期六":
		case "礼拜六":
		case "Sat":
		case "Saturday":
			result = 5;
			break;
		case "周日":
		case "周天":
		case "星期日":
		case "星期天":
		case "礼拜日":
		case "礼拜天":
		case "Sun":
		case "Sunday":
			result = 6;
			break;
		default:
			result = -1;
			break;
		}
		if (1 == 0)
		{
		}
		return result;
	}
}
