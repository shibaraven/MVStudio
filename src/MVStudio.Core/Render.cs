using System.Text;

namespace MVStudio.Core;

public record AssetReport(
    List<int> MissingKeyframes,
    List<int> MissingVideos,
    Dictionary<int, string> Clips,
    string Text);

public static class AssetChecker
{
    public static AssetReport Check(ProjectData p, bool probeDetails = true)
    {
        int n = p.ClipCount;
        string kfDir = Path.Combine(p.RootPath, "04_keyframes");
        string vcDir = Path.Combine(p.RootPath, "05_video_clips");
        var missKf = new List<int>();
        var missVc = new List<int>();
        var clips = new Dictionary<int, string>();

        for (int i = 1; i <= n; i++)
        {
            string prefix = i.ToString("00");
            bool hasKf = Directory.Exists(kfDir) && Directory
                .EnumerateFiles(kfDir)
                .Any(f => Path.GetFileName(f).StartsWith(prefix) &&
                          (f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                           f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                           f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)));
            if (!hasKf) missKf.Add(i);

            string? vc = Directory.Exists(vcDir)
                ? Directory.EnumerateFiles(vcDir)
                    .FirstOrDefault(f => Path.GetFileName(f).StartsWith(prefix) &&
                                         MediaTimelineStore.VideoExtensions.Contains(
                                             Path.GetExtension(f).ToLowerInvariant()))
                : null;
            if (vc is not null) clips[i] = vc; else missVc.Add(i);
        }

        var sb = new StringBuilder();
        sb.AppendLine($"素材檢查報告  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"目標: Keyframe {n} 張 / 影片 {n} 支");
        sb.AppendLine();
        sb.AppendLine($"Keyframe: 已有 {n - missKf.Count} / 缺 {missKf.Count}" +
            (missKf.Count > 0 ? $" -> 缺號: [{string.Join(", ", missKf)}]" : " ✓"));
        sb.AppendLine($"影片:     已有 {n - missVc.Count} / 缺 {missVc.Count}" +
            (missVc.Count > 0 ? $" -> 缺號: [{string.Join(", ", missVc)}]" : " ✓"));

        if (probeDetails && clips.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("影片長度/規格:");
            foreach (var (i, path) in clips.OrderBy(kv => kv.Key))
            {
                double d = Ffmpeg.ProbeDuration(path);
                var pr = Ffmpeg.ProbeVideo(path);
                double expected = i == n ? p.LastClipSec : p.ClipSec;
                string flag = Math.Abs(d - expected) <= 1.0 ? "" : $"  ⚠ 預期約 {expected}s";
                sb.AppendLine($"  {Path.GetFileName(path)}  {d,6:0.00}s  {pr.Width}x{pr.Height} @{pr.Fps}fps{flag}");
            }
        }

        string text = sb.ToString();
        File.WriteAllText(Path.Combine(p.RootPath, "00_project", "missing_report.txt"),
            text, new UTF8Encoding(false));
        return new AssetReport(missKf, missVc, clips, text);
    }
}

