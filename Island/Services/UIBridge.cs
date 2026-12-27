using System;

namespace AI_Island.Services;

public static class UIBridge
{
	public static Action<string, string>? ImAlert;

	public static Action<double>? BalanceChanged;

	public static Action<double>? QwenBalanceChanged;

	public static Action<double, bool>? BalanceNotice;
}
