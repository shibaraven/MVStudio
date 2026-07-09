using System.Text;
using System.Text.Json;

namespace MVStudio.Core;

public static class ProjectStore
{
    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>建立專案：資料夾結構 + project.json；audioPath 給定時自動偵測長度並複製。</summary>
    public static ProjectData Create(string root, string title, string style,
        double clipSec, string? audioPath, double? durationSec, int fps = 30)
    {
        string dir = Path.Combine(root, $"Project_{title}");
        foreach (var f in Defaults.Folders)
            Directory.CreateDirectory(Path.Combine(dir, f));

        double duration;
        if (!string.IsNullOrWhiteSpace(audioPath))
        {
            if (!File.Exists(audioPath)) throw new FileNotFoundException(audioPath);
            duration = Ffmpeg.ProbeDuration(audioPath);
            string dst = Path.Combine(dir, "01_audio",
                "song" + Path.GetExtension(audioPath).ToLowerInvariant());
            if (Path.GetFullPath(audioPath) != Path.GetFullPath(dst))
                File.Copy(audioPath, dst, overwrite: true);
        }
        else if (durationSec is > 0)
        {
            duration = durationSec.Value;
        }
        else throw new ArgumentException("需要音訊檔或歌曲秒數");

        int clipCount = (int)Math.Ceiling(duration / clipSec);
        var p = new ProjectData
        {
            Title = title,
            DurationSec = duration,
            ClipSec = clipSec,
            ClipCount = clipCount,
            LastClipSec = Math.Round(duration - (clipCount - 1) * clipSec, 3),
            Style = style,
            Fps = fps,
            RootPath = dir,
        };
        Save(p);
        return p;
    }

    public static void Save(ProjectData p)
        => File.WriteAllText(Path.Combine(p.RootPath, "00_project", "project.json"),
            JsonSerializer.Serialize(p, JsonOpt), new UTF8Encoding(false));

    public static ProjectData Load(string projectDir)
    {
        string pj = Path.Combine(projectDir, "00_project", "project.json");
        if (!File.Exists(pj)) throw new FileNotFoundException("找不到 project.json", pj);
        var p = JsonSerializer.Deserialize<ProjectData>(File.ReadAllText(pj), JsonOpt)!;
        p.RootPath = projectDir;
        EnsureFolders(p);
        return p;
    }

    public static void EnsureFolders(ProjectData p)
    {
        foreach (var f in Defaults.Folders)
            Directory.CreateDirectory(Path.Combine(p.RootPath, f));
    }

    public static string[] LoadLyrics(ProjectData p)
    {
        string path = Path.Combine(p.RootPath, "02_lyrics", "lyrics.txt");
        return File.Exists(path)
            ? File.ReadAllLines(path).Select(l => l.Trim())
                  .Where(l => l.Length > 0).ToArray()
            : Array.Empty<string>();
    }

    public static void SaveLyrics(ProjectData p, string text)
        => File.WriteAllText(Path.Combine(p.RootPath, "02_lyrics", "lyrics.txt"),
            text, new UTF8Encoding(false));
}

public static class TemplateLibrary
{
    public static Dictionary<string, StyleTemplate> Load()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "templates.json");
        if (!File.Exists(path)) return new();
        var opt = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var f = JsonSerializer.Deserialize<TemplateFile>(File.ReadAllText(path), opt);
        return f?.Templates ?? new();
    }
}

public static class TimelineEngine
{
    public static string FmtTs(double sec)
    {
        int m = (int)(sec / 60);
        double s = sec - m * 60;
        return s == Math.Floor(s) ? $"{m}:{(int)s:00}" : $"{m}:{s:00.0}";
    }

    /// <summary>產生 n 段時間軸：歌詞平均分配 + 模板場景分配。</summary>
    public static List<ClipRow> Build(ProjectData p, string[] lyrics)
    {
        int n = p.ClipCount;
        var scenes = AssignScenes(p.Style, n);
        var rows = new List<ClipRow>(n);
        for (int i = 1; i <= n; i++)
        {
            double start = (i - 1) * p.ClipSec;
            double end = Math.Min(i * p.ClipSec, p.DurationSec);
            string text = "";
            if (lyrics.Length > 0)
            {
                int lo = (int)Math.Floor((i - 1) * (double)lyrics.Length / n);
                int hi = (int)Math.Floor(i * (double)lyrics.Length / n);
                if (hi > lo) text = string.Join(" / ", lyrics[lo..hi]);
            }
            var sc = scenes?[i - 1];
            rows.Add(new ClipRow
            {
                ClipNo = i,
                Start = Math.Round(start, 3),
                End = Math.Round(end, 3),
                Timecode = $"{FmtTs(start)}-{FmtTs(end)}",
                Lyric = text,
                SceneZh = sc?.zh ?? "",
                Scene = sc?.en ?? "",
                Keyframe = $"{i:00}.png",
                Video = $"{i:00}.mp4",
            });
        }
        return rows;
    }

