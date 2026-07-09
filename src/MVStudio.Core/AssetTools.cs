using System.Text;
using System.Text.RegularExpressions;

namespace MVStudio.Core;

public static class AssetTools
{
    /// <summary>從檔名抽出片段編號：取主檔名中第一組 1-3 位數字。</summary>
    public static int? NormalizeNumber(string filename)
    {
        var m = Regex.Match(Path.GetFileNameWithoutExtension(filename), @"(\d{1,3})");
        return m.Success ? int.Parse(m.Value) : null;
    }

    /// <summary>把資料夾內含編號的檔案統一為 NN.ext。回傳 log。</summary>
    public static List<string> BatchRename(string folder, string[] exts, int n)
    {
        var log = new List<string>();
        if (!Directory.Exists(folder)) { log.Add("  （資料夾不存在）"); return log; }

        var files = Directory.EnumerateFiles(folder)
            .Where(f => exts.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .OrderBy(f => f).ToList();

        var plan = new Dictionary<int, (string Src, string Dst)>();
        foreach (var f in files)
        {
            int? num = NormalizeNumber(f);
            if (num is null || num < 1 || num > n)
            { log.Add($"  略過 {Path.GetFileName(f)}（無法辨識 1-{n} 的編號）"); continue; }

            string dst = Path.Combine(folder,
                $"{num:00}{Path.GetExtension(f).ToLowerInvariant()}");
            if (Path.GetFileName(f) == Path.GetFileName(dst)) continue;
            if (plan.ContainsKey(num.Value))
            { log.Add($"  ⚠ 衝突 {Path.GetFileName(f)} -> {Path.GetFileName(dst)}（編號重複，未處理）"); continue; }
            plan[num.Value] = (f, dst);
        }

        foreach (var (num, (src, dst)) in plan.OrderBy(kv => kv.Key))
        {
            if (File.Exists(dst) && !string.Equals(src, dst, StringComparison.OrdinalIgnoreCase))
            { log.Add($"  ⚠ 衝突 {Path.GetFileName(src)} -> {Path.GetFileName(dst)}（目標已存在，未處理）"); continue; }
            File.Move(src, dst);
            log.Add($"  {Path.GetFileName(src)} -> {Path.GetFileName(dst)}");
        }
        if (log.Count == 0) log.Add("  （無需變更）");
        return log;
    }

    /// <summary>找出片段對應的 Keyframe 圖檔路徑（NN 開頭的 png/jpg），無則 null。</summary>
    public static string? FindKeyframeImage(ProjectData p, int clipNo)
    {
        string dir = Path.Combine(p.RootPath, "04_keyframes");
        if (!Directory.Exists(dir)) return null;
        string prefix = clipNo.ToString("00");
        return Directory.EnumerateFiles(dir)
            .FirstOrDefault(f =>
                Path.GetFileName(f).StartsWith(prefix) &&
                (f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                 f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                 f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)));
    }
}

public enum Platform { Runway, Kling }

public static class PlatformExport
{
    /// <summary>輸出平台專用 prompt 檔，回傳輸出路徑。</summary>
    public static string Export(ProjectData p, List<ClipRow> rows, Platform platform)
    {
        var sb = new StringBuilder();
        sb.AppendLine(platform == Platform.Runway
            ? $"# Runway image-to-video prompts — {p.Title}（每段用對應 Keyframe 當首幀，長度 {p.ClipSec:0}s）"
            : $"# Kling image-to-video prompts — {p.Title}（每段上傳對應 Keyframe，長度 {p.ClipSec:0}s，負面詞貼到 Negative 欄）");
        sb.AppendLine();

        foreach (var r in rows)
        {
            string scene = string.IsNullOrWhiteSpace(r.Scene)
                ? $"Scene for lyric: {r.Lyric}" : r.Scene.Trim();
            string zh = string.IsNullOrWhiteSpace(r.SceneZh) ? "" : $" {r.SceneZh}";

            sb.AppendLine($"----- Clip {r.ClipNo:00} [{r.Timecode}]{zh} | 首幀圖: {r.Keyframe} -----");
            if (platform == Platform.Runway)
            {
                // Runway 偏好精簡單段描述，無獨立負面欄位 -> 負面規則融入句尾
                sb.AppendLine(
                    $"{scene}. Subtle natural motion only: blinking, breathing, slow push-in, " +
                    $"gentle rain or hair drift. Cinematic, photorealistic. " +
                    $"{p.IdentityPrompt} No text, no subtitles, no watermark, silent.");
            }
            else
            {
                // Kling 有獨立負面欄位 -> 分開輸出
                sb.AppendLine("PROMPT:");
                sb.AppendLine(
                    $"{p.VideoCommonBlock} Scene: {scene}. Motion: subtle only — blinking, " +
                    $"breathing, slow push-in, drifting rain or hair movement. {p.IdentityPrompt}");
                sb.AppendLine("NEGATIVE:");
                sb.AppendLine(p.NegativePrompt);
            }
            sb.AppendLine();
        }

        string name = platform == Platform.Runway ? "runway_prompts.txt" : "kling_prompts.txt";
        string path = Path.Combine(p.RootPath, "00_project", name);
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }
}
