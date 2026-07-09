using System.Text;
using MVStudio.Core;

static class Program
{
    private static int _passed;

    public static int Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "MVStudio.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            TestTimelineHeaderCompatibility(root);
            TestMediaTimelineSourceTrimCompatibility(root);
            TestSourceTrimPreviewRenderWhenFfmpegAvailable(root);
            Console.WriteLine($"PASS: {_passed} checks");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: " + ex.Message);
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void TestTimelineHeaderCompatibility(string root)
    {
        var p = NewProject(Path.Combine(root, "timeline"));
        string projectDir = Path.Combine(p.RootPath, "00_project");

        File.WriteAllText(Path.Combine(projectDir, "timeline.csv"),
            "clipNo,start,end,timecode,section,lyric,sceneZh,scene,keyframe,video\n" +
            "1,0,6,0:00-0:06,chorus,一句歌詞,場景中文,Scene text,01.png,01.mp4\n",
            new UTF8Encoding(true));
        var adaptive = TimelineEngine.LoadCsv(p)!;
        Assert(adaptive.Count == 1, "adaptive timeline row count");
        Assert(adaptive[0].SceneZh == "場景中文", "adaptive timeline sceneZh by header");
        Assert(adaptive[0].Scene == "Scene text", "adaptive timeline scene by header");

        File.WriteAllText(Path.Combine(projectDir, "timeline.csv"),
            "clipNo,start,end,timecode,lyric,scene,keyframe,video\n" +
            "2,6,12,0:06-0:12,第二句,Legacy scene,02.png,02.mp4\n",
            new UTF8Encoding(true));
        var legacy = TimelineEngine.LoadCsv(p)!;
        Assert(legacy.Count == 1, "legacy timeline row count");
        Assert(legacy[0].ClipNo == 2, "legacy timeline clipNo");
        Assert(legacy[0].SceneZh == "", "legacy timeline missing sceneZh fallback");
        Assert(legacy[0].Scene == "Legacy scene", "legacy timeline scene by header");
        _passed += 7;
    }

    private static void TestMediaTimelineSourceTrimCompatibility(string root)
    {
        var p = NewProject(Path.Combine(root, "media"));
        string csv = Path.Combine(p.RootPath, "00_project", "media_timeline.csv");

        File.WriteAllText(csv,
            "mediaNo,mediaType,start,duration,end,fitMode,sourcePath,status\n" +
            "1,video,0,5,5,cover,C:/media/clip.mp4,OK\n",
            new UTF8Encoding(true));
        var oldRows = MediaTimelineStore.LoadCsv(p)!;
        Assert(oldRows.Count == 1, "old media_timeline row count");
        Assert(oldRows[0].SourceIn == 0 && oldRows[0].SourceOut == 0, "old media_timeline trim defaults");

        oldRows[0].SourceIn = 1.25;
        oldRows[0].SourceOut = 3.75;
        MediaTimelineStore.SaveCsv(p, oldRows);
        var savedRows = MediaTimelineStore.LoadCsv(p)!;
        Assert(savedRows[0].SourceIn == 1.25, "sourceIn persisted");
        Assert(savedRows[0].SourceOut == 3.75, "sourceOut persisted");

        string header = File.ReadLines(csv).First();
        Assert(header.EndsWith("sourceIn,sourceOut", StringComparison.Ordinal), "v0.7 trim header appended");
        _passed += 5;
    }

    private static void TestSourceTrimPreviewRenderWhenFfmpegAvailable(string root)
    {
        if (!Ffmpeg.Available())
        {
            Console.WriteLine("SKIP: FFmpeg not available; source trim render smoke test skipped.");
            return;
        }

        var p = NewProject(Path.Combine(root, "render"));
        string audio = Path.Combine(p.RootPath, "01_audio", "song.wav");
        string video = Path.Combine(p.RootPath, "07_media_sources", "001_testsrc.mp4");

        var audioResult = Ffmpeg.Run("ffmpeg", "-y", "-loglevel", "error",
            "-f", "lavfi", "-i", "sine=frequency=440:duration=2",
            "-c:a", "pcm_s16le", audio);
        Assert(audioResult.Code == 0 && File.Exists(audio), "generated test audio");

        var videoResult = Ffmpeg.Run("ffmpeg", "-y", "-loglevel", "error",
            "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=15:duration=4",
            "-pix_fmt", "yuv420p", video);
        Assert(videoResult.Code == 0 && File.Exists(video), "generated test video");

        var rows = new List<MediaClipRow>
        {
            new()
            {
                MediaNo = 1,
                MediaType = "video",
                SourcePath = video,
                Start = 0,
                Duration = 1,
                FitMode = "cover",
                SourceIn = 1,
                SourceOut = 2,
                Status = "OK"
            }
        };

        string preview = ComposerRenderEngine.RenderPreviewSelection(p, rows, _ => { }, burnSubtitles: false);
        Assert(File.Exists(preview), "source trim preview output exists");
        double dur = Ffmpeg.ProbeDuration(preview);
        Assert(dur > 0.7 && dur < 1.4, "source trim preview duration");
        _passed += 4;
    }

    private static ProjectData NewProject(string root)
    {
        var p = new ProjectData
        {
            Title = "TEST",
            RootPath = root,
            DurationSec = 12,
            ClipSec = 6,
            ClipCount = 2,
            LastClipSec = 6,
            Fps = 15
        };
        ProjectStore.EnsureFolders(p);
        return p;
    }

    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
    }
}