public static class RenderEngine
{
    /// <summary>Preflight + 合成 final_mv.mp4。log 逐行回報進度。</summary>
    public static string Render(ProjectData p, Action<string> log)
    {
        int n = p.ClipCount;

        // ---- Preflight ----
        string? audio = MediaTimelineStore.FindProjectAudio(p);
        if (audio is null)
            throw new InvalidOperationException("Preflight 失敗: 01_audio/ 沒有可用音訊檔 mp3/wav/m4a/aac/flac/ogg");
        double audioDur = Ffmpeg.ProbeDuration(audio);

        var report = AssetChecker.Check(p, probeDetails: false);
        if (report.MissingVideos.Count > 0)
            throw new InvalidOperationException(
                $"Preflight 失敗: 缺影片 [{string.Join(", ", report.MissingVideos)}]");

        var props0 = Ffmpeg.ProbeVideo(report.Clips[1]);
        bool mixed = report.Clips.Values.Any(c => Ffmpeg.ProbeVideo(c) != props0);
        log($"Preflight OK: {n} 支影片齊全 | 音訊 {audioDur:0.00}s | " +
            $"規格 {(mixed ? "不一致->將重編碼統一" : "一致")} " +
            $"({props0.Width}x{props0.Height} @{props0.Fps}fps)");

        double totalVideo = report.Clips.Values.Sum(Ffmpeg.ProbeDuration);
        string mode = Math.Abs(totalVideo - audioDur) <= Defaults.RenderToleranceSec ? "exact"
            : totalVideo > audioDur ? "trim" : "loop";
        log($"影片總長 {totalVideo:0.00}s vs 音樂 {audioDur:0.00}s -> 模式: {mode.ToUpper()}");

        // ---- 合併 ----
        string outDir = Path.Combine(p.RootPath, "06_output");
        string work = Path.Combine(outDir, "_work");
        Directory.CreateDirectory(work);
        string listFile = Path.Combine(work, "list.txt");
        File.WriteAllLines(listFile, report.Clips.OrderBy(kv => kv.Key)
            .Select(kv => $"file '{ConcatPath(kv.Value)}'"));

        string videoOnly = Path.Combine(work, "video_only.mp4");
        string fps = p.Fps.ToString();
        log("合併影片中（重編碼統一規格）...");
        var r = Ffmpeg.Run("ffmpeg", "-y", "-f", "concat", "-safe", "0", "-i", listFile,
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-r", fps, "-an", videoOnly);
        if (r.Code != 0) throw new InvalidOperationException("合併失敗:\n" + Tail(r.Err));

        string final = Path.Combine(outDir, "final_mv.mp4");
        string dur = Sec(audioDur);
        log("加入音訊並輸出 final_mv.mp4 ...");
        r = mode == "loop"
            ? Ffmpeg.Run("ffmpeg", "-y", "-stream_loop", "-1", "-i", videoOnly, "-i", audio,
                "-map", "0:v:0", "-map", "1:a:0",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-r", fps,
                "-c:a", "aac", "-b:a", "320k", "-t", dur, final)
            : Ffmpeg.Run("ffmpeg", "-y", "-i", videoOnly, "-i", audio,
                "-map", "0:v:0", "-map", "1:a:0",
                "-c:v", "copy", "-c:a", "aac", "-b:a", "320k", "-t", dur, final);
        if (r.Code != 0) throw new InvalidOperationException("合成失敗:\n" + Tail(r.Err));

        // ---- 驗收 ----
        double finalDur = Ffmpeg.ProbeDuration(final);
        double diff = Math.Abs(finalDur - audioDur);
        bool ok = diff <= Defaults.RenderToleranceSec;
        log($"驗收: 成品 {finalDur:0.000}s / 音樂 {audioDur:0.000}s / 誤差 {diff:0.000}s " +
            $"-> {(ok ? "合格 ✓" : "不合格 ✗ (>0.2s)")}");
        try { Directory.Delete(work, recursive: true); } catch { }
        if (!ok) throw new InvalidOperationException("長度驗收未通過");
        return final;
    }

    private static string Sec(double v)
        => v.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);

    private static string ConcatPath(string path)
        => Path.GetFullPath(path).Replace("\\", "/").Replace("'", "'\\''");

    private static string Tail(string s)
        => s.Length <= 1500 ? s : s[^1500..];
}

