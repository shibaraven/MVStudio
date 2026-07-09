using System.Globalization;
using System.Text;

namespace MVStudio.Core;

public record EnergyPoint(double TimeSec, double Energy, bool IsPeak);

public static class AudioAnalysisEngine
{
    private const int SampleRate = 8000;
    private const double HopSec = 0.10;

    /// <summary>
    /// 產生歌曲波形圖，輸出到 00_project/waveform.png。
    /// 這張圖會顯示在剪輯時間軸上方，讓使用者依歌曲起伏排素材。
    /// </summary>
    public static string GenerateWaveform(ProjectData p, int width = 1800, int height = 180)
    {
        string? audio = MediaTimelineStore.FindProjectAudio(p)
            ?? throw new InvalidOperationException("01_audio/ 沒有可用音訊檔");

        string outDir = Path.Combine(p.RootPath, "00_project");
        Directory.CreateDirectory(outDir);
        string output = Path.Combine(outDir, "waveform.png");

        var r = Ffmpeg.Run("ffmpeg", "-y", "-i", audio,
            "-filter_complex", $"aformat=channel_layouts=mono,showwavespic=s={width}x{height}:colors=DodgerBlue",
            "-frames:v", "1", output);
        if (r.Code != 0) throw new InvalidOperationException("波形圖產生失敗:\n" + Tail(r.Err));
        return output;
    }

    /// <summary>
    /// 讀取音訊為 mono PCM 後做簡易能量峰值偵測。這不是專業 DJ beat tracker，
    /// 但對 MV 初剪很實用：通常能抓到鼓點、副歌起伏、強拍附近的位置。
    /// </summary>
    public static List<EnergyPoint> AnalyzeEnergy(ProjectData p, Action<string>? log = null)
    {
        string? audio = MediaTimelineStore.FindProjectAudio(p)
            ?? throw new InvalidOperationException("01_audio/ 沒有可用音訊檔");

        log?.Invoke("讀取音訊 PCM 並分析能量峰值...");
        var (code, data, err) = Ffmpeg.RunBinary("ffmpeg",
            "-v", "error", "-i", audio,
            "-ac", "1", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture),
            "-f", "s16le", "pipe:1");
        if (code != 0) throw new InvalidOperationException("音訊分析失敗:\n" + Tail(err));
        if (data.Length < 4) throw new InvalidOperationException("音訊分析失敗: PCM 資料為空");

        int samples = data.Length / 2;
        int hopSamples = Math.Max(1, (int)Math.Round(SampleRate * HopSec));
        var energy = new List<double>();

        for (int offset = 0; offset < samples; offset += hopSamples)
        {
            int end = Math.Min(samples, offset + hopSamples);
            double sum = 0;
            int count = 0;
            for (int i = offset; i < end; i++)
            {
                short v = BitConverter.ToInt16(data, i * 2);
                double x = v / 32768.0;
                sum += x * x;
                count++;
            }
            energy.Add(count == 0 ? 0 : Math.Sqrt(sum / count));
        }

        // 簡單平滑，避免一兩個 sample hop 造成誤判。
        var smooth = new List<double>(energy.Count);
        for (int i = 0; i < energy.Count; i++)
        {
            int a = Math.Max(0, i - 2);
            int b = Math.Min(energy.Count - 1, i + 2);
            smooth.Add(energy.Skip(a).Take(b - a + 1).Average());
        }

        double mean = smooth.Count == 0 ? 0 : smooth.Average();
        double std = smooth.Count == 0 ? 0 : Math.Sqrt(smooth.Average(v => Math.Pow(v - mean, 2)));
        double threshold = mean + std * 0.45;
        var result = new List<EnergyPoint>();
        double lastPeak = -999;

        for (int i = 0; i < smooth.Count; i++)
        {
            double t = i * HopSec;
            bool localMax = i > 0 && i < smooth.Count - 1 && smooth[i] >= smooth[i - 1] && smooth[i] >= smooth[i + 1];
            bool peak = localMax && smooth[i] >= threshold && (t - lastPeak) >= 0.35;
            if (peak) lastPeak = t;
            result.Add(new EnergyPoint(Math.Round(t, 3), smooth[i], peak));
        }

