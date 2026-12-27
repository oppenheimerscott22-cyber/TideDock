using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;

namespace AI_Island.Services;

public static class PerfService
{
	private struct SYSTEM_POWER_STATUS
	{
		public byte ACLineStatus;

		public byte BatteryFlag;

		public byte BatteryLifePercent;

		public byte SystemStatusFlag;

		public uint BatteryLifeTime;

		public uint BatteryFullLifeTime;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct MEMORYSTATUSEX
	{
		public uint dwLength;

		public uint dwMemoryLoad;

		public ulong ullTotalPhys;

		public ulong ullAvailPhys;

		public ulong ullTotalPageFile;

		public ulong ullAvailPageFile;

		public ulong ullTotalVirtual;

		public ulong ullAvailVirtual;

		public ulong ullAvailExtendedVirtual;
	}

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

	private static PerformanceCounter? _cpu;

	private static readonly object InitLock = new object();

	private static bool _initialized;

	private static bool _cpuPrimed;

	private static PerformanceCounter? _cpuFreq;

	private static bool _cpuFreqPrimed;

	private static readonly Dictionary<string, PerformanceCounter> NetDownCounters = new Dictionary<string, PerformanceCounter>(StringComparer.OrdinalIgnoreCase);

	private static readonly Dictionary<string, PerformanceCounter> NetUpCounters = new Dictionary<string, PerformanceCounter>(StringComparer.OrdinalIgnoreCase);

	private static bool _netInit;

	private static readonly object DiskLogLock = new object();

	private static readonly HashSet<string> LoggedDiskIssues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private static readonly object GpuLock = new object();

	private static double? _lastGpu;

	// SMART 盘集合诊断:仅在盘数/标签变化(如某盘掉线)时打印一次,避免每 2 秒刷屏
	private static string? _lastSmartSig;

	// 诊断:CPU 功耗读数"可用/不可用"上次的状态(数值本身每秒都在变,只记录翻转)
	private static bool? _lastCpuPowerAvail;

	private static string? _lastSmartDiagnostic;

	private static long _lastHardwareProbeRequestMs;

	// Keep the always-on island independent of the full performance panel.
	internal static uint? MemoryLoad()
	{
		var info = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
		return GlobalMemoryStatusEx(ref info) ? info.dwMemoryLoad : null;
	}

	public static PerfSnapshot Snapshot()
	{
		Init();
		PerfSnapshot perfSnapshot = new PerfSnapshot();
		try
		{
			if (_cpu != null)
			{
				if (!_cpuPrimed)
				{
					_cpu.NextValue();
					_cpuPrimed = true;
				}
				else
				{
					perfSnapshot.CpuPct = Round(_cpu.NextValue());
				}
			}
			else
			{
				perfSnapshot.CpuPct = ReadCpuLoadWmi();
			}
		}
		catch
		{
		}
		try
		{
			perfSnapshot.MemPct = ReadMem(perfSnapshot);
		}
		catch
		{
		}
		try
		{
			ReadCpuFreqAndTemp(perfSnapshot);
		}
		catch
		{
		}
		try
		{
			ReadDisks(perfSnapshot);
		}
		catch
		{
		}
		try
		{
			ReadNet(perfSnapshot);
		}
		catch
		{
		}
		try
		{
			ReadBattery(perfSnapshot);
		}
		catch
		{
		}
		try
		{
			ReadSmartLife(perfSnapshot);
		}
		catch
		{
		}
		try
		{
			ReadTopApps(perfSnapshot);
		}
		catch
		{
		}
		Gpu(perfSnapshot);
		return perfSnapshot;
	}

	public static void Init()
	{
		lock (InitLock)
		{
			if (_initialized)
			{
				return;
			}
			try
			{
				_cpu = new PerformanceCounter("Processor", "% Processor Time", "_Total");
			}
			catch
			{
				_cpu = null;
			}
			_initialized = true;
		}
	}

