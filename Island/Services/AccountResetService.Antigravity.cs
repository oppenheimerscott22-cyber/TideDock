using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AI_Island.Services;

internal sealed partial class AccountResetService
{
    // Use the CLI's read-only commands, not the desktop's last-login hint or its credential store.
    private static async Task<AccountRead> ReadAntigravityAsync(CancellationToken lifetime)
    {
        string dir = Path.GetDirectoryName(typeof(SuiteLink).Assembly.Location)!;
        var cli = new[] {
            Path.Combine(dir,"tools","agy.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".local","bin","agy.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AI-Island","tools","agy.exe"),
            File.Exists(Path.Combine(dir,"..","dev-build.txt")) ?
                Path.GetFullPath(Path.Combine(dir,"..","..","tools","agy.exe")) : ""
        }.FirstOrDefault(File.Exists);
        if (cli == null)
            return new(null, null, "未找到反重力用量工具 agy.exe");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var ct = timeout.Token;
        try
        {
            string? before = LoginEmail(await RunAgyAsync(cli, ct, "login", "--status"));
            if (before == null) return new(null, null, "请先登录反重力 CLI · 仅显示缓存");
            string? usage = await RunAgyAsync(cli, ct, "--no-server", "usage", "--json");
            if (string.IsNullOrWhiteSpace(usage))
                return new(null, null, "反重力用量暂不可用 · 仅显示缓存");
            string? after = LoginEmail(await RunAgyAsync(cli, ct, "login", "--status"));
            if (before != after) return new(null, null, "反重力账号已切换 · 请重新刷新");

            using var document = JsonDocument.Parse(usage);
            return ParseAntigravity(before, document.RootElement, DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or JsonException or OperationCanceledException or
            Win32Exception or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!lifetime.IsCancellationRequested)
                App.Log($"account reset calendar: agy usage unavailable ({ex.GetType().Name})");
            return new(null, null, "反重力同步暂不可用 · 仅显示缓存");
        }
    }

    private static string? LoginEmail(string? output)
    {
        var match = Regex.Match(output ?? "", @"(?i)\bsigned in as\s+([^\s@]+@[^\s@()]+)");
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }

    private static async Task<string?> RunAgyAsync(string cli, CancellationToken ct, params string[] args)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(cli)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException();
        process.StandardInput.Close();
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(ct));
            return process.ExitCode == 0 ? await output : null;
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
        }
    }

    private static AccountRead ParseAntigravity(string email, JsonElement root, DateTimeOffset now)
    {
        var command = Field(root, "command");
        var groups = Field(Field(command, "data"), "groups");
        var windows = new List<AccountQuotaWindow>();
        if (Str(root, "status") == "SUCCESS" && Str(command, "name") == "usage" &&
            groups.ValueKind == JsonValueKind.Array)
        {
            foreach (var group in groups.EnumerateArray())
            {
                var buckets = Field(group, "buckets");
                if (buckets.ValueKind != JsonValueKind.Array) continue;
                string groupName = Str(group, "name") ?? "模型";
                foreach (var bucket in buckets.EnumerateArray())
                {
                    if (!DateTimeOffset.TryParse(Str(bucket, "reset_time"), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var reset) || reset == default) continue;
                    var period = Str(bucket, "window");
                    int minutes = period switch
                    {
                        "weekly" => 10080, "daily" => 1440, "monthly" => 43200,
                        "hourly" => 60, "five_hour" or "5h" => 300, _ => 0
                    };
                    string id = Str(bucket, "id") ?? $"{groupName}|{period}|{Str(bucket, "name")}";
                    var fraction = Field(bucket, "remaining_fraction");
                    double? used = fraction.ValueKind == JsonValueKind.Number &&
                        fraction.TryGetDouble(out var f) && f >= 0 && f <= 1 ? Math.Round(100 - f * 100, 2) : null;
                    var remaining = Int(bucket, "remaining_count") ?? Int(bucket, "remaining");
                    windows.Add(new(minutes, reset, used, Fingerprint(id), groupName,
                        remaining is int n && n >= 0 ? $"剩余 {n} 次" : null));
                }
            }
        }
        if (windows.Count == 0) return new(null, null, "反重力未返回额度周期 · 仅显示缓存");
        var key = Fingerprint($"agy|{email}");
        return new(new(key, now, windows.DistinctBy(w => w.BucketId).OrderBy(w => w.ResetsAt).ToArray(),
            null, [], MaskName(email, key)), null, "");
    }
}
