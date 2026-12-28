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

	public string? GpuName;
	public bool SharedGpuMemory;
	public double? GpuPowerPercent;
	public double? SystemZoneTemp;

	public double? GpuMemPct;

	public double? GpuMemUsedGb;

	public double? GpuMemTotalGb;

	public double? GpuTemp;

	public double? GpuPower;

	// Windows Energy Meter 的封装功耗（瓦），不使用估算或整机电量。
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