	private static double? ReadCpuLoadWmi()
	{
		try
		{
			using ManagementObjectSearcher managementObjectSearcher = new ManagementObjectSearcher("SELECT LoadPercentage FROM Win32_Processor");
			double num = 0.0;
			int num2 = 0;
			foreach (ManagementBaseObject item in managementObjectSearcher.Get())
			{
				num += Convert.ToDouble(item["LoadPercentage"]);
				num2++;
			}
			if (num2 > 0)
			{
				return Math.Round(num / (double)num2);
			}
		}
		catch
		{
		}
		return null;
	}

	private static double? ReadMem(PerfSnapshot s)
	{
		try
		{
			MEMORYSTATUSEX mEMORYSTATUSEX = default(MEMORYSTATUSEX);
			mEMORYSTATUSEX.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
			if (GlobalMemoryStatusEx(ref mEMORYSTATUSEX))
			{
				double num = mEMORYSTATUSEX.ullTotalPhys / 1073741824.0;
				double num2 = mEMORYSTATUSEX.ullAvailPhys / 1073741824.0;
				double num3 = Math.Max(0.0, num - num2);
				s.MemTotalGb = Math.Round(num, 1);
				s.MemUsedGb = Math.Round(num3 * 10.0) / 10.0;
				s.MemPct = (num > 0.0) ? Math.Round(num3 / num * 100.0) : ((double)mEMORYSTATUSEX.dwMemoryLoad);
				return s.MemPct;
			}
		}
		catch
		{
		}
		return null;
	}

