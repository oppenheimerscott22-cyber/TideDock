using System;

namespace AI_Island.Services;

public class CourseItem
{
	public string Id { get; set; } = Guid.NewGuid().ToString("N");

	public int Day { get; set; }

	public int Slot { get; set; }

	public string Name { get; set; } = "";

	public string Teacher { get; set; } = "";

	public string Location { get; set; } = "";

	public string Weeks { get; set; } = "";

	public string Periods { get; set; } = "";
}
