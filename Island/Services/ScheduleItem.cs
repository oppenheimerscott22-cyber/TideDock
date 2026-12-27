using System;

namespace AI_Island.Services;

public class ScheduleItem
{
	public string Id { get; set; } = Guid.NewGuid().ToString("N");

	public string Date { get; set; } = DateTime.Now.ToString("yyyy-MM-dd");

	public string Title { get; set; } = "";

	public string Note { get; set; } = "";

	public bool Done { get; set; }
}