	private static void ReadCpuFreqAndTemp(PerfSnapshot s)
	{
		// ---- 频率：优先取实时频率（Processor Information\Actual Frequency，单位 MHz）----
		try
		{
			if (_cpuFreq == null)
			{
				_cpuFreq = new PerformanceCounter("Processor Information", "Actual Frequency", "_Total");
			}
			if (!_cpuFreqPrimed)
			{
				_cpuFreq.NextValue();
				_cpuFreqPrimed = true;
			}
			else
			{
				double num = _cpuFreq.NextValue();
				if (num > 0.0)
				{
					s.CpuFreqGhz = Math.Round(num / 1000.0, 2);
				}
			}
		}
		catch
		{
			_cpuFreq = null;
		}
		// 回退 1：WMI ProcessorFrequency（注意实例名是 "_Total"，大小写敏感比较会漏掉）
		if (!s.CpuFreqGhz.HasValue)
		{
			try
			{
				using ManagementObjectSearcher managementObjectSearcher = new ManagementObjectSearcher("SELECT Name,ProcessorFrequency FROM Win32_PerfFormattedData_Counters_ProcessorInformation");
				foreach (ManagementBaseObject item in managementObjectSearcher.Get())
				{
					ManagementObject managementObject = (ManagementObject)item;
					string text = Convert.ToString(managementObject["Name"]) ?? "";
					if (text.Equals("_Total", StringComparison.OrdinalIgnoreCase) || text.EndsWith("_Total", StringComparison.OrdinalIgnoreCase))
					{
						double num2 = Convert.ToDouble(managementObject["ProcessorFrequency"]);
						if (num2 > 0.0)
						{
							s.CpuFreqGhz = Math.Round(num2 / 1000.0, 2);
							break;
						}
					}
				}
			}
			catch
			{
			}
		}
		// 回退 2：标称频率 × % Processor Performance
		if (!s.CpuFreqGhz.HasValue)
		{
			try
			{
				double num3 = 0.0;
				using (ManagementObjectSearcher managementObjectSearcher2 = new ManagementObjectSearcher("SELECT MaxClockSpeed FROM Win32_Processor"))
				{
					foreach (ManagementBaseObject item2 in managementObjectSearcher2.Get())
					{
						num3 = Math.Max(num3, Convert.ToDouble(((ManagementObject)item2)["MaxClockSpeed"]));
					}
				}
				if (num3 > 0.0)
				{
					double num4 = 100.0;
					try
					{
						using PerformanceCounter performanceCounter = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total");
						performanceCounter.NextValue();
						Thread.Sleep(120);
						num4 = performanceCounter.NextValue();
					}
					catch
					{
					}
					s.CpuFreqGhz = Math.Round(num3 * num4 / 100.0 / 1000.0, 2);
				}
			}
			catch
			{
			}
		}
		// ---- 温度：优先用性能计数器（PDH，不依赖 WMI / System.Management）----
		double num5 = 0.0;
		try
		{
			PerformanceCounterCategory performanceCounterCategory = new PerformanceCounterCategory("Thermal Zone Information");
			foreach (string text in performanceCounterCategory.GetInstanceNames())
			{
				try
				{
					using PerformanceCounter performanceCounter = new PerformanceCounter("Thermal Zone Information", "High Precision Temperature", text);
					double num6 = performanceCounter.NextValue();
					if (num6 <= 0.0)
					{
						num6 = performanceCounter.NextValue();
					}
					if (num6 > 0.0 && num6 < 4000.0)
					{
						num5 = Math.Max(num5, num6 / 10.0 - 273.15);
					}
				}
				catch
				{
				}
			}
		}
		catch
		{
		}
		// 回退 1：WMI raw 热区（HighPrecisionTemperature 为十分之一开尔文）
		if (num5 <= 0.0)
		{
			try
			{
				using ManagementObjectSearcher managementObjectSearcher3 = new ManagementObjectSearcher("SELECT * FROM Win32_PerfRawData_Counters_ThermalZoneInformation");
				foreach (ManagementBaseObject item3 in managementObjectSearcher3.Get())
				{
					double num7 = Convert.ToDouble(((ManagementObject)item3)["HighPrecisionTemperature"]);
					if (num7 > 0.0 && num7 < 4000.0)
					{
						num5 = Math.Max(num5, num7 / 10.0 - 273.15);
					}
				}
			}
			catch
			{
			}
		}
		// 回退 2：WMI formatted 热区
		if (num5 <= 0.0)
		{
			try
			{
				using ManagementObjectSearcher managementObjectSearcher4 = new ManagementObjectSearcher("SELECT * FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
				foreach (ManagementBaseObject item4 in managementObjectSearcher4.Get())
				{
					double num8 = Convert.ToDouble(((ManagementObject)item4)["HighPrecisionTemperature"]);
					if (num8 > 0.0 && num8 < 4000.0)
					{
						num5 = Math.Max(num5, num8 / 10.0 - 273.15);
					}
				}
			}
			catch
			{
			}
		}
		// 回退 3：ACPI 热区
		if (num5 <= 0.0)
		{
			try
			{
				using ManagementObjectSearcher managementObjectSearcher5 = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM MSAcpi_ThermalZoneTemperature");
				foreach (ManagementBaseObject item5 in managementObjectSearcher5.Get())
				{
					double num9 = Convert.ToDouble(((ManagementObject)item5)["CurrentTemperature"]);
					if (num9 > 0.0 && num9 < 4000.0)
					{
						num5 = Math.Max(num5, num9 / 10.0 - 273.15);
					}
				}
			}
			catch
			{
			}
		}
		s.CpuTemp = ((num5 > 0.0) ? new double?(Math.Round(num5)) : ((double?)null));
	}

	private static void ReadDisks(PerfSnapshot s)
	{
		try
		{
			using ManagementObjectSearcher managementObjectSearcher = new ManagementObjectSearcher("SELECT * FROM Win32_LogicalDisk WHERE DriveType=3");
			foreach (ManagementBaseObject item2 in managementObjectSearcher.Get())
			{
				// 逐盘容错:单个盘取不到容量/剩余时不拖累其余盘(以前整段 try 会直接中断,
				// 结果只剩前面已加进来的那个盘)
				string item = "";
				try
				{
					ManagementObject managementObject = (ManagementObject)item2;
					item = Convert.ToString(managementObject["DeviceID"]) ?? "";
					object sizeRaw = managementObject["Size"];
					object freeRaw = managementObject["FreeSpace"];
					if (sizeRaw == null || freeRaw == null)
					{
						LogDiskIssueOnce("empty:" + item, $"perf: 跳过盘 {item}(Size/FreeSpace 为空)");
						continue;
					}
					double num = Convert.ToDouble(sizeRaw);
					double num2 = Convert.ToDouble(freeRaw);
					if (!(num <= 0.0))
					{
						s.Disks.Add((item, Math.Round((num - num2) / num * 100.0), Math.Round(num2 / 1073741824.0)));
						ClearDiskIssues(item);
					}
				}
				catch (Exception ex)
				{
					LogDiskIssueOnce("read:" + item, "perf: 单盘读取失败 " + ex.Message);
				}
			}
			ClearDiskEnumerationIssue();
		}
		catch (Exception ex2)
		{
			LogDiskIssueOnce("enumeration", "perf: 磁盘枚举失败 " + ex2.Message);
		}
	}

	private static void LogDiskIssueOnce(string key, string message)
	{
		lock (DiskLogLock)
		{
			if (LoggedDiskIssues.Add(key))
			{
				AI_Island.App.Log(message);
			}
		}
	}

	private static void ClearDiskIssues(string deviceId)
	{
		lock (DiskLogLock)
		{
			LoggedDiskIssues.Remove("empty:" + deviceId);
			LoggedDiskIssues.Remove("read:" + deviceId);
		}
	}

	private static void ClearDiskEnumerationIssue()
	{
		lock (DiskLogLock)
		{
			LoggedDiskIssues.Remove("enumeration");
		}
	}

	private static void ReadNet(PerfSnapshot s)
	{
		try
		{
			if (!_netInit)
			{
				_netInit = true;
				PerformanceCounterCategory performanceCounterCategory = new PerformanceCounterCategory("Network Interface");
				string[] instanceNames = performanceCounterCategory.GetInstanceNames();
				foreach (string text in instanceNames)
				{
					if (!text.Equals("_Total", StringComparison.OrdinalIgnoreCase) && !text.Contains("Loopback", StringComparison.OrdinalIgnoreCase) && !text.Contains("Tunnel", StringComparison.OrdinalIgnoreCase) && !text.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) && !text.Contains("vEthernet", StringComparison.OrdinalIgnoreCase) && !text.Contains("WFAT", StringComparison.OrdinalIgnoreCase) && !text.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) && !text.Contains("WireGuard", StringComparison.OrdinalIgnoreCase) && !text.Contains("zerotier", StringComparison.OrdinalIgnoreCase))
					{
						AddNetCounter(NetDownCounters, "Bytes Received/sec", text);
						AddNetCounter(NetUpCounters, "Bytes Sent/sec", text);
					}
				}
				if (NetDownCounters.Count == 0)
				{
					AddNetCounter(NetDownCounters, "Bytes Received/sec", "_Total");
				}
				if (NetUpCounters.Count == 0)
				{
					AddNetCounter(NetUpCounters, "Bytes Sent/sec", "_Total");
				}
			}
			double receivedBytesPerSecond = 0.0;
			foreach (PerformanceCounter value in NetDownCounters.Values)
			{
				try
				{
					receivedBytesPerSecond += Math.Max(0.0, value.NextValue());
				}
				catch
				{
				}
			}
			double sentBytesPerSecond = 0.0;
			foreach (PerformanceCounter value2 in NetUpCounters.Values)
			{
				try
				{
					sentBytesPerSecond += Math.Max(0.0, value2.NextValue());
				}
				catch
				{
				}
			}
			s.NetDownKbs = NetDownCounters.Count > 0 ? Math.Round(receivedBytesPerSecond / 1024.0) : (double?)null;
			s.NetUpKbs = NetUpCounters.Count > 0 ? Math.Round(sentBytesPerSecond / 1024.0) : (double?)null;
		}
		catch
		{
		}
	}