    private static (string zh, string en)[]? AssignScenes(string style, int n)
    {
        var templates = TemplateLibrary.Load();
        if (!templates.TryGetValue(style, out var tpl)) return null;
        var acts = tpl.Acts;

        // 每個片段依位置比例落入哪一幕
        var actOf = new Act[n];
        for (int i = 1; i <= n; i++)
        {
            double ratio = (i - 0.5) / n;
            actOf[i - 1] = acts.FirstOrDefault(a => ratio <= a.EndRatio) ?? acts[^1];
        }

        var result = new (string, string)[n];
        foreach (var act in acts)
        {
            var idxs = Enumerable.Range(0, n).Where(i => actOf[i] == act).ToList();
            var shots = act.Shots;
            for (int k = 0; k < idxs.Count; k++)
            {
                Shot shot = idxs.Count <= shots.Count
                    ? shots[(int)Math.Round(k * (shots.Count - 1)
                          / (double)Math.Max(idxs.Count - 1, 1))]
                    : shots[k % shots.Count];
                result[idxs[k]] = (
                    $"{act.LabelZh}｜{shot.Zh}",
                    $"{shot.En}, in {act.Setting}. Mood: {act.Mood}");
            }
        }
        return result;
    }

    // ---- timeline.csv 讀寫 (UTF-8 BOM, Excel 友善) ----
    private static readonly string[] Header =
        { "clipNo","start","end","timecode","lyric","sceneZh","scene","keyframe","video" };

    public static void SaveCsv(ProjectData p, List<ClipRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", Header));
        foreach (var r in rows)
            sb.AppendLine(string.Join(",",
                r.ClipNo, r.Start, r.End, Csv(r.Timecode), Csv(r.Lyric),
                Csv(r.SceneZh), Csv(r.Scene), Csv(r.Keyframe), Csv(r.Video)));
        File.WriteAllText(Path.Combine(p.RootPath, "00_project", "timeline.csv"),
            sb.ToString(), new UTF8Encoding(true));
    }

    public static List<ClipRow>? LoadCsv(ProjectData p)
    {
        string path = Path.Combine(p.RootPath, "00_project", "timeline.csv");
        if (!File.Exists(path)) return null;
        var lines = File.ReadAllLines(path);
        if (lines.Length == 0) return new List<ClipRow>();

        var header = ParseCsvLine(lines[0])
            .Select((name, index) => (Name: name.Trim().TrimStart('\uFEFF'), Index: index))
            .ToDictionary(x => x.Name, x => x.Index, StringComparer.OrdinalIgnoreCase);

        string Get(List<string> f, string name, string fallback = "")
            => header.TryGetValue(name, out int idx) && idx >= 0 && idx < f.Count ? f[idx] : fallback;

        string GetAny(List<string> f, params string[] names)
        {
            foreach (string name in names)
            {
                string value = Get(f, name);
                if (!string.IsNullOrWhiteSpace(value)) return value;
            }
            return "";
        }

        var rows = new List<ClipRow>();
        foreach (var line in lines.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var f = ParseCsvLine(line);
            if (!header.ContainsKey("clipNo") || !header.ContainsKey("start") || !header.ContainsKey("end"))
                continue;
            rows.Add(new ClipRow
            {
                ClipNo = int.Parse(Get(f, "clipNo")),
                Start = ParseDouble(Get(f, "start"), 0),
                End = ParseDouble(Get(f, "end"), 0),
                Timecode = Get(f, "timecode"),
                Lyric = Get(f, "lyric"),
                SceneZh = Get(f, "sceneZh"),
                Scene = Get(f, "scene"),
                Keyframe = GetAny(f, "keyframe", "image"),
                Video = Get(f, "video"),
            });
        }
        return rows;
    }

