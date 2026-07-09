using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MVStudio.Core;

/// <summary>
/// V0.4 字幕/歌詞軌：支援 CSV 保存、SRT/LRC/TXT 匯入，以及輸出 FFmpeg 可燒錄的 ASS 字幕。
/// </summary>
public static class SubtitleStore
{
    private static readonly string[] Header = { "subNo", "start", "end", "text", "style", "status" };

    public static string CsvPath(ProjectData p)
        => Path.Combine(p.RootPath, "08_subtitles", "subtitles.csv");

    public static string AssPath(ProjectData p)
        => Path.Combine(p.RootPath, "08_subtitles", "subtitles.ass");

    public static void SaveCsv(ProjectData p, List<SubtitleRow> rows)
    {
        Directory.CreateDirectory(Path.Combine(p.RootPath, "08_subtitles"));
        Normalize(rows, p.DurationSec);
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", Header));
        foreach (var r in rows)
        {
            sb.AppendLine(string.Join(",",
                r.SubNo,
                Sec(r.Start),
                Sec(r.End),
                Csv(r.Text),
                Csv(string.IsNullOrWhiteSpace(r.Style) ? "default" : r.Style),
                Csv(r.Status)));
        }
        File.WriteAllText(CsvPath(p), sb.ToString(), new UTF8Encoding(true));
    }

    public static List<SubtitleRow>? LoadCsv(ProjectData p)
    {
        string path = CsvPath(p);
        if (!File.Exists(path)) return null;
        var rows = new List<SubtitleRow>();
        foreach (string line in File.ReadAllLines(path).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var f = ParseCsvLine(line);
            if (f.Count < 4) continue;
            rows.Add(new SubtitleRow
            {
                SubNo = int.TryParse(f[0], out var no) ? no : rows.Count + 1,
                Start = ParseDouble(f[1], 0),
                End = ParseDouble(f[2], 0),
                Text = f[3],
                Style = f.Count > 4 && !string.IsNullOrWhiteSpace(f[4]) ? f[4] : "default",
                Status = f.Count > 5 ? f[5] : "OK"
            });
        }
        Normalize(rows, p.DurationSec);
        return rows;
    }

    public static List<SubtitleRow> BuildFromClipRows(IEnumerable<ClipRow> clips)
    {
        var rows = new List<SubtitleRow>();
        foreach (var c in clips.OrderBy(c => c.Start))
        {
            string text = (c.Lyric ?? "").Trim();
            if (string.IsNullOrWhiteSpace(text)) continue;
            rows.Add(new SubtitleRow
            {
                SubNo = rows.Count + 1,
                Start = c.Start,
                End = c.End,
                Text = CleanSubtitleText(text),
                Style = "default",
                Status = "from_timeline"
            });
        }
        Normalize(rows, rows.Count > 0 ? rows.Max(r => r.End) : 0);
        return rows;
    }

    public static List<SubtitleRow> BuildEvenlyFromText(string text, double durationSec)
    {
        var lines = text.Replace("\r", "")
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();
        var rows = new List<SubtitleRow>();
        if (lines.Count == 0) return rows;

        double each = Math.Max(0.5, durationSec / lines.Count);
        for (int i = 0; i < lines.Count; i++)
        {
            rows.Add(new SubtitleRow
            {
                SubNo = i + 1,
                Start = Math.Round(i * each, 3),
                End = Math.Round(i == lines.Count - 1 ? durationSec : (i + 1) * each, 3),
                Text = CleanSubtitleText(lines[i]),
                Style = "default",
                Status = "from_text"
            });
        }
        Normalize(rows, durationSec);
        return rows;
    }