	private static void AddNetCounter(Dictionary<string, PerformanceCounter> counters, string counterName, string instanceName)
	{
		try
		{
			PerformanceCounter counter = new PerformanceCounter("Network Interface", counterName, instanceName);
			counter.NextValue();
			counters[instanceName] = counter;
		}
		catch
		{
		}
	}

	private static void ReadBattery(PerfSnapshot s)
	{
		try
		{
			SYSTEM_POWER_STATUS p = default(SYSTEM_POWER_STATUS);
			if (GetSystemPowerStatus(ref p))
			{
				if (p.BatteryLifePercent <= 100)
				{
					s.BatteryPct = (int)p.BatteryLifePercent;
				}
				s.BatteryOnAc = p.ACLineStatus == 1;
			}
		}
		catch
		{
		}
	}

	private static void ReadSmartLife(PerfSnapshot s)
	{
		
		bool smartFileFound = false;
		try
		{
			string[] array = [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Island", "smart_data.json")];
			foreach (string path in array)
			{
				if (!File.Exists(path))
				{
					continue;
				}
				smartFileFound = true;
				using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(path));
				JsonElement root = jsonDocument.RootElement;
				// 先读 nvme_all:本机每一块物理盘都单独一条
				if (root.TryGetProperty("nvme_all", out JsonElement all) && all.ValueKind == JsonValueKind.Array)
				{
					foreach (JsonElement d in all.EnumerateArray())
					{
						try
						{
							double? life = null;
							if (d.TryGetProperty("wear_pct", out JsonElement wearEl) && wearEl.ValueKind == JsonValueKind.Number)
							{
								double wear = wearEl.GetDouble();
								if (wear >= 0.0 && wear <= 100.0)
								{
									life = Math.Round(100.0 - wear);
								}
							}
							string letters = "";
							if (d.TryGetProperty("letters", out JsonElement ls) && ls.ValueKind == JsonValueKind.String)
							{
								letters = ls.GetString() ?? "";
							}
							string model = "";
							if (d.TryGetProperty("model", out JsonElement md) && md.ValueKind == JsonValueKind.String)
							{
								model = md.GetString() ?? "";
							}
							string text = (letters + " " + model).Trim();
							if (text.Length == 0 && d.TryGetProperty("device", out JsonElement dv) && dv.ValueKind == JsonValueKind.String)
							{
								text = dv.GetString() ?? "";
							}
							double? temp = null;
							if (d.TryGetProperty("temp_c", out JsonElement tc) && tc.ValueKind == JsonValueKind.Number)
							{
								double temperatureValue = tc.GetDouble();
								if (temperatureValue >= 0.0 && temperatureValue <= 125.0)
								{
									temp = temperatureValue;
								}
							}
							int? poh = null;
							if (d.TryGetProperty("poh_h", out JsonElement ph) && ph.ValueKind == JsonValueKind.Number)
							{
								poh = ph.GetInt32();
							}
							if (life.HasValue || temp.HasValue || poh.HasValue)
							{
								s.SmartDisks.Add((text, life, temp, poh));
							}
						}
						catch
						{
						}
					}
				}
				// CPU 封装功耗(由提权任务经 PawnIO 内核驱动直读 RAPL 后写入)。
				// 必须放在下面的 break 之前,否则拿到 SMART 就不会再读它。
				if (root.TryGetProperty("cpu_power", out JsonElement cp) && cp.ValueKind == JsonValueKind.Object
					&& cp.TryGetProperty("power_w", out JsonElement pw) && pw.ValueKind == JsonValueKind.Number)
				{
					double watts = pw.GetDouble();
					if (watts > 0.0 && watts < 1000.0)
					{
						s.CpuPower = Math.Round(watts);
					}
				}
				if (s.SmartDisks.Count > 0)
				{
					// 整体寿命取最差的那块
					double? worst = null;
					foreach (var sd in s.SmartDisks)
					{
						if (sd.lifePct.HasValue)
						{
							worst = worst.HasValue ? Math.Min(worst.Value, sd.lifePct.Value) : sd.lifePct.Value;
						}
					}
					s.SmartLifePct = worst;
					break;
				}
				// 兼容只有单块 nvme 字段的旧数据
				if (root.TryGetProperty("nvme", out JsonElement value) && value.TryGetProperty("wear_pct", out JsonElement value2))
				{
					double num = value2.GetDouble();
					if (num >= 0.0 && num <= 100.0)
					{
						s.SmartLifePct = Math.Round(100.0 - num);
						break;
					}
				}
			}
			if (s.SmartDisks.Count == 0)
			{
				ReadWindowsStorageReliability(s);
			}
			// 诊断:确认运行期解析到了几块盘的 SMART(盘数/标签/温度变化时打印一次)
			if (s.SmartDisks.Count > 0)
			{
				string text = string.Join("|", s.SmartDisks.Select((x) => x.label + "=" + (x.lifePct.HasValue ? x.lifePct.Value.ToString("0") + "%" : "寿命未知") + (x.tempC.HasValue ? "/" + x.tempC.Value.ToString("0") + "°C" : "/无温度")));
				if (text != _lastSmartSig)
				{
					_lastSmartSig = text;
					AI_Island.App.Log($"perf: SMART 盘数={s.SmartDisks.Count} 最差寿命={s.SmartLifePct} [{text}]");
				}
			}
			// 诊断:CPU 功耗读数能不能拿到发生翻转时打一次(数值每秒都在变,不逐次打免得刷日志)
			bool hasCpuPower = s.CpuPower.HasValue;
			if (_lastCpuPowerAvail != hasCpuPower)
			{
				_lastCpuPowerAvail = hasCpuPower;
				AI_Island.App.Log(hasCpuPower
					? $"perf: CPU 功耗读数已接通(当前 {s.CpuPower!.Value:0} W)"
					: "perf: CPU 功耗读数不可用(PawnIO 驱动或权限问题)");
			}
			if (!s.SmartLifePct.HasValue && string.IsNullOrEmpty(s.SmartStatus))
			{
				s.SmartStatus = s.SmartDisks.Count > 0
					? "硬盘数据源没有报告寿命百分比"
					: (smartFileFound ? "SMART 数据文件中没有有效的寿命数据" : "未找到 SMART 数据文件");
			}
			else if (!s.SmartDisks.Any(d => d.tempC.HasValue) && string.IsNullOrEmpty(s.SmartStatus))
			{
				s.SmartStatus = "SMART 数据源没有报告硬盘温度";
			}
		}
		catch (Exception ex)
		{
			s.SmartStatus = "SMART 数据读取失败，请查看 debug.log";
			AI_Island.App.Log("perf: SMART 读取失败 " + ex.Message);
		}
	}