public static class ComposerRenderEngine
{
    /// <summary>
    /// V0.5：依 media_timeline.csv 排列影片與照片，輸出 composer_mv.mp4。
    /// - 影片可 trim 或 loop 到指定 Duration。
    /// - 照片支援 still / slowZoomIn / slowZoomOut Ken Burns 式運鏡。
    /// - 可套用 xfade 交叉轉場；若時間軸不足歌曲長度，尾端自動補黑畫面。
    /// - 可選擇將字幕/歌詞軌燒錄到成品。
    /// </summary>
    public static string Render(ProjectData p, List<MediaClipRow> rows, Action<string> log,
        List<SubtitleRow>? subtitles = null, bool burnSubtitles = true)
    {
        rows = rows.OrderBy(r => r.Start).ThenBy(r => r.MediaNo).ToList();
        if (rows.Count == 0) throw new InvalidOperationException("剪輯時間軸沒有任何影片或照片素材");

        string? audio = MediaTimelineStore.FindProjectAudio(p);
        if (audio is null)
            throw new InvalidOperationException("01_audio/ 沒有可用音訊檔 mp3/wav/m4a/aac/flac/ogg");
        double audioDur = Ffmpeg.ProbeDuration(audio);

        var (w, h) = OutputSize(p);
        int fps = p.Fps <= 0 ? 30 : p.Fps;
        int subCount = subtitles?.Count(s => !string.IsNullOrWhiteSpace(s.Text) && s.End > s.Start) ?? 0;
        log($"Composer Preflight OK: 素材 {rows.Count} 個 | 字幕 {subCount} 條 | 音訊 {audioDur:0.00}s | 輸出 {w}x{h}@{fps}fps");

        string outDir = Path.Combine(p.RootPath, "06_output");
        string work = Path.Combine(outDir, "_composer_work");
        if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
        Directory.CreateDirectory(work);

        var segments = new List<string>();
        var segmentDurations = new List<double>();
        var transitionsAfter = new List<double>();
        double cursor = 0;
        int segNo = 1;

        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (!File.Exists(row.SourcePath))
                throw new FileNotFoundException($"找不到素材: {row.SourcePath}");

            if (row.Start > cursor + 0.05)
            {
                double gap = row.Start - cursor;
                string gapPath = Path.Combine(work, $"seg_{segNo:000}_gap.mp4");
                log($"補空白段 {gap:0.00}s -> {Path.GetFileName(gapPath)}");
                EncodeBlack(gapPath, gap, w, h, fps);
                segments.Add(gapPath);
                segmentDurations.Add(gap);
                transitionsAfter.Add(0);
                cursor = row.Start;
                segNo++;
            }
            else if (row.Start < cursor - 0.05)
            {
                log($"⚠ {row.MediaNo:000} 與前段時間重疊。V0.5 會以單軌順序輸出，建議用 xfade 轉場取代手動重疊。");
            }

            double dur = Math.Max(0.1, row.Duration);
            string outSeg = Path.Combine(work, $"seg_{segNo:000}_{row.MediaType}.mp4");
            string trimInfo = row.MediaType == "video" ? $" | source {row.SourceTrimLabel}" : "";
            log($"處理 {row.MediaNo:000} {row.MediaLabel}: {row.FileName} -> {dur:0.00}s{trimInfo} | {row.FitMode} | fade {row.FadeIn:0.##}/{row.FadeOut:0.##} | motion {row.MotionMode} | transition {row.TransitionMode} {row.TransitionSec:0.##}s");
            EncodeMediaSegment(row, outSeg, dur, w, h, fps);
            segments.Add(outSeg);
            segmentDurations.Add(dur);

            double timelineStart = Math.Max(cursor, row.Start);
            double nextTransition = 0;
            double rowEndOnTimeline = timelineStart + dur;
            if (i < rows.Count - 1)
            {
                var next = rows[i + 1];
                bool touchesNext = next.Start <= rowEndOnTimeline + 0.05;
                if (touchesNext && string.Equals(row.TransitionMode, "xfade", StringComparison.OrdinalIgnoreCase))
                    nextTransition = Math.Clamp(row.TransitionSec, 0, Math.Min(dur, Math.Max(0.1, next.Duration)) / 2.0);
            }
            transitionsAfter.Add(Math.Round(nextTransition, 3));

            cursor = rowEndOnTimeline;
            segNo++;
        }