    private static double ParseDouble(string s, double fallback)
        => double.TryParse(s, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;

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


/// <summary>
/// V0.3：進度條式 MV 剪輯時間軸。支援把 mp4/mov/avi/mkv/webm 影片與
/// png/jpg/jpeg/bmp/webp 照片排入歌曲長度內，再交給 ComposerRenderEngine 合成。
/// </summary>
public static class MediaTimelineStore
{
    public static readonly string[] AudioExtensions =
        { ".mp3", ".wav", ".m4a", ".aac", ".flac", ".ogg" };
    public static readonly string[] VideoExtensions =
        { ".mp4", ".mov", ".avi", ".mkv", ".webm" };
    public static readonly string[] ImageExtensions =
        { ".png", ".jpg", ".jpeg", ".bmp", ".webp" };

    private static readonly string[] Header =
        { "mediaNo","mediaType","start","duration","end","fitMode","fadeIn","fadeOut","motionMode","transitionMode","transitionSec","sourcePath","status","sourceIn","sourceOut" };

    public static string? FindProjectAudio(ProjectData p)
    {
        string audioDir = Path.Combine(p.RootPath, "01_audio");
        return Directory.Exists(audioDir)
            ? Directory.EnumerateFiles(audioDir)
                .FirstOrDefault(f => AudioExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            : null;
    }

    public static List<MediaClipRow> ImportFiles(ProjectData p, List<MediaClipRow> existing,
        IEnumerable<string> files, double defaultImageSec = 5.0)
    {
        string mediaDir = Path.Combine(p.RootPath, "07_media_sources");
        Directory.CreateDirectory(mediaDir);

        var rows = existing.ToList();
        NormalizeNumbers(rows);
        double cursor = rows.Count == 0 ? 0 : rows.Max(r => r.End);
        int next = rows.Count == 0 ? 1 : rows.Max(r => r.MediaNo) + 1;

        foreach (string src in files)
        {
            if (!File.Exists(src)) continue;
            string ext = Path.GetExtension(src).ToLowerInvariant();
            bool isVideo = VideoExtensions.Contains(ext);
            bool isImage = ImageExtensions.Contains(ext);
            if (!isVideo && !isImage) continue;

            string dst = UniquePath(mediaDir,
                $"{next:000}_{SafeName(Path.GetFileNameWithoutExtension(src))}{ext}");
            if (!string.Equals(Path.GetFullPath(src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
                File.Copy(src, dst, overwrite: false);

            double duration = isVideo ? Ffmpeg.ProbeDuration(dst) : defaultImageSec;
            rows.Add(new MediaClipRow
            {
                MediaNo = next,
                MediaType = isVideo ? "video" : "image",
                SourcePath = dst,
                Start = Math.Round(cursor, 3),
                Duration = Math.Round(Math.Max(0.1, duration), 3),
                FitMode = "cover",
                FadeIn = 0.0,
                FadeOut = 0.0,
                MotionMode = "still",
                TransitionMode = "none",
                TransitionSec = 0.0,
                SourceIn = 0.0,
                SourceOut = 0.0,
                Status = "OK"
            });
            cursor += duration;
            next++;
        }

        SaveCsv(p, rows);
        return rows;
    }

    public static void ArrangeSequential(List<MediaClipRow> rows)
    {
        double cursor = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            rows[i].MediaNo = i + 1;
            rows[i].Start = Math.Round(cursor, 3);
            rows[i].Duration = Math.Round(Math.Max(0.1, rows[i].Duration), 3);
            rows[i].FadeIn = Math.Round(Math.Clamp(rows[i].FadeIn, 0, rows[i].Duration / 2), 3);
            rows[i].FadeOut = Math.Round(Math.Clamp(rows[i].FadeOut, 0, rows[i].Duration / 2), 3);
            if (string.IsNullOrWhiteSpace(rows[i].MotionMode)) rows[i].MotionMode = "still";
            if (string.IsNullOrWhiteSpace(rows[i].TransitionMode)) rows[i].TransitionMode = "none";
            NormalizeSourceTrim(rows[i]);
            rows[i].TransitionSec = Math.Round(Math.Clamp(rows[i].TransitionSec, 0, rows[i].Duration / 2), 3);
            cursor += rows[i].Duration;
        }
    }

    public static void FitEvenlyToAudio(ProjectData p, List<MediaClipRow> rows)
    {
        if (rows.Count == 0) return;
        double each = Math.Max(0.1, p.DurationSec / rows.Count);
        foreach (var r in rows) r.Duration = Math.Round(each, 3);
        ArrangeSequential(rows);
        // 修正最後一段，避免平均分配的小數誤差造成成品秒數差距。
        double diff = Math.Round(p.DurationSec - rows[^1].End, 3);
        rows[^1].Duration = Math.Round(Math.Max(0.1, rows[^1].Duration + diff), 3);
    }

    public static double TotalDuration(IEnumerable<MediaClipRow> rows)
        => rows.Any() ? rows.Max(r => r.End) : 0;

    public static void NormalizeNumbers(List<MediaClipRow> rows)
    {
        for (int i = 0; i < rows.Count; i++)
        {
            rows[i].MediaNo = i + 1;
            rows[i].Duration = Math.Round(Math.Max(0.1, rows[i].Duration), 3);
            rows[i].FadeIn = Math.Round(Math.Clamp(rows[i].FadeIn, 0, rows[i].Duration / 2), 3);
            rows[i].FadeOut = Math.Round(Math.Clamp(rows[i].FadeOut, 0, rows[i].Duration / 2), 3);
            if (string.IsNullOrWhiteSpace(rows[i].MotionMode)) rows[i].MotionMode = "still";
            if (string.IsNullOrWhiteSpace(rows[i].FitMode)) rows[i].FitMode = "cover";
            if (string.IsNullOrWhiteSpace(rows[i].TransitionMode)) rows[i].TransitionMode = "none";
            NormalizeSourceTrim(rows[i]);
            rows[i].TransitionSec = Math.Round(Math.Clamp(rows[i].TransitionSec, 0, rows[i].Duration / 2), 3);
            if (!string.Equals(rows[i].TransitionMode, "xfade", StringComparison.OrdinalIgnoreCase))
            {
                rows[i].TransitionMode = "none";
                rows[i].TransitionSec = 0;
            }
        }
        if (rows.Count > 0)
        {
            rows[^1].TransitionMode = "none";
            rows[^1].TransitionSec = 0;
        }
    }

    public static void SaveCsv(ProjectData p, List<MediaClipRow> rows)
    {
        NormalizeNumbers(rows);
        Directory.CreateDirectory(Path.Combine(p.RootPath, "00_project"));
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", Header));
        foreach (var r in rows)
        {
            sb.AppendLine(string.Join(",",
                r.MediaNo,
                Csv(r.MediaType),
                r.Start.ToString(System.Globalization.CultureInfo.InvariantCulture),
                r.Duration.ToString(System.Globalization.CultureInfo.InvariantCulture),
                r.End.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Csv(string.IsNullOrWhiteSpace(r.FitMode) ? "cover" : r.FitMode),
                r.FadeIn.ToString(System.Globalization.CultureInfo.InvariantCulture),
                r.FadeOut.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Csv(string.IsNullOrWhiteSpace(r.MotionMode) ? "still" : r.MotionMode),
                Csv(string.IsNullOrWhiteSpace(r.TransitionMode) ? "none" : r.TransitionMode),
                r.TransitionSec.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Csv(r.SourcePath),
                Csv(r.Status),
                r.SourceIn.ToString(System.Globalization.CultureInfo.InvariantCulture),
                r.SourceOut.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        File.WriteAllText(Path.Combine(p.RootPath, "00_project", "media_timeline.csv"),
            sb.ToString(), new UTF8Encoding(true));
    }

    public static List<MediaClipRow>? LoadCsv(ProjectData p)
    {
        string path = Path.Combine(p.RootPath, "00_project", "media_timeline.csv");
        if (!File.Exists(path)) return null;
        var rows = new List<MediaClipRow>();
        foreach (string line in File.ReadAllLines(path).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var f = ParseCsvLine(line);
            if (f.Count < 8) continue;

            // V0.2: mediaNo,mediaType,start,duration,end,fitMode,sourcePath,status
            // V0.3/V0.4: mediaNo,mediaType,start,duration,end,fitMode,fadeIn,fadeOut,motionMode,sourcePath,status
            // V0.5: mediaNo,mediaType,start,duration,end,fitMode,fadeIn,fadeOut,motionMode,transitionMode,transitionSec,sourcePath,status
            // V0.7: V0.5 + sourceIn,sourceOut appended at the end
            bool v07 = f.Count >= 15;
            bool v05 = f.Count >= 13;
            bool v03 = !v05 && f.Count >= 11;
            double fadeIn = (v03 || v05) ? ParseDouble(f[6], 0) : 0;
            double fadeOut = (v03 || v05) ? ParseDouble(f[7], 0) : 0;
            string motionMode = (v03 || v05) ? f[8] : "still";
            string transitionMode = v05 ? f[9] : "none";
            double transitionSec = v05 ? ParseDouble(f[10], 0) : 0;
            double sourceIn = v07 ? ParseDouble(f[13], 0) : 0;
            double sourceOut = v07 ? ParseDouble(f[14], 0) : 0;
            int sourceIdx = v05 ? 11 : v03 ? 9 : 6;
            int statusIdx = v05 ? 12 : v03 ? 10 : 7;

            rows.Add(new MediaClipRow
            {
                MediaNo = int.Parse(f[0]),
                MediaType = f[1],
                Start = ParseDouble(f[2], 0),
                Duration = ParseDouble(f[3], 5),
                FitMode = string.IsNullOrWhiteSpace(f[5]) ? "cover" : f[5],
                FadeIn = fadeIn,
                FadeOut = fadeOut,
                MotionMode = string.IsNullOrWhiteSpace(motionMode) ? "still" : motionMode,
                TransitionMode = string.IsNullOrWhiteSpace(transitionMode) ? "none" : transitionMode,
                TransitionSec = transitionSec,
                SourcePath = f[sourceIdx],
                SourceIn = sourceIn,
                SourceOut = sourceOut,
                Status = f[statusIdx]
            });
        }
        NormalizeNumbers(rows);
        return rows;
    }

    private static void NormalizeSourceTrim(MediaClipRow row)
    {
        if (!string.Equals(row.MediaType, "video", StringComparison.OrdinalIgnoreCase))
        {
            row.SourceIn = 0;
            row.SourceOut = 0;
            return;
        }

        row.SourceIn = Math.Round(Math.Max(0, row.SourceIn), 3);
        row.SourceOut = Math.Round(Math.Max(0, row.SourceOut), 3);
        if (row.SourceOut > 0 && row.SourceOut <= row.SourceIn + 0.001)
            row.SourceOut = 0;
    }

    private static string SafeName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? "media" : name;
    }

    private static string UniquePath(string dir, string fileName)
    {
        string path = Path.Combine(dir, fileName);
        if (!File.Exists(path)) return path;
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 2; ; i++)
        {
            string p = Path.Combine(dir, $"{stem}_{i}{ext}");
            if (!File.Exists(p)) return p;
        }
    }

    private static double ParseDouble(string s, double fallback)
        => double.TryParse(s, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;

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

public static class PromptGenerator
{
    public static (string KeyframeTxt, string VideoTxt) Build(ProjectData p, List<ClipRow> rows)
    {
        var kf = new StringBuilder();
        var vd = new StringBuilder();
        foreach (var r in rows)
        {
            string tag = string.IsNullOrWhiteSpace(r.SceneZh) ? "" : $" {r.SceneZh}";
            string scene = string.IsNullOrWhiteSpace(r.Scene)
                ? $"Scene for lyric: {(r.Lyric.Length > 0 ? r.Lyric : "(instrumental)")}"
                : r.Scene.Trim();

            kf.AppendLine($"=== Keyframe {r.ClipNo:00} [{r.Timecode}]{tag} ===");
            kf.AppendLine($"{scene}. {p.IdentityPrompt} {Defaults.KeyframeRules}");
            kf.AppendLine($"Negative: {p.NegativePrompt}");
            kf.AppendLine();

            vd.AppendLine($"=== Video {r.ClipNo:00} [{r.Timecode}]{tag} (use {r.Keyframe}) ===");
            vd.AppendLine($"{p.VideoCommonBlock} Scene: {scene}. Motion: subtle only — " +
                "blinking, breathing, slow push-in, drifting rain or hair movement. " +
                p.IdentityPrompt);
            vd.AppendLine($"Negative: {p.NegativePrompt}");
            vd.AppendLine();
        }
        return (kf.ToString(), vd.ToString());
    }

    public static void Export(ProjectData p, List<ClipRow> rows)
    {
        var (k, v) = Build(p, rows);
        string dir = Path.Combine(p.RootPath, "00_project");
        File.WriteAllText(Path.Combine(dir, "keyframe_prompts.txt"), k, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(dir, "video_prompts.txt"), v, new UTF8Encoding(false));
    }
}
