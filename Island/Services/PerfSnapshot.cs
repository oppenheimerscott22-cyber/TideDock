using System.Collections.Generic;

namespace AI_Island.Services;

public class PerfSnapshot
{
	public double? CpuPct;

	public double? CpuFreqGhz;

	public double? MemPct;

	public double? MemUsedGb;

	public double? MemTotalGb;

	public double? GpuPct;

	public double? GpuMemPct;

	public double? GpuMemUsedGb;

	public double? GpuMemTotalGb;

	public double? GpuTemp;

	public double? GpuPower;

	// CPU 封装功耗(瓦)。由提权任务经 PawnIO 内核驱动直读 Intel RAPL,
	// null 表示驱动或权限不可用(此时界面显示 —,不会瞎编估算值)。
	public double? CpuPower;

	public double? CpuTemp;

	public double? NetDownKbs;

	public double? NetUpKbs;

	public List<(string disk, double usedPct, double freeTextGb)> Disks = new List<(string, double, double)>();

	public double? SmartLifePct;

	public string? SmartStatus;

	// 每块物理盘的 SMART 寿命(label 形如 "C:,D: KINGSTON…")
	public List<(string label, double? lifePct, double? tempC, int? pohH)> SmartDisks = new List<(string, double?, double?, int?)>();

	public double? BatteryPct;

	public bool? BatteryOnAc;

	public List<(string name, double pct)> TopApps = new List<(string, double)>();
}