        if (cursor < audioDur - 0.05)
        {
            double tail = audioDur - cursor;
            string tailPath = Path.Combine(work, $"seg_{segNo:000}_tail_black.mp4");
            log($"時間軸短於歌曲，尾端補黑畫面 {tail:0.00}s");
            EncodeBlack(tailPath, tail, w, h, fps);
            segments.Add(tailPath);
            segmentDurations.Add(tail);
            transitionsAfter.Add(0);
            cursor += tail;
        }
        else if (cursor > audioDur + 0.05)
        {
            log($"時間軸 {cursor:0.00}s 長於歌曲 {audioDur:0.00}s，最後輸出會以歌曲長度裁切。");
        }

        string videoOnly = Path.Combine(work, "composer_video_only.mp4");
        ComposeSegments(segments, segmentDurations, transitionsAfter, videoOnly, w, h, fps, audioDur, work, log);

        string final = Path.Combine(outDir, "composer_mv.mp4");
        bool hasSubtitle = burnSubtitles && subtitles is not null && subtitles.Any(s => !string.IsNullOrWhiteSpace(s.Text) && s.End > s.Start);
        (int Code, string Out, string Err) r;

        if (hasSubtitle)
        {
            string assPath = Path.Combine(work, "composer_subtitles.ass");
            SubtitleStore.ExportAss(p, subtitles!, assPath);
            log("加入歌曲音訊並燒錄字幕/歌詞軌 -> composer_mv.mp4 ...");
            r = Ffmpeg.Run("ffmpeg", "-y", "-i", videoOnly, "-i", audio,
                "-map", "0:v:0", "-map", "1:a:0",
                "-vf", $"ass={EscapeFilterPath(assPath)}",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-preset", "medium", "-crf", "18",
                "-c:a", "aac", "-b:a", "320k",
                "-t", Sec(audioDur), final);
        }
        else
        {
            log("加入歌曲音訊並輸出 composer_mv.mp4 ...");
            r = Ffmpeg.Run("ffmpeg", "-y", "-i", videoOnly, "-i", audio,
                "-map", "0:v:0", "-map", "1:a:0",
                "-c:v", "copy", "-c:a", "aac", "-b:a", "320k",
                "-t", Sec(audioDur), final);
        }
        if (r.Code != 0) throw new InvalidOperationException("合成失敗:\n" + Tail(r.Err));

        if (subtitles is not null && subtitles.Count > 0)
        {
            string ass = SubtitleStore.ExportAss(p, subtitles);
            string srt = SubtitleStore.ExportSrt(p, subtitles);
            log($"字幕檔已同步輸出: {Path.GetFileName(ass)} / {Path.GetFileName(srt)}");
        }