	private static void ReadWindowsStorageReliability(PerfSnapshot s)
	{
		const string storageNamespace = @"root\Microsoft\Windows\Storage";
		try
		{
			Dictionary<string, string> diskNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			using (ManagementObjectSearcher diskSearcher = new ManagementObjectSearcher(storageNamespace, "SELECT DeviceId,FriendlyName FROM MSFT_PhysicalDisk"))
			{
				foreach (ManagementBaseObject disk in diskSearcher.Get())
				{
					string id = Convert.ToString(disk["DeviceId"]) ?? "";
					string name = Convert.ToString(disk["FriendlyName"]) ?? "";
					if (id.Length > 0 && name.Length > 0)
					{
						diskNames[id] = name;
					}
				}
			}
			using ManagementObjectSearcher counterSearcher = new ManagementObjectSearcher(storageNamespace, "SELECT DeviceId,Temperature,Wear,PowerOnHours FROM MSFT_StorageReliabilityCounter");
			foreach (ManagementBaseObject counter in counterSearcher.Get())
			{
				string id = Convert.ToString(counter["DeviceId"]) ?? "";
				double? temperature = ReadStorageNumber(counter, "Temperature", 0.0, 125.0);
				double? wear = ReadStorageNumber(counter, "Wear", 0.0, 100.0);
				double? hours = ReadStorageNumber(counter, "PowerOnHours", 0.0, int.MaxValue);
				double? life = wear.HasValue ? Math.Round(100.0 - wear.Value) : null;
				int? poh = hours.HasValue ? (int?)Math.Round(hours.Value) : null;
				if (!life.HasValue && !temperature.HasValue && !poh.HasValue)
				{
					continue;
				}
				string label = diskNames.TryGetValue(id, out string? name) ? name : ("物理盘 " + id);
				s.SmartDisks.Add((label, life, temperature, poh));
			}
			if (s.SmartDisks.Count > 0)
			{
				foreach (var disk in s.SmartDisks)
				{
					if (disk.lifePct.HasValue)
					{
						s.SmartLifePct = s.SmartLifePct.HasValue
							? Math.Min(s.SmartLifePct.Value, disk.lifePct.Value)
							: disk.lifePct.Value;
					}
				}
			}
			else
			{
				s.SmartStatus = "Windows 存储驱动没有提供硬盘可靠性数据";
			}
		}
		catch (ManagementException ex)
		{
			s.SmartStatus = (ex.ErrorCode == ManagementStatus.AccessDenied)
				? "读取硬盘寿命和温度需要管理员权限"
				: "Windows 硬盘可靠性数据读取失败";
			LogSmartDiagnosticOnce(s.SmartStatus + ": " + ex.Message);
		}
		catch (Exception ex)
		{
			s.SmartStatus = "Windows 硬盘可靠性数据读取失败";
			LogSmartDiagnosticOnce(s.SmartStatus + ": " + ex.Message);
		}
	}

