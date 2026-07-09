using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace MVStudio.Core;

public record VideoProps(int Width, int Height, double Fps);

public static class Ffmpeg
{
    /// <summary>執行外部指令，回傳 (exitCode, stdout, stderr)。</summary>
    public static (int Code, string Out, string Err) Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return (p.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }


    /// <summary>執行外部指令並讀取 binary stdout，適合用 ffmpeg pipe:1 取 PCM 音訊。</summary>
    public static (int Code, byte[] Out, string Err) RunBinary(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        using var ms = new MemoryStream();
        var errTask = p.StandardError.ReadToEndAsync();
        p.StandardOutput.BaseStream.CopyTo(ms);
        p.WaitForExit();
        return (p.ExitCode, ms.ToArray(), errTask.GetAwaiter().GetResult());
    }

    public static bool Available()
        => TryRun("ffmpeg") && TryRun("ffprobe");

    private static bool TryRun(string exe)
    {
        try { return Run(exe, "-version").Code == 0; }
        catch { return false; }
    }

    public static double ProbeDuration(string path)
    {
        var (code, so, se) = Run("ffprobe", "-v", "error",
            "-show_entries", "format=duration",
            "-of", "default=noprint_wrappers=1:nokey=1", path);
        if (code != 0) throw new InvalidOperationException($"ffprobe 失敗: {path}\n{se}");
        return double.Parse(so.Trim(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static VideoProps ProbeVideo(string path)
    {
        var (code, so, se) = Run("ffprobe", "-v", "error", "-select_streams", "v:0",
            "-show_entries", "stream=width,height,r_frame_rate", "-of", "json", path);
        if (code != 0) throw new InvalidOperationException($"ffprobe 失敗: {path}\n{se}");
        using var doc = JsonDocument.Parse(so);
        var s = doc.RootElement.GetProperty("streams")[0];
        var rate = s.GetProperty("r_frame_rate").GetString()!.Split('/');
        double den = double.Parse(rate[1], System.Globalization.CultureInfo.InvariantCulture);
        double fps = den == 0 ? 0
            : double.Parse(rate[0], System.Globalization.CultureInfo.InvariantCulture) / den;
        return new VideoProps(
            s.GetProperty("width").GetInt32(),
            s.GetProperty("height").GetInt32(),
            Math.Round(fps, 3));
    }
}