        double finalDur = Ffmpeg.ProbeDuration(final);
        double diff = Math.Abs(finalDur - audioDur);
        log($"驗收: 成品 {finalDur:0.000}s / 歌曲 {audioDur:0.000}s / 誤差 {diff:0.000}s");
        try { Directory.Delete(work, recursive: true); } catch { }
        if (diff > Defaults.RenderToleranceSec) throw new InvalidOperationException("長度驗收未通過");
        return final;
    }


    /// <summary>
    /// V0.5：只輸出目前選取素材的快速預覽。輸出檔：06_output/composer_preview_selected.mp4。
    /// 音訊會從第一個選取素材在歌曲中的 Start 秒開始擷取，方便確認節奏與畫面銜接。
    /// </summary>
    public static string RenderPreviewSelection(ProjectData p, List<MediaClipRow> selectedRows, Action<string> log,
        List<SubtitleRow>? subtitles = null, bool burnSubtitles = false)
    {
        selectedRows = selectedRows.OrderBy(r => r.Start).ThenBy(r => r.MediaNo).ToList();
        if (selectedRows.Count == 0) throw new InvalidOperationException("請先在剪輯時間軸選取一個或多個素材");

        string? audio = MediaTimelineStore.FindProjectAudio(p);
        if (audio is null)
            throw new InvalidOperationException("01_audio/ 沒有可用音訊檔 mp3/wav/m4a/aac/flac/ogg");
        double audioDur = Ffmpeg.ProbeDuration(audio);

        var (w, h) = OutputSize(p);
        int fps = p.Fps <= 0 ? 30 : p.Fps;
        string outDir = Path.Combine(p.RootPath, "06_output");
        string work = Path.Combine(outDir, "_composer_preview_work");
        if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
        Directory.CreateDirectory(work);

        double audioStart = Math.Clamp(selectedRows.Min(r => r.Start), 0, Math.Max(0, audioDur - 0.1));
        var previewRows = new List<MediaClipRow>();
        double cursor = 0;
        for (int i = 0; i < selectedRows.Count; i++)
        {
            var src = selectedRows[i];
            previewRows.Add(new MediaClipRow
            {
                MediaNo = i + 1,
                MediaType = src.MediaType,
                SourcePath = src.SourcePath,
                Start = Math.Round(cursor, 3),
                Duration = Math.Round(Math.Max(0.1, src.Duration), 3),
                FitMode = src.FitMode,
                FadeIn = src.FadeIn,
                FadeOut = src.FadeOut,
                MotionMode = src.MotionMode,
                TransitionMode = i < selectedRows.Count - 1 ? src.TransitionMode : "none",
                TransitionSec = i < selectedRows.Count - 1 ? src.TransitionSec : 0,
                SourceIn = src.SourceIn,
                SourceOut = src.SourceOut,
                Status = src.Status
            });
            cursor += Math.Max(0.1, src.Duration);
        }

        var segments = new List<string>();
        var durations = new List<double>();
        var transitions = new List<double>();
        for (int i = 0; i < previewRows.Count; i++)
        {
            var row = previewRows[i];
            if (!File.Exists(row.SourcePath))
                throw new FileNotFoundException($"找不到素材: {row.SourcePath}");
            double dur = Math.Max(0.1, row.Duration);
            string outSeg = Path.Combine(work, $"preview_seg_{i + 1:000}_{row.MediaType}.mp4");
            string trimInfo = row.MediaType == "video" ? $" | source {row.SourceTrimLabel}" : "";
            log($"預覽處理 {row.MediaNo:000} {row.MediaLabel}: {row.FileName} -> {dur:0.00}s{trimInfo} | transition {row.TransitionMode} {row.TransitionSec:0.##}s");
            EncodeMediaSegment(row, outSeg, dur, w, h, fps);
            segments.Add(outSeg);
            durations.Add(dur);

            double trans = 0;
            if (i < previewRows.Count - 1 && string.Equals(row.TransitionMode, "xfade", StringComparison.OrdinalIgnoreCase))
                trans = Math.Clamp(row.TransitionSec, 0, Math.Min(dur, previewRows[i + 1].Duration) / 2.0);
            transitions.Add(Math.Round(trans, 3));
        }

        double previewDur = Math.Min(audioDur - audioStart, Math.Max(0.1, durations.Sum() - transitions.Where(t => t > 0.001).Sum()));
        string videoOnly = Path.Combine(work, "preview_video_only.mp4");
        ComposeSegments(segments, durations, transitions, videoOnly, w, h, fps, previewDur, work, log);

        string final = Path.Combine(outDir, "composer_preview_selected.mp4");
        bool hasSubtitle = burnSubtitles && subtitles is not null && subtitles.Any(s => !string.IsNullOrWhiteSpace(s.Text) && s.End > audioStart && s.Start < audioStart + previewDur);
        (int Code, string Out, string Err) r;
        if (hasSubtitle)
        {
            var adjusted = subtitles!
                .Where(s => !string.IsNullOrWhiteSpace(s.Text) && s.End > audioStart && s.Start < audioStart + previewDur)
                .Select((s, idx) => new SubtitleRow
                {
                    SubNo = idx + 1,
                    Start = Math.Round(Math.Max(0, s.Start - audioStart), 3),
                    End = Math.Round(Math.Min(previewDur, s.End - audioStart), 3),
                    Text = s.Text,
                    Style = s.Style,
                    Status = s.Status
                })
                .Where(s => s.End > s.Start)
                .ToList();
            string assPath = Path.Combine(work, "preview_subtitles.ass");
            SubtitleStore.ExportAss(p, adjusted, assPath);
            log("加入預覽音訊並燒錄字幕 -> composer_preview_selected.mp4 ...");
            r = Ffmpeg.Run("ffmpeg", "-y", "-i", videoOnly, "-ss", Sec(audioStart), "-i", audio,
                "-map", "0:v:0", "-map", "1:a:0",
                "-vf", $"ass={EscapeFilterPath(assPath)}",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-preset", "medium", "-crf", "18",
                "-c:a", "aac", "-b:a", "192k",
                "-t", Sec(previewDur), final);
        }
        else
        {
            log("加入預覽音訊 -> composer_preview_selected.mp4 ...");
            r = Ffmpeg.Run("ffmpeg", "-y", "-i", videoOnly, "-ss", Sec(audioStart), "-i", audio,
                "-map", "0:v:0", "-map", "1:a:0",
                "-c:v", "copy", "-c:a", "aac", "-b:a", "192k",
                "-t", Sec(previewDur), final);
        }
        if (r.Code != 0) throw new InvalidOperationException("預覽輸出失敗:\n" + Tail(r.Err));
        log($"預覽輸出完成: {final}");
        try { Directory.Delete(work, recursive: true); } catch { }
        return final;
    }

    private static void ComposeSegments(List<string> segments, List<double> durations, List<double> transitionsAfter,
        string videoOnly, int w, int h, int fps, double targetDuration, string work, Action<string> log)
    {
        if (segments.Count == 0) throw new InvalidOperationException("沒有可串接的影片片段");
        if (segments.Count == 1)
        {
            File.Copy(segments[0], videoOnly, overwrite: true);
            PadVideoIfShort(videoOnly, targetDuration, w, h, fps, work, log);
            return;
        }

        bool useXfade = transitionsAfter.Take(segments.Count - 1).Any(t => t > 0.001);
        if (!useXfade)
        {
            string listFile = Path.Combine(work, "composer_list.txt");
            File.WriteAllLines(listFile, segments.Select(s => $"file '{ConcatPath(s)}'"));
            log("串接所有片段...");
            var r = Ffmpeg.Run("ffmpeg", "-y", "-f", "concat", "-safe", "0", "-i", listFile,
                "-c", "copy", videoOnly);
            if (r.Code != 0) throw new InvalidOperationException("串接失敗:\n" + Tail(r.Err));
            PadVideoIfShort(videoOnly, targetDuration, w, h, fps, work, log);
            return;
        }

        log("套用 V0.5 XFade 交叉轉場...");
        var args = new List<string> { "-y" };
        foreach (string seg in segments)
        {
            args.Add("-i");
            args.Add(seg);
        }

        var filter = new StringBuilder();
        string last = "[0:v]";
        double acc = Math.Max(0.1, durations[0]);
        for (int i = 1; i < segments.Count; i++)
        {
            double desired = transitionsAfter.Count >= i ? transitionsAfter[i - 1] : 0;
            if (desired <= 0.001) desired = 0.01; // 視覺上接近硬切，但讓 xfade filter graph 可連續運作。
            double maxDur = Math.Max(0.001, Math.Min(durations[i - 1], durations[i]) / 2.0);
            double trans = Math.Min(desired, maxDur);
            double offset = Math.Max(0, acc - trans);
            string outLabel = i == segments.Count - 1 ? "[vout]" : $"[xf{i}]";
            filter.Append(last)
                .Append($"[{i}:v]xfade=transition=fade:duration={Sec(trans)}:offset={Sec(offset)}")
                .Append(outLabel)
                .Append(';');
            last = outLabel;
            acc = acc + Math.Max(0.1, durations[i]) - trans;
        }

        args.Add("-filter_complex");
        args.Add(filter.ToString().TrimEnd(';'));
        args.AddRange(new[] { "-map", "[vout]", "-an", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-preset", "medium", "-crf", "18", videoOnly });
        var xr = Ffmpeg.Run("ffmpeg", args.ToArray());
        if (xr.Code != 0) throw new InvalidOperationException("XFade 串接失敗:\n" + Tail(xr.Err));
        PadVideoIfShort(videoOnly, targetDuration, w, h, fps, work, log);
    }

    private static void PadVideoIfShort(string videoOnly, double targetDuration, int w, int h, int fps, string work, Action<string> log)
    {
        if (targetDuration <= 0.1) return;
        double current = Ffmpeg.ProbeDuration(videoOnly);
        if (current >= targetDuration - 0.05) return;
        double tail = targetDuration - current;
        string tailPath = Path.Combine(work, "xfade_tail_black.mp4");
        string padded = Path.Combine(work, "composer_video_padded.mp4");
        log($"交叉轉場後影片短於目標 {tail:0.00}s，尾端補黑畫面。 ");
        EncodeBlack(tailPath, tail, w, h, fps);
        string listFile = Path.Combine(work, "composer_pad_list.txt");
        File.WriteAllLines(listFile, new[] { $"file '{ConcatPath(videoOnly)}'", $"file '{ConcatPath(tailPath)}'" });
        var r = Ffmpeg.Run("ffmpeg", "-y", "-f", "concat", "-safe", "0", "-i", listFile, "-c", "copy", padded);
        if (r.Code != 0) throw new InvalidOperationException("補尾端黑畫面失敗:\n" + Tail(r.Err));
        File.Copy(padded, videoOnly, overwrite: true);
    }

    private static void EncodeMediaSegment(MediaClipRow row, string output, double duration, int w, int h, int fps)
    {
        string vf = row.MediaType == "image"
            ? BuildImageFilter(row, duration, w, h, fps)
            : BuildVideoFilter(row, duration, w, h, fps);
        string dur = Sec(duration);
        var r = row.MediaType == "image"
            ? Ffmpeg.Run("ffmpeg", "-y", "-loop", "1", "-framerate", fps.ToString(),
                "-t", dur, "-i", row.SourcePath,
                "-vf", vf, "-r", fps.ToString(), "-an", "-c:v", "libx264", "-pix_fmt", "yuv420p", output)
            : EncodeVideoSegment(row, output, duration, vf, fps);
        if (r.Code != 0) throw new InvalidOperationException($"轉檔失敗: {row.FileName}\n" + Tail(r.Err));
    }

    private static (int Code, string Out, string Err) EncodeVideoSegment(MediaClipRow row,
        string output, double duration, string vf, int fps)
    {
        string input = row.SourcePath;
        double sourceIn = Math.Max(0, row.SourceIn);
        double sourceOut = Math.Max(0, row.SourceOut);
        string dur = Sec(duration);

        if (sourceOut > sourceIn + 0.001)
        {
            double trimDur = Math.Max(0.1, sourceOut - sourceIn);
            string trimmed = Path.Combine(Path.GetDirectoryName(output)!,
                Path.GetFileNameWithoutExtension(output) + "_source_trim.mp4");
            var trim = Ffmpeg.Run("ffmpeg", "-y", "-i", row.SourcePath,
                "-ss", Sec(sourceIn), "-t", Sec(trimDur),
                "-an", "-c:v", "libx264", "-pix_fmt", "yuv420p", trimmed);
            if (trim.Code != 0) return trim;
            input = trimmed;
            sourceIn = 0;
        }

        if (sourceIn > 0.001)
        {
            return Ffmpeg.Run("ffmpeg", "-y", "-stream_loop", "-1",
                "-ss", Sec(sourceIn), "-i", input,
                "-t", dur, "-vf", vf, "-r", fps.ToString(), "-an",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", output);
        }

        return Ffmpeg.Run("ffmpeg", "-y", "-stream_loop", "-1", "-i", input,
            "-t", dur, "-vf", vf, "-r", fps.ToString(), "-an",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", output);
    }

    private static void EncodeBlack(string output, double duration, int w, int h, int fps)
    {
        var r = Ffmpeg.Run("ffmpeg", "-y", "-f", "lavfi", "-i", $"color=c=black:s={w}x{h}:r={fps}",
            "-t", Sec(duration), "-an", "-c:v", "libx264", "-pix_fmt", "yuv420p", output);
        if (r.Code != 0) throw new InvalidOperationException("補黑畫面失敗:\n" + Tail(r.Err));
    }

    private static string BuildVideoFilter(MediaClipRow row, double duration, int w, int h, int fps)
    {
        bool contain = string.Equals(row.FitMode, "contain", StringComparison.OrdinalIgnoreCase);
        string baseFilter = contain
            ? $"scale={w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fps}"
            : $"scale={w}:{h}:force_original_aspect_ratio=increase,crop={w}:{h},setsar=1,fps={fps}";

        return AddFade(baseFilter, row, duration);
    }

    private static string BuildImageFilter(MediaClipRow row, double duration, int w, int h, int fps)
    {
        string mode = (row.MotionMode ?? "still").Trim();
        int frames = Math.Max(1, (int)Math.Round(duration * fps));
        bool contain = string.Equals(row.FitMode, "contain", StringComparison.OrdinalIgnoreCase);
        string filter;

        if (string.Equals(mode, "slowZoomIn", StringComparison.OrdinalIgnoreCase))
        {
            filter = $"scale={w}:{h}:force_original_aspect_ratio=increase,crop={w}:{h},zoompan=z='min(zoom+0.0015,1.12)':d={frames}:s={w}x{h}:fps={fps},setsar=1";
        }
        else if (string.Equals(mode, "slowZoomOut", StringComparison.OrdinalIgnoreCase))
        {
            filter = $"scale={w}:{h}:force_original_aspect_ratio=increase,crop={w}:{h},zoompan=z='max(1.12-0.0015*on,1.0)':d={frames}:s={w}x{h}:fps={fps},setsar=1";
        }
        else
        {
            filter = contain
                ? $"scale={w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fps}"
                : $"scale={w}:{h}:force_original_aspect_ratio=increase,crop={w}:{h},setsar=1,fps={fps}";
        }
        return AddFade(filter, row, duration);
    }

    private static string AddFade(string baseFilter, MediaClipRow row, double duration)
    {
        var filters = new List<string> { baseFilter };
        double fadeIn = Math.Clamp(row.FadeIn, 0, duration / 2);
        double fadeOut = Math.Clamp(row.FadeOut, 0, duration / 2);
        if (fadeIn > 0.001)
            filters.Add($"fade=t=in:st=0:d={Sec(fadeIn)}");
        if (fadeOut > 0.001)
            filters.Add($"fade=t=out:st={Sec(Math.Max(0, duration - fadeOut))}:d={Sec(fadeOut)}");
        return string.Join(",", filters);
    }

    private static (int W, int H) OutputSize(ProjectData p)
        => p.AspectRatio == "9:16" ? (1080, 1920) : (1920, 1080);

    private static string Sec(double v)
        => v.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);

    private static string EscapeFilterPath(string path)
    {
        // FFmpeg filter path needs forward slashes and escaped ':' on Windows.
        return Path.GetFullPath(path)
            .Replace("\\", "/")
            .Replace(":", "\\:")
            .Replace("'", "\\'")
            .Replace(",", "\\,");
    }

    private static string ConcatPath(string path)
        => Path.GetFullPath(path).Replace("\\", "/").Replace("'", "'\\''");

    private static string Tail(string s)
        => s.Length <= 1500 ? s : s[^1500..];
}