	private static double? ReadStorageNumber(ManagementBaseObject instance, string propertyName, double min, double max)
	{
		try
		{
			object value = instance[propertyName];
			if (value == null || value == DBNull.Value)
			{
				return null;
			}
			double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
			return (number >= min && number <= max) ? new double?(number) : null;
		}
		catch
		{
			return null;
		}
	}

	private static void LogSmartDiagnosticOnce(string message)
	{
		if (message != _lastSmartDiagnostic)
		{
			_lastSmartDiagnostic = message;
			AI_Island.App.Log("perf: SMART " + message);
		}
	}

	private static void ReadTopApps(PerfSnapshot s)
	{
		try
		{
			using ManagementObjectSearcher managementObjectSearcher = new ManagementObjectSearcher("SELECT * FROM Win32_PerfFormattedData_PerfProc_Process");
			List<(string, double)> list = new List<(string, double)>();
			foreach (ManagementBaseObject item in managementObjectSearcher.Get())
			{
				ManagementObject managementObject = (ManagementObject)item;
				string text = Convert.ToString(managementObject["Name"]) ?? "";
				bool flag = ((text == "_Total" || text == "Idle") ? true : false);
				if (!flag && !text.StartsWith("svchost") && !text.EndsWith("#"))
				{
					double num = Convert.ToDouble(managementObject["PercentProcessorTime"]);
					if (num >= 0.5)
					{
						list.Add((text, num));
					}
				}
			}
			s.TopApps = (from x in list.OrderByDescending(((string, double) x) => x.Item2).Take(6)
				select (x.Item1, Math.Round(x.Item2 * 10.0) / 10.0)).ToList();
		}
		catch
		{
		}
	}

