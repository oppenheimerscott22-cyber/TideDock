using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using AI_Island.Native;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace AI_Island.Services;

public static class LocalOcrService
{
    private static readonly Lazy<OcrEngine?> Engine = new(() =>
    {
        try
        {
            return OcrEngine.TryCreateFromLanguage(new Language("zh-Hans-CN")) ??
                OcrEngine.TryCreateFromUserProfileLanguages();
        }
        catch { return null; }
    });
    private static readonly SemaphoreSlim Gate = new(1, 1);
    public static bool Available => Engine.Value != null;

    private static async Task<OcrResult?> RecognizeAsync(byte[] bgra, int w, int h)
    {
        if (w < 40 || h < 40 || Engine.Value is not { } engine) return null;
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            using var image = SoftwareBitmap.CreateCopyFromBuffer(bgra.AsBuffer(), BitmapPixelFormat.Bgra8,
                w, h, BitmapAlphaMode.Ignore);
            return await engine.RecognizeAsync(image);
        }
        catch { return null; }
        finally { Gate.Release(); }
    }

    public static async Task<string?> ReadAsync(byte[] bgra, int w, int h)
    {
        var result = await RecognizeAsync(bgra, w, h);
        // OcrResult.Text flattens every line on some Windows builds.
        return result == null ? null : string.Join("\n", result.Lines.Select(line => CleanOcr(line.Text)));
    }

    internal static string CleanOcr(string text)
    {
        text = Regex.Replace(text, @"\s+", " ").Trim();
        text = Regex.Replace(text, @"(?<=[\u3400-\u9fff，。！？、：；“【（]) +(?=[\u3400-\u9fff，。！？、：；”】）])", "");
        return Regex.Replace(text, @"(?<=\d)\s*[:：]\s*(?=\d)", ":");
    }

    internal sealed record SessionPreview(string Title, string Body, int Minute);
    private sealed record Word(string Text, double X, double Right, double Y);

    // Conversation list only. A time on the title row and an aligned line below it form one preview.
    // Never treat the full chat, time labels, navigation bar or input area as a new message.
    internal static async Task<SessionPreview[]?> ReadSessionsAsync(byte[] bgra, int w, int h, double dpi)
    {
        int left = (int)(96 * dpi);
        if (w <= left + 80) return null;
        async Task<Word[]?> ReadWords(double scale)
        {
            var frame = WindowCapture.CropScale(bgra, w, h, left / (double)w, scale / dpi,
                (int)(465 * dpi), (int)(950 * dpi));
            var result = await RecognizeAsync(frame.data, frame.w, frame.h);
            return result?.Lines.SelectMany(l => l.Words).Select(word =>
            {
                var b = word.BoundingRect;
                return new Word(word.Text, b.Left / scale, b.Right / scale, (b.Top + b.Bottom) / (2 * scale));
            }).Where(word => word.Y > 42).OrderBy(word => word.Y).ToArray();
        }

        var words = await ReadWords(2);
        if (words == null) return null;
        // A short reply such as “收到” may disappear at the regular scale. Fill only missing
        // lines at higher magnification; never replace a legible line by joining both OCR results.
        var missing = words.Where(t => t.X > 90 && t.Text.Any(char.IsDigit) &&
            words.Any(a => a.X < 78 && Math.Abs(a.Y - t.Y) <= 8) &&
            !words.Any(a => a.X < 78 && a.Y - t.Y is >= 11 and <= 35)).ToArray();
        if (missing.Length > 0 && await ReadWords(3) is { } more)
        {
            var added = more.Where(a => missing.Any(t => a.Y - t.Y is >= 11 and <= 35));
            words = words.Concat(added).OrderBy(word => word.Y).ToArray();
        }
        var rows = new List<List<Word>>();
        foreach (var word in words)
        {
            if (rows.Count == 0 || word.Y - rows[^1][0].Y > 8) rows.Add([]);
            rows[^1].Add(word);
        }
        foreach (var row in rows) row.Sort((a, b) => a.X.CompareTo(b.X));
        var sessions = new List<SessionPreview>();
        for (int i = 0; i + 1 < rows.Count; i++)
        {
            var row = rows[i];
            var next = rows[i + 1];
            if (row[0].X > 78 || next[0].Y - row[0].Y is < 11 or > 35) continue;
            for (int j = 1; j < row.Count; j++)
            {
                if (row[j].X < 85 || row[j].X - row[j - 1].Right < 3) continue;
                var clock = string.Concat(row.Skip(j).TakeWhile(x => x.X - row[j].X <= 35).Select(w => w.Text));
                if (!TimeOnly.TryParseExact(clock.Replace('：', ':'), ["H:mm", "HH:mm"],
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None,
                    out var time)) continue;
                var title = CleanOcr(string.Join(" ", row.Take(j).Select(w => w.Text)));
                var body = CleanOcr(string.Join(" ", next.Where(w =>
                    w.X >= row[0].X - 8 && w.X < row[j].X + 38).Select(w => w.Text)));
                if (title.Length > 0 && body.Length > 0 && Math.Abs(next[0].X - row[0].X) < 32)
                    sessions.Add(new(title, body, time.Hour * 60 + time.Minute));
                break;
            }
        }
        return sessions.ToArray();
    }

    public static List<string> NewLines(string oldText, string newText)
    {
        static IEnumerable<string> Lines(string input) => input.Split(['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var previous = Lines(oldText).CountBy(x => x).ToDictionary();
        var added = new List<string>();
        foreach (var line in Lines(newText))
        {
            if (previous.GetValueOrDefault(line) > 0) previous[line]--;
            else if (Regex.IsMatch(line, @"^.{1,40}[:：].+")) added.Add(line);
        }
        return added;
    }
}
