using System.Text.Json.Serialization;

namespace MVStudio.Core;

public class ProjectData
{
    public string SchemaVersion { get; set; } = "0.7";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public double DurationSec { get; set; }
    public string AspectRatio { get; set; } = "16:9";
    public int Fps { get; set; } = 30;
    public double ClipSec { get; set; } = 10;
    public int ClipCount { get; set; }
    public double LastClipSec { get; set; }
    public string Style { get; set; } = "korean_drama_rain";
    public string IdentityPrompt { get; set; } = Defaults.IdentityBlock;
    public string VideoCommonBlock { get; set; } = Defaults.VideoBlock;
    public string NegativePrompt { get; set; } = Defaults.Negative;
    public string CreatedAt { get; set; } = DateTime.UtcNow.ToString("o");

    [JsonIgnore] public string RootPath { get; set; } = "";
}

/// <summary>timeline.csv 的一列，也直接綁定到 WPF DataGrid。</summary>
public class ClipRow
{
    public int ClipNo { get; set; }
    public double Start { get; set; }
    public double End { get; set; }
    public string Timecode { get; set; } = "";
    public string Lyric { get; set; } = "";
    public string SceneZh { get; set; } = "";
    public string Scene { get; set; } = "";
    public string Keyframe { get; set; } = "";
    public string Video { get; set; } = "";
    // 素材狀態（Asset Check 填入，UI 顯示紅黃綠）
    public string KeyframeStatus { get; set; } = "";
    public string VideoStatus { get; set; } = "";
}

/// <summary>
/// 進度條式 MV 剪輯時間軸的一列：歌曲當底，影片/照片依 Start + Duration 排列。
/// SourcePath 會指向專案內 07_media_sources 的複製檔，避免原始檔移動後專案失效。
/// </summary>
public class MediaClipRow
{
    public int MediaNo { get; set; }
    public string MediaType { get; set; } = "video"; // video / image
    public string SourcePath { get; set; } = "";
    public double Start { get; set; }
    public double Duration { get; set; } = 5;
    public double End
    {
        get => Math.Round(Start + Duration, 3);
        set => Duration = Math.Max(0.1, Math.Round(value - Start, 3));
    }
    public string FitMode { get; set; } = "cover"; // cover / contain

    /// <summary>單段畫面淡入秒數。V0.3 以黑場 fade 實作，適合 MV 段落切換。</summary>
    public double FadeIn { get; set; } = 0.0;

    /// <summary>單段畫面淡出秒數。V0.3 以黑場 fade 實作，適合 MV 段落切換。</summary>
    public double FadeOut { get; set; } = 0.0;

    /// <summary>照片動態/鏡頭運動：still / slowZoomIn / slowZoomOut。V0.4 會在照片輸出時套用 Ken Burns 式運鏡。</summary>
    public string MotionMode { get; set; } = "still";

    /// <summary>與下一段之間的轉場模式：none / xfade。V0.5 會在輸出時套用 FFmpeg xfade。</summary>
    public string TransitionMode { get; set; } = "none";

    /// <summary>與下一段交叉轉場秒數。通常 0.3~1.0 秒。</summary>
    public double TransitionSec { get; set; } = 0.0;

    /// <summary>影片來源內部起點秒數。照片會忽略此欄位。</summary>
    public double SourceIn { get; set; } = 0.0;

    /// <summary>影片來源內部終點秒數；0 代表取到原片結尾。照片會忽略此欄位。</summary>
    public double SourceOut { get; set; } = 0.0;

    public string Status { get; set; } = "";

    [JsonIgnore] public string FileName => Path.GetFileName(SourcePath);
    [JsonIgnore] public string MediaLabel => MediaType == "image" ? "照片" : "影片";
    [JsonIgnore] public string Timecode => $"{TimelineEngine.FmtTs(Start)}-{TimelineEngine.FmtTs(End)}";
    [JsonIgnore] public string SourceTrimLabel
        => MediaType == "image" ? ""
        : SourceOut > SourceIn
            ? $"{TimelineEngine.FmtTs(SourceIn)}-{TimelineEngine.FmtTs(SourceOut)}"
            : SourceIn > 0
                ? $"{TimelineEngine.FmtTs(SourceIn)}-到尾"
                : "完整原片";
}


/// <summary>V0.4 字幕/歌詞軌。可以由 timeline.csv、lyrics.txt、SRT/LRC/TXT 匯入，輸出時可燒錄到 composer_mv.mp4。</summary>
public class SubtitleRow
{
    public int SubNo { get; set; }
    public double Start { get; set; }
    public double End { get; set; }
    public string Text { get; set; } = "";
    public string Style { get; set; } = "default"; // default / small
    public string Status { get; set; } = "OK";

    [JsonIgnore] public double Duration => Math.Round(Math.Max(0, End - Start), 3);
    [JsonIgnore] public string Timecode => $"{TimelineEngine.FmtTs(Start)}-{TimelineEngine.FmtTs(End)}";
}

// ---- templates.json 對應 ----
public class TemplateFile
{
    public string SchemaVersion { get; set; } = "0.1";
    public Dictionary<string, StyleTemplate> Templates { get; set; } = new();
}

public class StyleTemplate
{
    public string Label { get; set; } = "";
    public string Description { get; set; } = "";
    public List<Act> Acts { get; set; } = new();
}

public class Act
{
    public string Name { get; set; } = "";
    public string LabelZh { get; set; } = "";
    public double EndRatio { get; set; }
    public string Setting { get; set; } = "";
    public string Mood { get; set; } = "";
    public List<Shot> Shots { get; set; } = new();
}

public class Shot
{
    public string Zh { get; set; } = "";
    public string En { get; set; } = "";
}

public static class Defaults
{
    public const string IdentityBlock =
        "Keep the heroine exactly the same as the reference images: the same " +
        "beautiful young East Asian woman, long dark auburn hair, fair skin, " +
        "refined oval face, soft expressive eyes, natural makeup, slim attractive " +
        "well-proportioned feminine figure, elegant and graceful mature charm. " +
        "Preserve her identity, hairstyle, beauty, and body proportions. " +
        "Do not change her into a different person.";

    public const string VideoBlock =
        "Use the corresponding keyframe image for this clip. Create a cinematic " +
        "Korean drama style music video shot with subtle natural motion only. " +
        "Silent video, no audio, no dialogue, no subtitles, no on-screen text, " +
        "no watermark.";

    public const string Negative =
        "cartoon, anime, text, subtitles, watermark, extra people, " +
        "different face, changed age, changed hair color, distorted anatomy";

    public const string KeyframeRules =
        "Photorealistic cinematic still, 16:9. No text, no subtitles, " +
        "no watermark, no logo.";

    public const double RenderToleranceSec = 0.2;

    public static readonly string[] Folders =
    {
        "00_project", "01_audio", "02_lyrics", "03_character_refs",
        "04_keyframes", "05_video_clips", "06_output", "07_media_sources", "08_subtitles"
    };
}