	private static void Gpu(PerfSnapshot s)
	{
		if (!Monitor.TryEnter(GpuLock, 500))
		{
			return;
		}
		try
		{
			ProcessStartInfo processStartInfo = new ProcessStartInfo("nvidia-smi", "--query-gpu=utilization.gpu,utilization.memory,memory.used,memory.total,temperature.gpu,power.draw,clocks.sm,clocks.max.sm --format=csv,noheader,nounits")
			{
				CreateNoWindow = true,
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			};
			processStartInfo.CreateNoWindow = true;
			using Process process = Process.Start(processStartInfo);
			if (process == null)
			{
				return;
			}
			string text = process.StandardOutput.ReadLine() ?? "";
			process.WaitForExit(4000);
			string[] array = (from x in text.Split(',')
				select x.Trim()).ToArray();
			if (array.Length >= 5)
			{
				s.GpuPct = Num(array[0]);
				s.GpuMemUsedGb = ((array.Length <= 2) ? ((double?)null) : (Num(array[2]) / 1024.0));
				s.GpuMemTotalGb = ((array.Length <= 3) ? ((double?)null) : (Num(array[3]) / 1024.0));
				if (s.GpuMemUsedGb.HasValue && s.GpuMemTotalGb.HasValue && s.GpuMemTotalGb.Value > 0.0)
				{
					s.GpuMemPct = Math.Round(s.GpuMemUsedGb.Value / s.GpuMemTotalGb.Value * 100.0);
				}
				s.GpuTemp = ((array.Length > 4) ? Num(array[4]) : ((double?)null));
				s.GpuPower = ((array.Length > 5) ? Num(array[5]) : ((double?)null));
			}
		}
		catch
		{
		}
		finally
		{
			Monitor.Exit(GpuLock);
		}
	}

	private static double? Num(string v)
	{
		double result;
		return double.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out result) ? new double?(result) : ((double?)null);
	}

	private static double? Round(double? v)
	{
		return v.HasValue ? new double?(Math.Round(v.Value, 0)) : ((double?)null);
	}

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool GetSystemPowerStatus(ref SYSTEM_POWER_STATUS p);
}
