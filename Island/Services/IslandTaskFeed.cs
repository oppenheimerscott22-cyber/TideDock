using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AI_Island.Services;

internal record IslandResult(Guid Thread, string Summary);
internal record IslandActivity(Guid[] Running, IslandResult[] Finished)
{
    public AgentSample[] Samples { get; init; } = [];
}

// Tail only user-initiated root threads. No network or on-disk chat cache.
internal sealed class IslandTaskFeed
{
    readonly string root;
    readonly Dictionary<string, Cursor> files = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, byte> changed = new(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim pending = new(0, 1);
    void Notify(string path)
    {
        changed[path] = 1;
        if (pending.CurrentCount == 0)
            try { pending.Release(); } catch (SemaphoreFullException) { }
    }
    readonly List<IslandResult> results = new();
    readonly byte[] buffer = new byte[128 * 1024];
    Guid[] previous = [];
    bool speedChanged;
    readonly DateTime since = DateTime.UtcNow;
    sealed class Cursor
    {
        public long Offset, Baseline;
        public Guid Id;
        public bool Ignore, Skip, RecoverTurn;
        public string? Turn;
        public DateTime Last;
        public DateTime SampleTime;
        public string Model = "";
        public long Output = -1;
        public double Speed = -1;
    }

    internal IslandTaskFeed(string? folder = null)
    {
        string? home = Environment.GetEnvironmentVariable("CODEX_HOME");
        root = folder ?? Path.Combine(string.IsNullOrWhiteSpace(home)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex") : home, "sessions");
    }

    public async Task Watch(Action<IslandActivity> send, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var watcher = new FileSystemWatcher(root, "rollout-*.jsonl") {
                    IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName
                };
                watcher.Changed += (_,e) => Notify(e.FullPath);
                watcher.Created += (_,e) => Notify(e.FullPath);
                watcher.Renamed += (_,e) => { Notify(e.OldFullPath); Notify(e.FullPath); };
                watcher.Deleted += (_,e) => Notify(e.FullPath);
                watcher.Error += (_,_) => Notify("*");
                watcher.EnableRaisingEvents = true;
                long nextScan = 0;
                while (!token.IsCancellationRequested && !changed.TryRemove("*", out _))
                {
                    long now = Environment.TickCount64;
                    bool scan = now >= nextScan;
                    if (scan) nextScan = now + 60000;
                    var update = Poll(scan);
                    if (update != null) send(update);
                    // Coalesce bursts; only wake on actual changes or a recovery scan.
                    int wait = changed.IsEmpty ? (int)Math.Clamp(nextScan-Environment.TickCount64, 1, 60000) : 900;
                    if (await pending.WaitAsync(wait,token).ConfigureAwait(false))
                        await Task.Delay(290,token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                await Task.Delay(8000, token).ConfigureAwait(false);
            }
        }
    }

    internal IslandActivity? Poll(bool scan)
    {
        var limit = DateTime.UtcNow.AddMinutes(-20);
        if (scan)
        {
            foreach (var f in new DirectoryInfo(root).EnumerateFiles("rollout-*.jsonl", SearchOption.AllDirectories))
                if (f.LastWriteTimeUtc >= limit) changed[f.FullName] = 1;
        }
        foreach (var path in changed.Keys)
        {
            if (path == "*" || !changed.TryRemove(path, out _)) continue;
            try { Tail(path); }
            catch (IOException e) when(e is FileNotFoundException or DirectoryNotFoundException) { files.Remove(path); }
            catch (IOException) { if (File.Exists(path)) changed[path] = 1; }
            catch (Exception e) when (e is UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException) { }
        }
        foreach (var pair in files.ToArray())
            if (pair.Value.Last < limit) files.Remove(pair.Key);
        var running = files.Values.Where(f => f.Turn != null).Select(f => f.Id).Distinct().ToArray();
        if (running.SequenceEqual(previous) && results.Count == 0 && !speedChanged) return null;
        speedChanged = false;
        var update = new IslandActivity(running, results.ToArray()) {
            Samples = files.Values.Where(c=>c.Turn!=null)
                .DistinctBy(c=>c.Id).Select(c=>new AgentSample("Codex",c.Model,c.SampleTime,c.Speed)).ToArray()
        };
        results.Clear();
        previous = running;
        return update;
    }

    void Tail(string path)
    {
        if (files.TryGetValue(path, out var c) && c.Ignore) return;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long end = stream.Length;
        if (c == null || end < c.Offset)
        {
            if(c!=null)files.Remove(path);
            int len = stream.ReadAtLeast(buffer, (int)Math.Min(buffer.Length, end), false);
            int newline = buffer.AsSpan(0,len).IndexOf((byte)'\n');
            if (newline < 0) return;
            using var meta = JsonDocument.Parse(buffer.AsMemory(0,newline));
            var p = meta.RootElement.GetProperty("payload");
            c = new Cursor { Last = DateTime.UtcNow };
            files[path] = c;
            if (!p.TryGetProperty("id",out var id) || !id.TryGetGuid(out c.Id) ||
                p.TryGetProperty("parent_thread_id",out var parent) && parent.ValueKind != JsonValueKind.Null ||
                !p.TryGetProperty("originator",out var origin) || !origin.ValueEquals("Codex Desktop") ||
                p.TryGetProperty("thread_source",out var src) && !src.ValueEquals("user") ||
                p.TryGetProperty("source",out var source) && source.ValueKind == JsonValueKind.Object)
            { c.Ignore = true; return; }
            c.Offset = newline+1;
            if (end-c.Offset > 8388608) { c.Offset = end-8388608; c.Skip = c.RecoverTurn = true; }
            c.Baseline = end;
        }
        if (end == c.Offset) return;
        c.Last = DateTime.UtcNow;
        // Skip large inline attachments; never consume an unfinished event.
        while (c.Offset < end)
        {
            stream.Position = c.Offset;
            int len = stream.ReadAtLeast(buffer, (int)Math.Min(buffer.Length, end-c.Offset), false);
            int start = 0;
            while (start < len)
            {
                int n = buffer.AsSpan(start,len-start).IndexOf((byte)'\n');
                if (n < 0) break;
                if (!c.Skip) Event(c,buffer.AsMemory(start,n),c.Offset+start+n < c.Baseline);
                c.Skip = false;
                start += n+1;
            }
            if (start == 0)
            {
                if (len < buffer.Length) break;
                c.Skip = true;
                start = len;
            }
            c.Offset += start;
        }
        // A large active turn can start many GB before the tail. Only consult
        // the local model column once, when the tail establishes a running turn.
        if(c.RecoverTurn && c.Turn!=null){
            c.RecoverTurn=false;
            if(c.Model.Length==0)c.Model=ReadThreadModel(c.Id);
        }
    }

    string ReadThreadModel(Guid id)
    {
        IntPtr db=0,stmt=0;
        try{
            var folder=Path.GetDirectoryName(root);
            if(folder==null || !Path.GetFileName(root).Equals("sessions",StringComparison.OrdinalIgnoreCase))return "";
            var file=Path.Combine(folder,"state_5.sqlite");
            const int ReadOnly=1;
            if(!File.Exists(file) || sqlite3_open_v2(file,out db,ReadOnly,0)!=0)return "";
            // The sole parameter is an already parsed Guid. No conversation fields.
            string sql=$"SELECT model FROM threads WHERE id='{id:D}' LIMIT 1";
            if(sqlite3_prepare_v2(db,sql,-1,out stmt,0)!=0 || sqlite3_step(stmt)!=100)return "";
            return AgentSample.Label(Marshal.PtrToStringUni(sqlite3_column_text16(stmt,0)));
        }catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or IOException or UnauthorizedAccessException){
            return "";
        }finally{
            if(stmt!=0)sqlite3_finalize(stmt);
            if(db!=0)sqlite3_close(db);
        }
    }
    const string SQLite="winsqlite3.dll";
    [DllImport(SQLite,ExactSpelling=true)] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)]string path,out IntPtr db,int flags,IntPtr vfs);
    [DllImport(SQLite,ExactSpelling=true)] static extern int sqlite3_prepare_v2(IntPtr db,[MarshalAs(UnmanagedType.LPUTF8Str)]string sql,int length,out IntPtr stmt,IntPtr tail);
    [DllImport(SQLite,ExactSpelling=true)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(SQLite,ExactSpelling=true)] static extern IntPtr sqlite3_column_text16(IntPtr stmt,int column);
    [DllImport(SQLite,ExactSpelling=true)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(SQLite,ExactSpelling=true)] static extern int sqlite3_close(IntPtr db);

    void Event(Cursor c, ReadOnlyMemory<byte> line, bool initial)
    {
        var prefix = line.Span[..Math.Min(line.Length,210)];
        if (prefix.IndexOf("\"turn_context\""u8)>=0) {
            try {
                using var context=JsonDocument.Parse(line);
                var root=context.RootElement;
                if(root.GetProperty("type").ValueEquals("turn_context") &&
                   root.GetProperty("payload").TryGetProperty("model",out var model)) {
                    if(c.RecoverTurn && c.Turn==null && root.GetProperty("payload").TryGetProperty("turn_id",out var tid)
                        && tid.ValueKind==JsonValueKind.String && !string.IsNullOrEmpty(tid.GetString()))c.Turn=tid.GetString();
                    string name=AgentSample.Label(model.GetString());
                    if(name!=c.Model){c.Model=name;c.Output=-1;c.Speed=-1;speedChanged=true;}
                }
            } catch(Exception e) when(e is JsonException or InvalidOperationException or KeyNotFoundException){}
            return;
        }
        if (prefix.IndexOf("\"event_msg\""u8)<0 ||
            (prefix.IndexOf("\"task_started\""u8)<0 && prefix.IndexOf("\"task_complete\""u8)<0 &&
             prefix.IndexOf("\"turn_aborted\""u8)<0 && prefix.IndexOf("\"task_failed\""u8)<0 &&
             (c.Turn==null || prefix.IndexOf("\"token_count\""u8)<0) &&
             (!c.RecoverTurn || c.Turn!=null || (prefix.IndexOf("\"item_started\""u8)<0 && prefix.IndexOf("\"item_completed\""u8)<0)))) return;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var ev = doc.RootElement;
            if (!ev.GetProperty("type").ValueEquals("event_msg")) return;
            var data = ev.GetProperty("payload");
            string? kind = data.GetProperty("type").GetString();
            if(c.RecoverTurn && c.Turn==null && kind is "item_started" or "item_completed"){
                if(data.TryGetProperty("thread_id",out var thread) && thread.TryGetGuid(out var owner) && owner==c.Id &&
                   data.TryGetProperty("turn_id",out var itemTurn) && itemTurn.ValueKind==JsonValueKind.String &&
                   !string.IsNullOrEmpty(itemTurn.GetString()))c.Turn=itemTurn.GetString();
                return;
            }
            if (kind == "token_count") {
                if (!data.TryGetProperty("info",out var info) || info.ValueKind!=JsonValueKind.Object ||
                    !info.TryGetProperty("total_token_usage",out var total) ||
                    !total.TryGetProperty("output_tokens",out var output) || !output.TryGetInt64(out long count)) return;
                var at = ev.GetProperty("timestamp").GetDateTimeOffset().UtcDateTime;
                if(at<=c.SampleTime || at>DateTime.UtcNow.AddMinutes(1) || count<0 || count==c.Output) return;
                double elapsed=(at-c.SampleTime).TotalSeconds;
                c.Speed=c.Output>=0 && count>c.Output && elapsed>=0.25 ? (count-c.Output)/elapsed : -1;
                c.Output=count;
                c.SampleTime=at;
                speedChanged=true;
                return;
            }
            string? turn = data.GetProperty("turn_id").GetString();
            if (string.IsNullOrEmpty(turn)) return;
            if (kind == "task_started") {
                c.RecoverTurn=false;
                if(c.Turn==turn)return;
                c.Turn=turn; c.Model=""; c.Output=-1; c.Speed=-1; c.SampleTime=default;
                speedChanged=true; return;
            }
            if(kind is "task_complete" or "turn_aborted" or "task_failed")c.RecoverTurn=false;
            if (turn != c.Turn || kind is not ("task_complete" or "turn_aborted" or "task_failed")) return;
            c.Turn = null;
            if (kind != "task_complete") return;
            if (initial) {
                var at = ev.GetProperty("timestamp").GetDateTimeOffset().UtcDateTime;
                if (at < since || at < DateTime.UtcNow.AddSeconds(-5)) return;
            }
            var msg = data.TryGetProperty("last_agent_message",out var m) ? m.GetString() : null;
            results.Add(new IslandResult(c.Id, Preview(msg)));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { }
    }

    internal static string Preview(string? msg)
    {
        const string fallback = "点击查看结果";
        if (string.IsNullOrWhiteSpace(msg)) return fallback;
        foreach (string raw in msg[..Math.Min(600,msg.Length)].Split('\n'))
        {
            string s = raw.Trim().TrimStart('#','-','*','>').Replace("**","").Trim();
            if (s.Length == 0) continue;
            if (s.Contains((char)96) || Regex.IsMatch(s, @"(?i)https?://|[a-z]:[\\/]|[\\/@]|token|密码|密钥|验证码|secret|password|api.?key|[a-z0-9_-]{24}|\d{7}"))
                return fallback;
            var text = new StringInfo(s);
            return text.LengthInTextElements > 46 ? text.SubstringByTextElements(0,46) + "…" : s;
        }
        return fallback;
    }
}