        SaveEnergyCsv(p, result);
        int peaks = result.Count(x => x.IsPeak);
        log?.Invoke($"音訊能量分析完成: {result.Count} 個時間點 / 峰值 {peaks} 個 -> 00_project\\audio_energy.csv");
        return result;
    }

    /// <summary>
    /// 依目前素材數量，把歌曲平均切點吸附到附近能量峰值，快速做 MV 初剪。
    /// </summary>
    public static List<double> BuildBeatSyncedCutPoints(ProjectData p, int clipCount,
        List<EnergyPoint>? energy = null, double minClipSec = 1.5)
    {
        if (clipCount <= 0) return new List<double> { 0, p.DurationSec };
        double total = Math.Max(0.1, p.DurationSec);
        energy ??= AnalyzeEnergy(p);
        var peaks = energy.Where(x => x.IsPeak).Select(x => x.TimeSec).ToList();

        var cuts = new List<double> { 0 };
        for (int i = 1; i < clipCount; i++)
        {
            double target = total * i / clipCount;
            double avgStep = total / clipCount;
            double window = Math.Clamp(avgStep * 0.35, 0.75, 2.2);

            double min = cuts[^1] + minClipSec;
            double max = total - minClipSec * (clipCount - i);
            if (max < min) max = min;

            var candidates = peaks
                .Where(x => x >= min && x <= max && Math.Abs(x - target) <= window)
                .OrderBy(x => Math.Abs(x - target))
                .ToList();

            double chosen = candidates.Count > 0 ? candidates[0] : Math.Clamp(target, min, max);
            cuts.Add(Math.Round(chosen, 3));
        }
        cuts.Add(Math.Round(total, 3));
        return cuts;
    }

    public static void ApplyBeatSync(ProjectData p, List<MediaClipRow> rows, Action<string>? log = null)
    {
        if (rows.Count == 0) return;
        var energy = AnalyzeEnergy(p, log);
        var cuts = BuildBeatSyncedCutPoints(p, rows.Count, energy);
        for (int i = 0; i < rows.Count; i++)
        {
            rows[i].MediaNo = i + 1;
            rows[i].Start = Math.Round(cuts[i], 3);
            rows[i].Duration = Math.Round(Math.Max(0.1, cuts[i + 1] - cuts[i]), 3);
        }
        SaveCutCsv(p, cuts);
        log?.Invoke($"Beat Sync 完成: 依 {rows.Count} 個素材產生 {rows.Count} 段切點 -> 00_project\\beat_cuts.csv");
    }

    private static void SaveEnergyCsv(ProjectData p, List<EnergyPoint> points)
    {
        string dir = Path.Combine(p.RootPath, "00_project");
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        sb.AppendLine("timeSec,energy,isPeak");
        foreach (var pt in points)
        {
            sb.AppendLine(string.Join(",",
                pt.TimeSec.ToString(CultureInfo.InvariantCulture),
                pt.Energy.ToString("0.000000", CultureInfo.InvariantCulture),
                pt.IsPeak ? "1" : "0"));
        }
        File.WriteAllText(Path.Combine(dir, "audio_energy.csv"), sb.ToString(), new UTF8Encoding(true));
    }

    private static void SaveCutCsv(ProjectData p, List<double> cuts)
    {
        string dir = Path.Combine(p.RootPath, "00_project");
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        sb.AppendLine("cutNo,timeSec,timecode");
        for (int i = 0; i < cuts.Count; i++)
        {
            sb.AppendLine($"{i},{cuts[i].ToString(CultureInfo.InvariantCulture)},{TimelineEngine.FmtTs(cuts[i])}");
        }
        File.WriteAllText(Path.Combine(dir, "beat_cuts.csv"), sb.ToString(), new UTF8Encoding(true));
    }

    private static string Tail(string s) => s.Length <= 1500 ? s : s[^1500..];
}