    public static List<SubtitleRow> ImportSubtitleFile(string path, double durationSec)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        string text = File.ReadAllText(path, Encoding.UTF8);
        return ext switch
        {
            ".srt" => ParseSrt(text, durationSec),
            ".lrc" => ParseLrc(text, durationSec),
            _ => BuildEvenlyFromText(text, durationSec),
        };
    }

    public static string ExportSrt(ProjectData p, List<SubtitleRow> rows)
    {
        Directory.CreateDirectory(Path.Combine(p.RootPath, "08_subtitles"));
        Normalize(rows, p.DurationSec);
        string path = Path.Combine(p.RootPath, "08_subtitles", "subtitles.srt");
        var sb = new StringBuilder();
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            sb.AppendLine((i + 1).ToString(CultureInfo.InvariantCulture));
            sb.AppendLine($"{SrtTime(r.Start)} --> {SrtTime(r.End)}");
            sb.AppendLine(r.Text.Replace(" / ", Environment.NewLine));
            sb.AppendLine();
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        return path;
    }

    public static string ExportAss(ProjectData p, List<SubtitleRow> rows, string? outputPath = null)
    {
        Directory.CreateDirectory(Path.Combine(p.RootPath, "08_subtitles"));
        Normalize(rows, p.DurationSec);
        string path = outputPath ?? AssPath(p);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var sb = new StringBuilder();
        sb.AppendLine("[Script Info]");
        sb.AppendLine("ScriptType: v4.00+");
        sb.AppendLine("WrapStyle: 0");
        sb.AppendLine("ScaledBorderAndShadow: yes");
        sb.AppendLine("PlayResX: 1920");
        sb.AppendLine("PlayResY: 1080");
        sb.AppendLine();
        sb.AppendLine("[V4+ Styles]");
        sb.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
        sb.AppendLine("Style: Default,Microsoft JhengHei,58,&H00FFFFFF,&H000000FF,&H00202020,&H90000000,0,0,0,0,100,100,0,0,1,3,1,2,80,80,80,1");
        sb.AppendLine("Style: Small,Microsoft JhengHei,44,&H00FFFFFF,&H000000FF,&H00202020,&H90000000,0,0,0,0,100,100,0,0,1,3,1,2,80,80,70,1");
        sb.AppendLine();
        sb.AppendLine("[Events]");
        sb.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");
        foreach (var r in rows.Where(r => !string.IsNullOrWhiteSpace(r.Text) && r.End > r.Start))
        {
            string style = string.Equals(r.Style, "small", StringComparison.OrdinalIgnoreCase) ? "Small" : "Default";
            sb.AppendLine($"Dialogue: 0,{AssTime(r.Start)},{AssTime(r.End)},{style},,0,0,0,,{AssText(r.Text)}");
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        return path;
    }

    public static void Normalize(List<SubtitleRow> rows, double durationSec)
    {
        rows.Sort((a, b) => a.Start.CompareTo(b.Start));
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            r.SubNo = i + 1;
            r.Start = Math.Round(Math.Max(0, r.Start), 3);
            if (durationSec > 0) r.Start = Math.Min(r.Start, Math.Max(0, durationSec - 0.05));
            r.End = Math.Round(Math.Max(r.Start + 0.1, r.End), 3);
            if (durationSec > 0) r.End = Math.Min(r.End, durationSec);
            if (r.End <= r.Start) r.End = Math.Min(durationSec > 0 ? durationSec : r.Start + 1, r.Start + 1);
            r.Text = CleanSubtitleText(r.Text);
            if (string.IsNullOrWhiteSpace(r.Style)) r.Style = "default";
            if (string.IsNullOrWhiteSpace(r.Status)) r.Status = "OK";
        }
    }

    private static List<SubtitleRow> ParseSrt(string srt, double durationSec)
    {
        var rows = new List<SubtitleRow>();
        string normalized = srt.Replace("\r\n", "\n").Replace("\r", "\n");
        var blocks = Regex.Split(normalized.Trim(), "\n{2,}");
        foreach (var block in blocks)
        {
            var lines = block.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList();
            if (lines.Count == 0) continue;
            int timeIdx = lines.FindIndex(l => l.Contains("-->", StringComparison.Ordinal));
            if (timeIdx < 0) continue;
            var parts = lines[timeIdx].Split("-->", StringSplitOptions.TrimEntries);
            if (parts.Length < 2) continue;
            double start = ParseSrtTime(parts[0]);
            double end = ParseSrtTime(parts[1].Split(' ')[0]);
            string text = string.Join(" / ", lines.Skip(timeIdx + 1));
            rows.Add(new SubtitleRow
            {
                SubNo = rows.Count + 1,
                Start = start,
                End = end,
                Text = CleanSubtitleText(text),
                Style = "default",
                Status = "from_srt"
            });
        }
        Normalize(rows, durationSec);
        return rows;
    }

    private static List<SubtitleRow> ParseLrc(string lrc, double durationSec)
    {
        var points = new List<(double Time, string Text)>();
        var rx = new Regex(@"\[(\d{1,2}):(\d{2})(?:\.(\d{1,3}))?\]");
        foreach (string raw in lrc.Replace("\r", "").Split('\n'))
        {
            var matches = rx.Matches(raw);
            if (matches.Count == 0) continue;
            string lyric = rx.Replace(raw, "").Trim();
            if (string.IsNullOrWhiteSpace(lyric)) continue;
            foreach (Match m in matches)
            {
                double min = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                double sec = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                double frac = 0;
                if (m.Groups[3].Success)
                {
                    string fs = m.Groups[3].Value;
                    frac = double.Parse(fs.PadRight(3, '0')[..3], CultureInfo.InvariantCulture) / 1000.0;
                }
                points.Add((min * 60 + sec + frac, lyric));
            }
        }
        points = points.OrderBy(p => p.Time).ToList();
        var rows = new List<SubtitleRow>();
        for (int i = 0; i < points.Count; i++)
        {
            double end = i + 1 < points.Count ? points[i + 1].Time : durationSec;
            if (end <= points[i].Time) end = points[i].Time + 2.5;
            rows.Add(new SubtitleRow
            {
                SubNo = i + 1,
                Start = points[i].Time,
                End = end,
                Text = CleanSubtitleText(points[i].Text),
                Style = "default",
                Status = "from_lrc"
            });
        }
        Normalize(rows, durationSec);
        return rows;
    }

    private static double ParseSrtTime(string value)
    {
        value = value.Trim().Replace(',', '.');
        var parts = value.Split(':');
        if (parts.Length != 3) return 0;
        double h = double.Parse(parts[0], CultureInfo.InvariantCulture);
        double m = double.Parse(parts[1], CultureInfo.InvariantCulture);
        double s = double.Parse(parts[2], CultureInfo.InvariantCulture);
        return h * 3600 + m * 60 + s;
    }

    private static string SrtTime(double sec)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, sec));
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}";
    }

    private static string AssTime(double sec)
    {
        sec = Math.Max(0, sec);
        int h = (int)(sec / 3600);
        int m = (int)((sec - h * 3600) / 60);
        double s = sec - h * 3600 - m * 60;
        return $"{h}:{m:00}:{s:00.00}";
    }

    private static string Sec(double v)
        => v.ToString("0.000", CultureInfo.InvariantCulture);

    private static double ParseDouble(string s, double fallback)
        => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    private static string CleanSubtitleText(string text)
        => (text ?? "").Replace("\r", " ").Replace("\n", " / ").Trim();

    private static string AssText(string text)
        => CleanSubtitleText(text)
            .Replace("{", "\\{")
            .Replace("}", "\\}")
            .Replace(" / ", "\\N");

    private static string Csv(string s)
        => s.Contains(',') || s.Contains('"') || s.Contains('\n')
            ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    private static List<string> ParseCsvLine(string line)
    {
        var fields = new List<string>();
        var cur = new StringBuilder();
        bool inQ = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inQ)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                { cur.Append('"'); i++; }
                else if (c == '"') inQ = false;
                else cur.Append(c);
            }
            else if (c == '"') inQ = true;
            else if (c == ',') { fields.Add(cur.ToString()); cur.Clear(); }
            else cur.Append(c);
        }
        fields.Add(cur.ToString());
        return fields;
    }
}
