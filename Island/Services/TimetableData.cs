using System;
using System.Collections.Generic;

namespace AI_Island.Services;

public class TimetableData
{
	public string Student { get; set; } = "";

	public string Term { get; set; } = "";

	public string ClassName { get; set; } = "";

	public string Note { get; set; } = "";

	public List<string> SlotNames { get; set; } = new List<string>();

	public List<CourseItem> Courses { get; set; } = new List<CourseItem>();

	public DateTime UpdatedAt { get; set; } = DateTime.Now;
}
