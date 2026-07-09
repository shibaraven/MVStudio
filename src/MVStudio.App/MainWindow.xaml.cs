using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using MVStudio.Core;
using IOPath = System.IO.Path;

namespace MVStudio.App;

public partial class MainWindow : Window
{
    private ProjectData? _project;
    private readonly ObservableCollection<ClipRow> _rows = new();
    private readonly ObservableCollection<MediaClipRow> _mediaRows = new();
    private readonly ObservableCollection<SubtitleRow> _subtitleRows = new();
    private Point? _mediaDragStartPoint;

    // V0.7 visual timeline clip-handle editor
    private const double TimelineMinClipSec = 0.1;
    private double _timelinePixelsPerSec = 22.0;
    private MediaClipRow? _timelineDragRow;
    private FrameworkElement? _timelineDragElement;
    private string _timelineDragMode = ""; // move / left / right
    private Point _timelineDragOrigin;
    private double _timelineOriginalStart;
    private double _timelineOriginalDuration;

    // Source trim editor for the selected original video.
    private const double SourceTrimMinSec = 0.1;
    private readonly Dictionary<string, double> _sourceDurationCache = new(StringComparer.OrdinalIgnoreCase);
    private MediaClipRow? _sourceTrimDragRow;
    private string _sourceTrimDragMode = ""; // in / out
    private double _sourceTrimDurationSec;

    public MainWindow()
    {
        InitializeComponent();
        GridTimeline.ItemsSource = _rows;
        GridMediaTimeline.ItemsSource = _mediaRows;
        GridSubtitles.ItemsSource = _subtitleRows;
        LoadStyles();
        if (!Ffmpeg.Available())
            MessageBox.Show("找不到 FFmpeg / FFprobe！\n請先安裝: winget install ffmpeg",
                "環境檢查", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void LoadStyles()
    {
        var templates = TemplateLibrary.Load();
        foreach (var (key, t) in templates)
            CmbStyle.Items.Add($"{key}  ({t.Label})");
        if (CmbStyle.Items.Count > 0) CmbStyle.SelectedIndex = 0;
        else CmbStyle.Items.Add("korean_drama_rain");
    }

    private string SelectedStyle()
        => (CmbStyle.SelectedItem?.ToString() ?? "korean_drama_rain").Split(' ')[0];

    // ---------------- ① 專案設定 ----------------

    private void BrowseAudio_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "音訊檔|*.mp3;*.wav;*.m4a;*.aac;*.flac;*.ogg|所有檔案|*.*"
        };
        if (dlg.ShowDialog() == true) TxtAudio.Text = dlg.FileName;
    }

    private void CreateProject_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(TxtTitle.Text))
            { MessageBox.Show("請輸入歌曲名稱"); return; }
            if (string.IsNullOrWhiteSpace(TxtAudio.Text) || !File.Exists(TxtAudio.Text))
            { MessageBox.Show("請選擇有效的音訊檔"); return; }

            var root = new OpenFolderDialog { Title = "選擇專案存放的根資料夾 (例 D:\\PG\\A MP4)" };
            if (root.ShowDialog() != true) return;

            double clipSec = double.TryParse(TxtClipSec.Text, out var cs) ? cs : 10;
            _project = ProjectStore.Create(root.FolderName, TxtTitle.Text.Trim(),
                SelectedStyle(), clipSec, TxtAudio.Text, null);

            if (!string.IsNullOrWhiteSpace(TxtLyrics.Text))
                ProjectStore.SaveLyrics(_project, TxtLyrics.Text);

            _rows.Clear();
            _mediaRows.Clear();
            _subtitleRows.Clear();
            TxtComposerLog.Clear();
            LblSetupInfo.Text =
                $"專案建立完成: {_project.RootPath}\n" +
                $"歌曲 {_project.DurationSec:0.0}s -> Prompt 分段 {_project.ClipCount} 支 " +
                $"(最後一支 {_project.LastClipSec:0.0}s)。\n" +
                "若要直接做 MV 剪輯，請到「⑥ MV剪輯時間軸」加入影片或照片素材。";
            RefreshHeader();
            RefreshComposerInfo();
            LoadWaveformImage();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "建立失敗"); }
    }

    private void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new OpenFolderDialog { Title = "選擇 Project_xxx 資料夾" };
            if (dlg.ShowDialog() != true) return;
            _project = ProjectStore.Load(dlg.FolderName);
            TxtTitle.Text = _project.Title;
            TxtLyrics.Text = string.Join(Environment.NewLine, ProjectStore.LoadLyrics(_project));

            _rows.Clear();
            foreach (var r in TimelineEngine.LoadCsv(_project) ?? new()) _rows.Add(r);
            LoadMediaTimeline();
            LoadSubtitleTimeline();
            LblSetupInfo.Text = $"已載入專案: {_project.RootPath}";
            RefreshHeader();
            LoadWaveformImage();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "載入失敗"); }
    }

    // ---------------- ② 分鏡時間軸 ----------------

    private void BuildTimeline_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        if (!string.IsNullOrWhiteSpace(TxtLyrics.Text))
            ProjectStore.SaveLyrics(_project!, TxtLyrics.Text);

        var rows = TimelineEngine.Build(_project!, ProjectStore.LoadLyrics(_project!));
        TimelineEngine.SaveCsv(_project!, rows);
        _rows.Clear();
        foreach (var r in rows) _rows.Add(r);
        LblTimelineInfo.Text = $"已產生 {rows.Count} 段（風格: {_project!.Style}），" +
            "場景可直接在表格中修改後按「儲存編輯」。";
        RefreshHeader();
    }

    private void SaveTimeline_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject() || _rows.Count == 0) return;
        TimelineEngine.SaveCsv(_project!, _rows.ToList());
        LblTimelineInfo.Text = "timeline.csv 已儲存。";
    }

    private void ExportPrompts_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject() || _rows.Count == 0)
        { MessageBox.Show("請先產生時間軸"); return; }
        TimelineEngine.SaveCsv(_project!, _rows.ToList());
        PromptGenerator.Export(_project!, _rows.ToList());
        LblTimelineInfo.Text = "已匯出 keyframe_prompts.txt / video_prompts.txt -> 00_project/";
    }

    // ---------------- ③ 素材檢查 ----------------

    private void CheckAssets_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        try
        {
            var rep = AssetChecker.Check(_project!);
            TxtCheckReport.Text = rep.Text;
            foreach (var r in _rows)
            {
                r.KeyframeStatus = rep.MissingKeyframes.Contains(r.ClipNo) ? "✗" : "✓";
                r.VideoStatus = rep.MissingVideos.Contains(r.ClipNo) ? "✗" : "✓";
            }
            GridTimeline.Items.Refresh();
            RefreshHeader(rep);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "檢查失敗"); }
    }

    private void OpenKeyframes_Click(object s, RoutedEventArgs e) => OpenFolder("04_keyframes");
    private void OpenClips_Click(object s, RoutedEventArgs e) => OpenFolder("05_video_clips");
    private void OpenOutput_Click(object s, RoutedEventArgs e) => OpenFolder("06_output");

    private void OpenFolder(string sub)
    {
        if (!RequireProject()) return;
        string path = IOPath.Combine(_project!.RootPath, sub);
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
    }

    // ---------------- ④ 原分段合成輸出 ----------------

    private async void Render_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        BtnRender.IsEnabled = false;
        TxtRenderLog.Clear();
        void Log(string msg) => Dispatcher.Invoke(() =>
        {
            TxtRenderLog.AppendText(msg + Environment.NewLine);
            TxtRenderLog.ScrollToEnd();
        });
        try
        {
            string final = await Task.Run(() => RenderEngine.Render(_project!, Log));
            Log($"輸出完成: {final}");
            MessageBox.Show($"合成完成！\n{final}", "AI MV Studio",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { Log("[錯誤] " + ex.Message); }
        finally { BtnRender.IsEnabled = true; }
    }

    // ---------------- ⑤ Keyframe Board ----------------

    public class BoardCard
    {
        public int ClipNo { get; set; }
        public string Header { get; set; } = "";
        public string SceneZh { get; set; } = "";
        public string? Thumb { get; set; }
        public string CardColor { get; set; } = "#C62828";
        public string StatusText { get; set; } = "";
    }

    private void RefreshBoard_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject() || _rows.Count == 0)
        { MessageBox.Show("請先在「② 分鏡時間軸」產生時間軸"); return; }
        var rep = AssetChecker.Check(_project!, probeDetails: false);
        var cards = new List<BoardCard>();
        foreach (var r in _rows)
        {
            bool hasKf = !rep.MissingKeyframes.Contains(r.ClipNo);
            bool hasVc = !rep.MissingVideos.Contains(r.ClipNo);
            cards.Add(new BoardCard
            {
                ClipNo = r.ClipNo,
                Header = $"#{r.ClipNo:00}  {r.Timecode}",
                SceneZh = r.SceneZh,
                Thumb = hasKf ? AssetTools.FindKeyframeImage(_project!, r.ClipNo) : null,
                CardColor = !hasKf ? "#C62828" : !hasVc ? "#F9A825" : "#2E7D32",
                StatusText = !hasKf ? "缺 Keyframe" : !hasVc ? "有圖，缺影片" : "完成 ✓",
            });
        }
        Board.ItemsSource = cards;
        RefreshHeader(rep);
    }

    private ClipRow? RowOf(object sender)
    {
        int no = (int)((FrameworkElement)sender).Tag;
        return _rows.FirstOrDefault(r => r.ClipNo == no);
    }

    private void CopyKeyframePrompt_Click(object sender, RoutedEventArgs e)
    {
        var r = RowOf(sender); if (r is null || _project is null) return;
        var (k, _) = PromptGenerator.Build(_project, new List<ClipRow> { r });
        Clipboard.SetText(k.Trim());
    }

    private void CopyVideoPrompt_Click(object sender, RoutedEventArgs e)
    {
        var r = RowOf(sender); if (r is null || _project is null) return;
        var (_, v) = PromptGenerator.Build(_project, new List<ClipRow> { r });
        Clipboard.SetText(v.Trim());
    }

    // ---------------- V0.3：批量命名 / 平台匯出 ----------------

    private void BatchRename_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        int n = _project!.ClipCount;
        var log = new List<string> { "04_keyframes:" };
        log.AddRange(AssetTools.BatchRename(
            IOPath.Combine(_project.RootPath, "04_keyframes"),
            new[] { ".png", ".jpg", ".jpeg" }, n));
        log.Add("05_video_clips:");
        log.AddRange(AssetTools.BatchRename(
            IOPath.Combine(_project.RootPath, "05_video_clips"),
            new[] { ".mp4", ".mov", ".avi", ".mkv", ".webm" }, n));
        TxtCheckReport.Text = string.Join(Environment.NewLine, log);
    }

    private void ExportRunway_Click(object sender, RoutedEventArgs e) => ExportPlatform(Platform.Runway);
    private void ExportKling_Click(object sender, RoutedEventArgs e) => ExportPlatform(Platform.Kling);

    private void ExportPlatform(Platform platform)
    {
        if (!RequireProject() || _rows.Count == 0)
        { MessageBox.Show("請先產生時間軸"); return; }
        string path = PlatformExport.Export(_project!, _rows.ToList(), platform);
        LblTimelineInfo.Text = $"已匯出: {IOPath.GetFileName(path)}";
    }

    // ---------------- ⑥ MV 剪輯時間軸 ----------------

    private void AddMedia_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "影片/照片|*.mp4;*.mov;*.avi;*.mkv;*.webm;*.png;*.jpg;*.jpeg;*.bmp;*.webp|影片|*.mp4;*.mov;*.avi;*.mkv;*.webm|照片|*.png;*.jpg;*.jpeg;*.bmp;*.webp|所有檔案|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            CommitMediaGridEdits();
            var rows = MediaTimelineStore.ImportFiles(_project!, _mediaRows.ToList(), dlg.FileNames);
            SetMediaRows(rows);
            TxtComposerLog.Text = $"已加入 {dlg.FileNames.Length} 個素材，已複製到 07_media_sources。";
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "加入素材失敗"); }
    }

    private void RemoveMedia_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        var selected = GridMediaTimeline.SelectedItems.Cast<MediaClipRow>().ToList();
        if (selected.Count == 0) return;
        var rows = _mediaRows.Except(selected).ToList();
        MediaTimelineStore.ArrangeSequential(rows);
        MediaTimelineStore.SaveCsv(_project!, rows);
        SetMediaRows(rows);
        TxtComposerLog.Text = $"已移除 {selected.Count} 個時間軸項目。原始複製檔仍保留在 07_media_sources，可手動清理。";
    }

    private void MoveMediaUp_Click(object sender, RoutedEventArgs e) => MoveSelectedMedia(-1);
    private void MoveMediaDown_Click(object sender, RoutedEventArgs e) => MoveSelectedMedia(1);

    private void MoveSelectedMedia(int delta)
    {
        if (!RequireProject()) return;
        if (GridMediaTimeline.SelectedItem is not MediaClipRow row) return;
        var rows = _mediaRows.ToList();
        int idx = rows.IndexOf(row);
        int ni = idx + delta;
        if (idx < 0 || ni < 0 || ni >= rows.Count) return;
        (rows[idx], rows[ni]) = (rows[ni], rows[idx]);
        MediaTimelineStore.ArrangeSequential(rows);
        MediaTimelineStore.SaveCsv(_project!, rows);
        SetMediaRows(rows);
        GridMediaTimeline.SelectedItem = rows[ni];
    }

    private void ArrangeMedia_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        CommitMediaGridEdits();
        var rows = _mediaRows.ToList();
        MediaTimelineStore.ArrangeSequential(rows);
        MediaTimelineStore.SaveCsv(_project!, rows);
        SetMediaRows(rows);
        TxtComposerLog.Text = "已依目前每段長度重新排列為連續時間軸。";
    }

    private void FitMediaToAudio_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        CommitMediaGridEdits();
        var rows = _mediaRows.ToList();
        if (rows.Count == 0) return;
        MediaTimelineStore.FitEvenlyToAudio(_project!, rows);
        MediaTimelineStore.SaveCsv(_project!, rows);
        SetMediaRows(rows);
        TxtComposerLog.Text = $"已平均鋪滿歌曲長度 {_project!.DurationSec:0.0}s。";
    }

    private void GenerateWaveform_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        try
        {
            string path = AudioAnalysisEngine.GenerateWaveform(_project!);
            SetWaveformImage(path);
            TxtComposerLog.Text = $"波形圖已產生: {path}";
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "波形產生失敗"); }
    }

    private async void BeatSync_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        if (_mediaRows.Count == 0)
        { MessageBox.Show("請先加入影片或照片素材，再執行 Beat Sync 自動切點"); return; }

        CommitMediaGridEdits();
        var rows = _mediaRows.ToList();
        TxtComposerLog.Clear();
        void Log(string msg) => Dispatcher.Invoke(() =>
        {
            TxtComposerLog.AppendText(msg + Environment.NewLine);
            TxtComposerLog.ScrollToEnd();
        });

        try
        {
            await Task.Run(() => AudioAnalysisEngine.ApplyBeatSync(_project!, rows, Log));
            MediaTimelineStore.SaveCsv(_project!, rows);
            SetMediaRows(rows);
            Log("時間軸已依歌曲能量峰值重新切分。可再微調開始秒/長度秒後輸出。");
        }
        catch (Exception ex) { Log("[錯誤] " + ex.Message); }
    }

    private void ApplyDefaultFade_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        CommitMediaGridEdits();
        var rows = _mediaRows.ToList();
        foreach (var r in rows)
        {
            double fade = Math.Min(0.4, r.Duration / 2);
            r.FadeIn = Math.Round(fade, 3);
            r.FadeOut = Math.Round(fade, 3);
        }
        MediaTimelineStore.SaveCsv(_project!, rows);
        SetMediaRows(rows);
        TxtComposerLog.Text = "已套用每段 0.4 秒淡入淡出。輸出時會寫入畫面 fade。";
    }

    private void ClearFade_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        CommitMediaGridEdits();
        var rows = _mediaRows.ToList();
        foreach (var r in rows) { r.FadeIn = 0; r.FadeOut = 0; }
        MediaTimelineStore.SaveCsv(_project!, rows);
        SetMediaRows(rows);
        TxtComposerLog.Text = "已清除所有淡入淡出。";
    }

    private void OpenMediaSources_Click(object sender, RoutedEventArgs e) => OpenFolder("07_media_sources");

    private void SaveMediaTimeline_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        CommitMediaGridEdits();
        var rows = _mediaRows.ToList();
        MediaTimelineStore.NormalizeNumbers(rows);
        MediaTimelineStore.SaveCsv(_project!, rows);
        SetMediaRows(rows);
        TxtComposerLog.Text = "media_timeline.csv 已儲存。";
    }

    private async void RenderComposer_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        if (_mediaRows.Count == 0)
        { MessageBox.Show("請先加入影片或照片素材"); return; }

        CommitMediaGridEdits();
        var rows = _mediaRows.ToList();
        MediaTimelineStore.SaveCsv(_project!, rows);
        SetMediaRows(rows);

        BtnRenderComposer.IsEnabled = false;
        TxtComposerLog.Clear();
        void Log(string msg) => Dispatcher.Invoke(() =>
        {
            TxtComposerLog.AppendText(msg + Environment.NewLine);
            TxtComposerLog.ScrollToEnd();
        });

        try
        {
            var subtitles = _subtitleRows.ToList();
            bool burnSubtitles = ChkBurnSubtitles.IsChecked == true;
            string final = await Task.Run(() => ComposerRenderEngine.Render(_project!, rows, Log, subtitles, burnSubtitles));
            Log($"輸出完成: {final}");
            MessageBox.Show($"剪輯合成完成！\n{final}", "AI MV Studio Composer",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { Log("[錯誤] " + ex.Message); }
        finally { BtnRenderComposer.IsEnabled = true; }
    }


    private void ApplyXFade_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        CommitMediaGridEdits();
        var rows = _mediaRows.ToList();
        if (rows.Count < 2)
        { MessageBox.Show("至少需要兩個素材才能套用 XFade 交叉轉場。", "AI MV Studio"); return; }

        var selected = GridMediaTimeline.SelectedItems.Cast<MediaClipRow>().ToHashSet();
        bool useSelected = selected.Count > 0;
        int changed = 0;
        for (int i = 0; i < rows.Count - 1; i++)
        {
            if (useSelected && !selected.Contains(rows[i])) continue;
            double xf = Math.Min(0.5, Math.Min(rows[i].Duration, rows[i + 1].Duration) / 2.0);
            rows[i].TransitionMode = "xfade";
            rows[i].TransitionSec = Math.Round(Math.Max(0.05, xf), 3);
            changed++;
        }
        rows[^1].TransitionMode = "none";
        rows[^1].TransitionSec = 0;
        MediaTimelineStore.SaveCsv(_project!, rows);
        SetMediaRows(rows);
        TxtComposerLog.Text = useSelected
            ? $"已對選取素材中的 {changed} 個銜接套用 XFade 0.5s。最後一段不會有轉場。"
            : $"已對整條時間軸 {changed} 個銜接套用 XFade 0.5s。最後一段不會有轉場。";
    }

    private void ClearTransition_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        CommitMediaGridEdits();
        var rows = _mediaRows.ToList();
        var selected = GridMediaTimeline.SelectedItems.Cast<MediaClipRow>().ToHashSet();
        bool useSelected = selected.Count > 0;
        int changed = 0;
        foreach (var r in rows)
        {
            if (useSelected && !selected.Contains(r)) continue;
            r.TransitionMode = "none";
            r.TransitionSec = 0;
            changed++;
        }
        MediaTimelineStore.SaveCsv(_project!, rows);
        SetMediaRows(rows);
        TxtComposerLog.Text = useSelected ? $"已清除選取素材 {changed} 個轉場。" : "已清除全部轉場。";
    }

    private async void RenderSelectedPreview_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        CommitMediaGridEdits();
        var selected = GridMediaTimeline.SelectedItems.Cast<MediaClipRow>()
            .OrderBy(r => r.Start).ThenBy(r => r.MediaNo).ToList();
        if (selected.Count == 0 && GridMediaTimeline.SelectedItem is MediaClipRow row)
            selected.Add(row);
        if (selected.Count == 0)
        { MessageBox.Show("請先在左側時間軸表格選取一個或多個素材。", "AI MV Studio"); return; }

        TxtComposerLog.Clear();
        void Log(string msg) => Dispatcher.Invoke(() =>
        {
            TxtComposerLog.AppendText(msg + Environment.NewLine);
            TxtComposerLog.ScrollToEnd();
        });

        try
        {
            var subtitles = _subtitleRows.ToList();
            bool burnSubtitles = ChkBurnSubtitles.IsChecked == true;
            string preview = await Task.Run(() => ComposerRenderEngine.RenderPreviewSelection(_project!, selected, Log, subtitles, burnSubtitles));
            Log($"選取片段預覽完成: {preview}");
            MessageBox.Show($"選取片段預覽完成！\n{preview}", "AI MV Studio Composer",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { Log("[錯誤] " + ex.Message); }
    }

    private void NudgeSelectedEarlier_Click(object sender, RoutedEventArgs e) => NudgeSelectedStart(-0.5);
    private void NudgeSelectedLater_Click(object sender, RoutedEventArgs e) => NudgeSelectedStart(0.5);

    private void NudgeSelectedStart(double delta)
    {
        if (!RequireProject()) return;
        CommitMediaGridEdits();
        var selected = GridMediaTimeline.SelectedItems.Cast<MediaClipRow>().ToList();
        if (selected.Count == 0 && GridMediaTimeline.SelectedItem is MediaClipRow row)
            selected.Add(row);
        if (selected.Count == 0) return;
        foreach (var r in selected)
            r.Start = Math.Round(Math.Max(0, r.Start + delta), 3);
        var rows = _mediaRows.OrderBy(r => r.Start).ThenBy(r => r.MediaNo).ToList();
        MediaTimelineStore.NormalizeNumbers(rows);
        MediaTimelineStore.SaveCsv(_project!, rows);
        SetMediaRows(rows);
        TxtComposerLog.Text = $"已將選取素材開始時間調整 {delta:+0.0;-0.0}s。若要完全連續，請按「依目前長度重排」。";
    }

    private void TimelineZoomOut_Click(object sender, RoutedEventArgs e)
    {
        _timelinePixelsPerSec = Math.Max(6, Math.Round(_timelinePixelsPerSec / 1.25, 2));
        RebuildVisualTimeline();
    }

    private void TimelineZoomIn_Click(object sender, RoutedEventArgs e)
    {
        _timelinePixelsPerSec = Math.Min(80, Math.Round(_timelinePixelsPerSec * 1.25, 2));
        RebuildVisualTimeline();
    }

    private void TimelineFitAudio_Click(object sender, RoutedEventArgs e)
    {
        if (_project is null) return;
        double visible = Math.Max(500, TimelineScroll.ActualWidth - 24);
        double span = Math.Max(10, Math.Max(_project.DurationSec, _mediaRows.Count == 0 ? 0 : _mediaRows.Max(r => r.End)));
        _timelinePixelsPerSec = Math.Clamp(Math.Round(visible / span, 2), 6, 80);
        RebuildVisualTimeline();
    }

    private void TimelineClip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!RequireProject()) return;
        if ((sender as FrameworkElement)?.Tag is not TimelineClipDragTag tag) return;

        CommitMediaGridEdits();
        _timelineDragRow = tag.Row;
        _timelineDragElement = tag.ClipElement;
        _timelineDragMode = tag.Mode;
        _timelineDragOrigin = e.GetPosition(TimelineCanvas);
        _timelineOriginalStart = tag.Row.Start;
        _timelineOriginalDuration = tag.Row.Duration;

        GridMediaTimeline.SelectedItem = tag.Row;
        GridMediaTimeline.ScrollIntoView(tag.Row);
        Mouse.Capture(TimelineCanvas);
        e.Handled = true;
    }

    private void TimelineCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_timelineDragRow is null || _timelineDragElement is null) return;
        if (e.LeftButton != MouseButtonState.Pressed) return;

        Point current = e.GetPosition(TimelineCanvas);
        double deltaSec = (current.X - _timelineDragOrigin.X) / Math.Max(1, _timelinePixelsPerSec);
        double snap = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.1 : 0.5;

        if (_timelineDragMode == "move")
        {
            _timelineDragRow.Start = SnapSec(Math.Max(0, _timelineOriginalStart + deltaSec), snap);
        }
        else if (_timelineDragMode == "left")
        {
            double originalEnd = _timelineOriginalStart + _timelineOriginalDuration;
            double newStart = SnapSec(Math.Max(0, _timelineOriginalStart + deltaSec), snap);
            newStart = Math.Min(newStart, originalEnd - TimelineMinClipSec);
            _timelineDragRow.Start = Math.Round(newStart, 3);
            _timelineDragRow.Duration = Math.Round(Math.Max(TimelineMinClipSec, originalEnd - newStart), 3);
        }
        else if (_timelineDragMode == "right")
        {
            double newDur = SnapSec(Math.Max(TimelineMinClipSec, _timelineOriginalDuration + deltaSec), snap);
            _timelineDragRow.Duration = Math.Round(newDur, 3);
        }

        Canvas.SetLeft(_timelineDragElement, _timelineDragRow.Start * _timelinePixelsPerSec);
        _timelineDragElement.Width = Math.Max(28, _timelineDragRow.Duration * _timelinePixelsPerSec);
        GridMediaTimeline.Items.Refresh();
        UpdateTimelineEditLabel();
        e.Handled = true;
    }

    private void TimelineCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_timelineDragRow is null) return;
        CommitTimelineClipEdit(save: true);
        e.Handled = true;
    }

    private void CommitTimelineClipEdit(bool save)
    {
        if (_timelineDragElement is not null)
            Mouse.Capture(null);

        _timelineDragRow = null;
        _timelineDragElement = null;
        _timelineDragMode = "";

        var rows = _mediaRows.OrderBy(r => r.Start).ThenBy(r => r.MediaNo).ToList();
        MediaTimelineStore.NormalizeNumbers(rows);
        if (save && _project is not null)
            MediaTimelineStore.SaveCsv(_project, rows);
        SetMediaRows(rows);
        TxtComposerLog.Text = "已用 V0.7 Clip Handle 更新時間軸。拖中間=移動開始時間；拖左右把手=調整片段長度。";
    }

    private static double SnapSec(double value, double snap)
    {
        if (snap <= 0) return Math.Round(value, 3);
        return Math.Round(Math.Round(value / snap) * snap, 3);
    }

    private void GridMediaTimeline_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _mediaDragStartPoint = e.GetPosition(GridMediaTimeline);
    }

    private void GridMediaTimeline_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _mediaDragStartPoint is null) return;
        Point current = e.GetPosition(GridMediaTimeline);
        if (Math.Abs(current.X - _mediaDragStartPoint.Value.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _mediaDragStartPoint.Value.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var rowControl = FindVisualParent<DataGridRow>(e.OriginalSource as DependencyObject);
        if (rowControl?.Item is not MediaClipRow row) return;
        DragDrop.DoDragDrop(rowControl, row, DragDropEffects.Move);
    }

    private void GridMediaTimeline_Drop(object sender, DragEventArgs e)
    {
        if (!RequireProject()) return;
        if (!e.Data.GetDataPresent(typeof(MediaClipRow))) return;
        var source = e.Data.GetData(typeof(MediaClipRow)) as MediaClipRow;
        if (source is null) return;

        var targetControl = FindVisualParent<DataGridRow>(e.OriginalSource as DependencyObject);
        var target = targetControl?.Item as MediaClipRow;
        var rows = _mediaRows.ToList();
        int oldIndex = rows.IndexOf(source);
        int newIndex = target is null ? rows.Count - 1 : rows.IndexOf(target);
        if (oldIndex < 0 || newIndex < 0 || oldIndex == newIndex) return;
        rows.RemoveAt(oldIndex);
        if (oldIndex < newIndex) newIndex--;
        rows.Insert(Math.Clamp(newIndex, 0, rows.Count), source);
        MediaTimelineStore.ArrangeSequential(rows);
        MediaTimelineStore.SaveCsv(_project!, rows);
        SetMediaRows(rows);
        GridMediaTimeline.SelectedItem = source;
        TxtComposerLog.Text = "已用拖曳方式重新排序素材，並依目前長度重排為連續時間軸。";
    }

    private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child is not null)
        {
            if (child is T parent) return parent;
            child = VisualTreeHelper.GetParent(child);
        }
        return null;
    }

    private void ApplyZoomIn_Click(object sender, RoutedEventArgs e) => ApplyMotionToSelectedImages("slowZoomIn");
    private void ApplyZoomOut_Click(object sender, RoutedEventArgs e) => ApplyMotionToSelectedImages("slowZoomOut");
    private void ApplyStillMotion_Click(object sender, RoutedEventArgs e) => ApplyMotionToSelectedImages("still");

    private void ApplyMotionToSelectedImages(string mode)
    {
        if (!RequireProject()) return;
        CommitMediaGridEdits();
        var selected = GridMediaTimeline.SelectedItems.Cast<MediaClipRow>()
            .Where(r => r.MediaType == "image").ToList();
        if (selected.Count == 0)
            selected = _mediaRows.Where(r => r.MediaType == "image").ToList();
        if (selected.Count == 0)
        { MessageBox.Show("目前時間軸沒有照片素材。照片動態只會套用到圖片。", "AI MV Studio"); return; }

        foreach (var r in selected) r.MotionMode = mode;
        var rows = _mediaRows.ToList();
        MediaTimelineStore.SaveCsv(_project!, rows);
        SetMediaRows(rows);
        TxtComposerLog.Text = $"已將 {selected.Count} 張照片設定為 {mode}。輸出時會由 FFmpeg 套用 Ken Burns 式運鏡。";
    }

    private void GridMediaTimeline_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        LoadSelectedMediaPreview(GridMediaTimeline.SelectedItem as MediaClipRow);
    }

    private void LoadSelectedMediaPreview(MediaClipRow? row)
    {
        try
        {
            PreviewPlayer.Stop();
            PreviewPlayer.Source = null;
            PreviewPlayer.Visibility = Visibility.Collapsed;
            PreviewImage.Source = null;
            PreviewImage.Visibility = Visibility.Collapsed;
            SourceTrimPanel.Visibility = Visibility.Collapsed;
            SourceTrimCanvas.Children.Clear();
            _sourceTrimDurationSec = 0;

            if (row is null)
            {
                LblPreviewInfo.Text = "請選取左側素材。";
                return;
            }
            if (!File.Exists(row.SourcePath))
            {
                LblPreviewInfo.Text = "找不到素材檔：" + row.SourcePath;
                return;
            }

            if (row.MediaType == "image")
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.UriSource = new Uri(row.SourcePath);
                img.EndInit();
                img.Freeze();
                PreviewImage.Source = img;
                PreviewImage.Visibility = Visibility.Visible;
            }
            else
            {
                PreviewPlayer.Source = new Uri(row.SourcePath);
                PreviewPlayer.Visibility = Visibility.Visible;
                UpdateSourceTrimEditor(row);
            }

            UpdatePreviewInfo(row);
        }
        catch (Exception ex)
        {
            LblPreviewInfo.Text = "預覽載入失敗: " + ex.Message;
        }
    }

    private void PreviewPlay_Click(object sender, RoutedEventArgs e)
    {
        if (GridMediaTimeline.SelectedItem is not MediaClipRow row) return;
        if (row.MediaType == "image")
        {
            LblPreviewInfo.Text = $"照片預覽中：{row.FileName}。照片動態會在輸出 composer_mv.mp4 時套用。";
            return;
        }
        if (row.SourceIn > 0)
            PreviewPlayer.Position = TimeSpan.FromSeconds(row.SourceIn);
        PreviewPlayer.Play();
    }

    private void PreviewPause_Click(object sender, RoutedEventArgs e) => PreviewPlayer.Pause();
    private void PreviewStop_Click(object sender, RoutedEventArgs e) => PreviewPlayer.Stop();

    private void OpenSelectedMedia_Click(object sender, RoutedEventArgs e)
    {
        if (GridMediaTimeline.SelectedItem is not MediaClipRow row || !File.Exists(row.SourcePath)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{row.SourcePath}\"") { UseShellExecute = true });
    }

    private void UpdatePreviewInfo(MediaClipRow row)
    {
        string trim = row.MediaType == "video" ? $" | 原片 {row.SourceTrimLabel}" : "";
        LblPreviewInfo.Text = $"#{row.MediaNo:000} {row.MediaLabel} | {row.FileName} | {row.Timecode} | {row.Duration:0.###}s{trim}";
    }

    private void UpdateSourceTrimEditor(MediaClipRow row)
    {
        if (row.MediaType != "video")
        {
            SourceTrimPanel.Visibility = Visibility.Collapsed;
            return;
        }

        try
        {
            _sourceTrimDurationSec = GetSourceDuration(row);
            if (_sourceTrimDurationSec <= SourceTrimMinSec)
            {
                SourceTrimPanel.Visibility = Visibility.Collapsed;
                return;
            }

            ClampSourceTrimToDuration(row, _sourceTrimDurationSec);
            SourceTrimPanel.Visibility = Visibility.Visible;
            UpdateSourceTrimInfo(row);
            DrawSourceTrimBar(row);
        }
        catch (Exception ex)
        {
            SourceTrimPanel.Visibility = Visibility.Visible;
            SourceTrimCanvas.Children.Clear();
            LblSourceTrimInfo.Text = "原片裁切載入失敗: " + ex.Message;
        }
    }

    private double GetSourceDuration(MediaClipRow row)
    {
        if (_sourceDurationCache.TryGetValue(row.SourcePath, out var d)) return d;
        d = Ffmpeg.ProbeDuration(row.SourcePath);
        _sourceDurationCache[row.SourcePath] = d;
        return d;
    }

    private static void ClampSourceTrimToDuration(MediaClipRow row, double duration)
    {
        if (duration <= SourceTrimMinSec) return;
        row.SourceIn = Math.Round(Math.Clamp(row.SourceIn, 0, Math.Max(0, duration - SourceTrimMinSec)), 3);
        double outSec = EffectiveSourceOut(row, duration);
        outSec = Math.Round(Math.Clamp(outSec, row.SourceIn + SourceTrimMinSec, duration), 3);
        row.SourceOut = Math.Abs(outSec - duration) < 0.05 ? 0 : outSec;
    }

    private static double EffectiveSourceOut(MediaClipRow row, double duration)
        => row.SourceOut > row.SourceIn + 0.001 ? row.SourceOut : duration;

    private void UpdateSourceTrimInfo(MediaClipRow row)
    {
        double outSec = EffectiveSourceOut(row, _sourceTrimDurationSec);
        double trimLen = Math.Max(0, outSec - row.SourceIn);
        LblSourceTrimInfo.Text =
            $"原片裁切：{TimelineEngine.FmtTs(row.SourceIn)} - {TimelineEngine.FmtTs(outSec)} / 原片 {TimelineEngine.FmtTs(_sourceTrimDurationSec)} / 裁切 {trimLen:0.###}s";
    }

    private void DrawSourceTrimBar(MediaClipRow? row)
    {
        SourceTrimCanvas.Children.Clear();
        if (row is null || row.MediaType != "video" || _sourceTrimDurationSec <= SourceTrimMinSec)
            return;

        double actualWidth = SourceTrimCanvas.ActualWidth;
        if (actualWidth < 40)
        {
            Dispatcher.BeginInvoke(new Action(() => DrawSourceTrimBar(row)));
            return;
        }

        double pad = 12;
        double barY = 13;
        double barH = 8;
        double barW = Math.Max(10, actualWidth - pad * 2);
        double outSec = EffectiveSourceOut(row, _sourceTrimDurationSec);
        double xIn = SourceTrimX(row.SourceIn, pad, barW);
        double xOut = SourceTrimX(outSec, pad, barW);

        SourceTrimCanvas.Children.Add(new Rectangle
        {
            Width = barW,
            Height = barH,
            Fill = new SolidColorBrush(Color.FromRgb(222, 230, 240)),
            RadiusX = 4,
            RadiusY = 4
        });
        Canvas.SetLeft(SourceTrimCanvas.Children[^1], pad);
        Canvas.SetTop(SourceTrimCanvas.Children[^1], barY);

        SourceTrimCanvas.Children.Add(new Rectangle
        {
            Width = Math.Max(2, xOut - xIn),
            Height = barH,
            Fill = new SolidColorBrush(Color.FromRgb(53, 126, 199)),
            RadiusX = 4,
            RadiusY = 4
        });
        Canvas.SetLeft(SourceTrimCanvas.Children[^1], xIn);
        Canvas.SetTop(SourceTrimCanvas.Children[^1], barY);

        AddSourceTrimHandle("in", xIn, Brushes.SteelBlue);
        AddSourceTrimHandle("out", xOut, Brushes.DarkOrange);
    }

    private double SourceTrimX(double sec, double pad, double barW)
        => pad + Math.Clamp(sec, 0, _sourceTrimDurationSec) / Math.Max(SourceTrimMinSec, _sourceTrimDurationSec) * barW;

    private void AddSourceTrimHandle(string mode, double x, Brush brush)
    {
        var handle = new Border
        {
            Width = 10,
            Height = 28,
            Background = brush,
            BorderBrush = Brushes.White,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Cursor = Cursors.SizeWE,
            Tag = mode,
            ToolTip = mode == "in" ? "拖曳原片起點" : "拖曳原片終點"
        };
        handle.MouseLeftButtonDown += SourceTrimHandle_MouseLeftButtonDown;
        Canvas.SetLeft(handle, x - 5);
        Canvas.SetTop(handle, 3);
        SourceTrimCanvas.Children.Add(handle);
    }

    private double SourceTrimSecFromPoint(Point p)
    {
        double pad = 12;
        double barW = Math.Max(10, SourceTrimCanvas.ActualWidth - pad * 2);
        double ratio = Math.Clamp((p.X - pad) / barW, 0, 1);
        return ratio * _sourceTrimDurationSec;
    }

    private void SourceTrimHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (GridMediaTimeline.SelectedItem is not MediaClipRow row || row.MediaType != "video") return;
        if ((sender as FrameworkElement)?.Tag is not string mode) return;
        CommitMediaGridEdits();
        _sourceTrimDragRow = row;
        _sourceTrimDragMode = mode;
        Mouse.Capture(SourceTrimCanvas);
        e.Handled = true;
    }

    private void SourceTrimCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_sourceTrimDragRow is null || e.LeftButton != MouseButtonState.Pressed) return;
        if (_sourceTrimDurationSec <= SourceTrimMinSec) return;

        double snap = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.1 : 0.5;
        double sec = SnapSec(SourceTrimSecFromPoint(e.GetPosition(SourceTrimCanvas)), snap);
        double outSec = EffectiveSourceOut(_sourceTrimDragRow, _sourceTrimDurationSec);

        if (_sourceTrimDragMode == "in")
        {
            _sourceTrimDragRow.SourceIn = Math.Round(Math.Clamp(sec, 0, outSec - SourceTrimMinSec), 3);
        }
        else if (_sourceTrimDragMode == "out")
        {
            sec = Math.Round(Math.Clamp(sec, _sourceTrimDragRow.SourceIn + SourceTrimMinSec, _sourceTrimDurationSec), 3);
            _sourceTrimDragRow.SourceOut = Math.Abs(sec - _sourceTrimDurationSec) < 0.05 ? 0 : sec;
        }

        ClampSourceTrimToDuration(_sourceTrimDragRow, _sourceTrimDurationSec);
        UpdateSourceTrimInfo(_sourceTrimDragRow);
        DrawSourceTrimBar(_sourceTrimDragRow);
        GridMediaTimeline.Items.Refresh();
        e.Handled = true;
    }

    private void SourceTrimCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_sourceTrimDragRow is null) return;
        CommitSourceTrimEdit(save: true);
        e.Handled = true;
    }

    private void SourceTrimCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        DrawSourceTrimBar(GridMediaTimeline.SelectedItem as MediaClipRow);
    }

    private void CommitSourceTrimEdit(bool save)
    {
        if (_sourceTrimDragRow is null) return;
        Mouse.Capture(null);

        var row = _sourceTrimDragRow;
        _sourceTrimDragRow = null;
        _sourceTrimDragMode = "";

        if (_sourceTrimDurationSec > SourceTrimMinSec)
            ClampSourceTrimToDuration(row, _sourceTrimDurationSec);

        if (save && _project is not null)
            MediaTimelineStore.SaveCsv(_project, _mediaRows.ToList());

        GridMediaTimeline.Items.Refresh();
        RebuildVisualTimeline();
        UpdateSourceTrimInfo(row);
        DrawSourceTrimBar(row);
        string outLabel = row.SourceOut > row.SourceIn ? $"{row.SourceOut:0.###}s" : "取到尾";
        TxtComposerLog.Text = $"已更新原片裁切：#{row.MediaNo:000} 起點 {row.SourceIn:0.###}s / 終點 {outLabel}。";
    }

    private MediaClipRow? SelectedSourceTrimVideo()
    {
        if (GridMediaTimeline.SelectedItem is not MediaClipRow row || row.MediaType != "video")
            return null;
        if (!File.Exists(row.SourcePath))
            return null;

        CommitMediaGridEdits();
        _sourceTrimDurationSec = GetSourceDuration(row);
        ClampSourceTrimToDuration(row, _sourceTrimDurationSec);
        return row;
    }

    private double CurrentPreviewSourceSecond()
    {
        double sec = PreviewPlayer.Position.TotalSeconds;
        if (double.IsNaN(sec) || double.IsInfinity(sec)) sec = 0;
        return Math.Round(Math.Clamp(sec, 0, Math.Max(0, _sourceTrimDurationSec)), 3);
    }

    private void SaveSourceTrimQuickEdit(MediaClipRow row, string message)
    {
        if (_project is null) return;
        ClampSourceTrimToDuration(row, _sourceTrimDurationSec);
        MediaTimelineStore.SaveCsv(_project, _mediaRows.ToList());
        GridMediaTimeline.Items.Refresh();
        RebuildVisualTimeline();
        UpdateSourceTrimInfo(row);
        DrawSourceTrimBar(row);
        UpdatePreviewInfo(row);
        TxtComposerLog.Text = message;
    }

    private void SetSourceInFromPreview_Click(object sender, RoutedEventArgs e)
    {
        var row = SelectedSourceTrimVideo();
        if (row is null || _sourceTrimDurationSec <= SourceTrimMinSec) return;

        double outSec = EffectiveSourceOut(row, _sourceTrimDurationSec);
        double sec = Math.Clamp(CurrentPreviewSourceSecond(), 0, outSec - SourceTrimMinSec);
        row.SourceIn = Math.Round(sec, 3);
        SaveSourceTrimQuickEdit(row, $"已將目前播放位置設為 In：#{row.MediaNo:000} {row.SourceIn:0.###}s。");
    }

    private void SetSourceOutFromPreview_Click(object sender, RoutedEventArgs e)
    {
        var row = SelectedSourceTrimVideo();
        if (row is null || _sourceTrimDurationSec <= SourceTrimMinSec) return;

        double sec = Math.Clamp(CurrentPreviewSourceSecond(), row.SourceIn + SourceTrimMinSec, _sourceTrimDurationSec);
        row.SourceOut = Math.Abs(sec - _sourceTrimDurationSec) < 0.05 ? 0 : Math.Round(sec, 3);
        string outLabel = row.SourceOut > row.SourceIn ? $"{row.SourceOut:0.###}s" : "取到尾";
        SaveSourceTrimQuickEdit(row, $"已將目前播放位置設為 Out：#{row.MediaNo:000} {outLabel}。");
    }

    private void ClearSourceTrim_Click(object sender, RoutedEventArgs e)
    {
        var row = SelectedSourceTrimVideo();
        if (row is null) return;

        row.SourceIn = 0;
        row.SourceOut = 0;
        SaveSourceTrimQuickEdit(row, $"已清除原片裁切：#{row.MediaNo:000} 取完整原片。");
    }

    private void FitDurationToSourceTrim_Click(object sender, RoutedEventArgs e)
    {
        var row = SelectedSourceTrimVideo();
        if (row is null || _sourceTrimDurationSec <= SourceTrimMinSec) return;

        double outSec = EffectiveSourceOut(row, _sourceTrimDurationSec);
        double trimLen = Math.Max(TimelineMinClipSec, outSec - row.SourceIn);
        row.Duration = Math.Round(trimLen, 3);
        SaveSourceTrimQuickEdit(row, $"已將時間軸片段長度同步為裁切長度：#{row.MediaNo:000} {row.Duration:0.###}s。");
    }

    // ---------------- V0.4：字幕 / 歌詞軌 ----------------

    private void BuildSubtitles_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        try
        {
            CommitSubtitleGridEdits();
            List<SubtitleRow> rows;
            if (_rows.Count > 0)
            {
                rows = SubtitleStore.BuildFromClipRows(_rows.ToList());
                if (rows.Count == 0 && !string.IsNullOrWhiteSpace(TxtLyrics.Text))
                    rows = SubtitleStore.BuildEvenlyFromText(TxtLyrics.Text, _project!.DurationSec);
            }
            else
            {
                rows = SubtitleStore.BuildEvenlyFromText(TxtLyrics.Text, _project!.DurationSec);
            }

            if (rows.Count == 0)
            { MessageBox.Show("目前沒有可用歌詞。請先在專案設定貼入歌詞，或匯入 SRT/LRC/TXT。", "字幕產生"); return; }

            SubtitleStore.SaveCsv(_project!, rows);
            SetSubtitleRows(rows);
            TxtComposerLog.Text = $"已產生 {rows.Count} 條字幕。你可以在右側字幕表格微調開始/結束秒數與文字。";
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "字幕產生失敗"); }
    }

    private void ImportSubtitles_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        var dlg = new OpenFileDialog
        {
            Filter = "字幕/歌詞|*.srt;*.lrc;*.txt|SRT 字幕|*.srt|LRC 歌詞|*.lrc|文字檔|*.txt|所有檔案|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var rows = SubtitleStore.ImportSubtitleFile(dlg.FileName, _project!.DurationSec);
            if (rows.Count == 0)
            { MessageBox.Show("沒有解析出字幕內容。", "匯入字幕"); return; }
            SubtitleStore.SaveCsv(_project!, rows);
            SetSubtitleRows(rows);
            TxtComposerLog.Text = $"已匯入字幕/歌詞 {rows.Count} 條: {dlg.FileName}";
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "匯入字幕失敗"); }
    }

    private void AddSubtitle_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        CommitSubtitleGridEdits();
        var rows = _subtitleRows.ToList();
        double start = rows.Count == 0 ? 0 : rows[^1].End;
        double end = Math.Min(_project!.DurationSec, start + 3.5);
        if (end <= start) { start = Math.Max(0, _project.DurationSec - 3.5); end = _project.DurationSec; }
        rows.Add(new SubtitleRow
        {
            SubNo = rows.Count + 1,
            Start = Math.Round(start, 3),
            End = Math.Round(end, 3),
            Text = "新字幕",
            Style = "default",
            Status = "manual"
        });
        SubtitleStore.Normalize(rows, _project.DurationSec);
        SetSubtitleRows(rows);
        GridSubtitles.SelectedItem = _subtitleRows.LastOrDefault();
    }

    private void RemoveSubtitle_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        var selected = GridSubtitles.SelectedItems.Cast<SubtitleRow>().ToList();
        if (selected.Count == 0) return;
        var rows = _subtitleRows.Except(selected).ToList();
        SubtitleStore.Normalize(rows, _project!.DurationSec);
        SetSubtitleRows(rows);
        TxtComposerLog.Text = $"已移除 {selected.Count} 條字幕。按「儲存字幕」後會寫入 subtitles.csv。";
    }

    private void ClearSubtitles_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        _subtitleRows.Clear();
        RefreshSubtitleInfo();
        TxtComposerLog.Text = "已清除畫面上的字幕軌。按「儲存字幕」後會清空 subtitles.csv。";
    }

    private void SaveSubtitles_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        CommitSubtitleGridEdits();
        var rows = _subtitleRows.ToList();
        SubtitleStore.SaveCsv(_project!, rows);
        SetSubtitleRows(rows);
        TxtComposerLog.Text = "subtitles.csv 已儲存。";
    }

    private void ExportSubtitles_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        CommitSubtitleGridEdits();
        var rows = _subtitleRows.ToList();
        if (rows.Count == 0)
        { MessageBox.Show("目前沒有字幕可匯出。", "字幕匯出"); return; }
        SubtitleStore.SaveCsv(_project!, rows);
        string srt = SubtitleStore.ExportSrt(_project!, rows);
        string ass = SubtitleStore.ExportAss(_project!, rows);
        TxtComposerLog.Text = $"已輸出字幕檔：{srt}{Environment.NewLine}{ass}";
        SetSubtitleRows(rows);
    }

    private void LoadMediaTimeline()
    {
        _mediaRows.Clear();
        if (_project is null) return;
        foreach (var r in MediaTimelineStore.LoadCsv(_project) ?? new()) _mediaRows.Add(r);
        RefreshComposerInfo();
    }

    private void LoadSubtitleTimeline()
    {
        _subtitleRows.Clear();
        if (_project is null) return;
        foreach (var r in SubtitleStore.LoadCsv(_project) ?? new()) _subtitleRows.Add(r);
        RefreshSubtitleInfo();
    }

    private void SetSubtitleRows(IEnumerable<SubtitleRow> rows)
    {
        _subtitleRows.Clear();
        foreach (var r in rows) _subtitleRows.Add(r);
        GridSubtitles.Items.Refresh();
        RefreshSubtitleInfo();
    }

    private void CommitSubtitleGridEdits()
    {
        GridSubtitles.CommitEdit(DataGridEditingUnit.Cell, true);
        GridSubtitles.CommitEdit(DataGridEditingUnit.Row, true);
    }

    private void RefreshSubtitleInfo()
    {
        if (_project is null)
        {
            LblSubtitleInfo.Text = "";
            return;
        }
        double last = _subtitleRows.Count == 0 ? 0 : _subtitleRows.Max(r => r.End);
        LblSubtitleInfo.Text = $"字幕 {_subtitleRows.Count} 條 / 最後 {last:0.0}s / 歌曲 {_project.DurationSec:0.0}s";
    }

    private void RebuildVisualTimeline()
    {
        TimelineCanvas.Children.Clear();

        double songDur = _project?.DurationSec ?? 0;
        double maxEnd = Math.Max(songDur, _mediaRows.Count == 0 ? 0 : _mediaRows.Max(r => r.End));
        maxEnd = Math.Max(10, maxEnd);
        double canvasWidth = Math.Max(620, maxEnd * _timelinePixelsPerSec + 90);
        TimelineCanvas.Width = canvasWidth;
        TimelineCanvas.Height = 96;

        DrawTimelineRuler(maxEnd);

        foreach (var row in _mediaRows.OrderBy(r => r.Start).ThenBy(r => r.MediaNo))
            AddTimelineClip(row);

        UpdateTimelineEditLabel();
    }

    private void DrawTimelineRuler(double maxEnd)
    {
        double tickSec = _timelinePixelsPerSec >= 32 ? 1 : (_timelinePixelsPerSec >= 14 ? 5 : 10);
        double labelSec = _timelinePixelsPerSec >= 32 ? 5 : 10;
        for (double t = 0; t <= maxEnd + 0.001; t += tickSec)
        {
            double x = t * _timelinePixelsPerSec;
            bool major = Math.Abs(t % labelSec) < 0.001;
            var line = new Line
            {
                X1 = x,
                X2 = x,
                Y1 = major ? 0 : 10,
                Y2 = 96,
                Stroke = major ? Brushes.LightSteelBlue : Brushes.Gainsboro,
                StrokeThickness = major ? 1.0 : 0.6
            };
            TimelineCanvas.Children.Add(line);

            if (major)
            {
                var text = new TextBlock
                {
                    Text = TimelineEngine.FmtTs(t),
                    FontSize = 10,
                    Foreground = Brushes.DimGray
                };
                Canvas.SetLeft(text, x + 3);
                Canvas.SetTop(text, 0);
                TimelineCanvas.Children.Add(text);
            }
        }

        if (_project is not null)
        {
            double audioX = _project.DurationSec * _timelinePixelsPerSec;
            var endLine = new Line
            {
                X1 = audioX,
                X2 = audioX,
                Y1 = 0,
                Y2 = 96,
                Stroke = Brushes.IndianRed,
                StrokeThickness = 2
            };
            TimelineCanvas.Children.Add(endLine);
            var endText = new TextBlock
            {
                Text = "歌曲結束",
                FontSize = 10,
                Foreground = Brushes.IndianRed,
                FontWeight = FontWeights.Bold
            };
            Canvas.SetLeft(endText, audioX + 4);
            Canvas.SetTop(endText, 76);
            TimelineCanvas.Children.Add(endText);
        }
    }

    private void AddTimelineClip(MediaClipRow row)
    {
        double x = row.Start * _timelinePixelsPerSec;
        double width = Math.Max(28, row.Duration * _timelinePixelsPerSec);
        bool selected = ReferenceEquals(GridMediaTimeline.SelectedItem, row);
        Brush fill = row.MediaType == "image" ? new SolidColorBrush(Color.FromRgb(255, 248, 225)) : new SolidColorBrush(Color.FromRgb(232, 243, 255));
        Brush border = selected ? Brushes.DarkOrange : Brushes.SteelBlue;
        string sourceTip = row.MediaType == "video" ? $"\n原片: {row.SourceTrimLabel}" : "";

        var clip = new Border
        {
            Width = width,
            Height = 60,
            Background = fill,
            BorderBrush = border,
            BorderThickness = selected ? new Thickness(2) : new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(0),
            ToolTip = $"#{row.MediaNo:000} {row.FileName}\n{row.Timecode}\n長度 {row.Duration:0.###}s{sourceTip}\n拖中間移動，拖左右把手調整長度"
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });

        var leftHandle = new Border
        {
            Background = Brushes.SlateGray,
            Cursor = Cursors.SizeWE,
            ToolTip = "拖曳左把手：調整開始時間並縮放長度"
        };
        leftHandle.Tag = new TimelineClipDragTag(row, "left", clip);
        leftHandle.MouseLeftButtonDown += TimelineClip_MouseLeftButtonDown;
        Grid.SetColumn(leftHandle, 0);
        grid.Children.Add(leftHandle);

        var center = new Border
        {
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeAll,
            Padding = new Thickness(6, 3, 6, 2)
        };
        center.Tag = new TimelineClipDragTag(row, "move", clip);
        center.MouseLeftButtonDown += TimelineClip_MouseLeftButtonDown;
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = $"#{row.MediaNo:000} {row.MediaLabel}  {row.Duration:0.0}s",
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.MidnightBlue,
            FontSize = 11
        });
        stack.Children.Add(new TextBlock
        {
            Text = row.FileName,
            FontSize = 10,
            Foreground = Brushes.Black,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        stack.Children.Add(new TextBlock
        {
            Text = row.Timecode + (row.TransitionSec > 0 ? $"  / xfade {row.TransitionSec:0.0}s" : ""),
            FontSize = 10,
            Foreground = Brushes.DimGray
        });
        center.Child = stack;
        Grid.SetColumn(center, 1);
        grid.Children.Add(center);

        var rightHandle = new Border
        {
            Background = Brushes.SlateGray,
            Cursor = Cursors.SizeWE,
            ToolTip = "拖曳右把手：拉長或縮短片段"
        };
        rightHandle.Tag = new TimelineClipDragTag(row, "right", clip);
        rightHandle.MouseLeftButtonDown += TimelineClip_MouseLeftButtonDown;
        Grid.SetColumn(rightHandle, 2);
        grid.Children.Add(rightHandle);

        clip.Child = grid;
        Canvas.SetLeft(clip, x);
        Canvas.SetTop(clip, 30);
        TimelineCanvas.Children.Add(clip);

        if (row.TransitionSec > 0)
        {
            double tx = x + width - row.TransitionSec * _timelinePixelsPerSec;
            var marker = new Border
            {
                Width = Math.Max(12, row.TransitionSec * _timelinePixelsPerSec),
                Height = 12,
                Background = Brushes.Wheat,
                BorderBrush = Brushes.DarkGoldenrod,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                ToolTip = $"XFade {row.TransitionSec:0.###}s"
            };
            Canvas.SetLeft(marker, Math.Max(x, tx));
            Canvas.SetTop(marker, 84);
            TimelineCanvas.Children.Add(marker);
        }
    }

    private void UpdateTimelineEditLabel()
    {
        if (_project is null)
        {
            LblTimelineEditInfo.Text = "V0.7 Clip Handle：請先建立或開啟專案。";
            return;
        }
        if (_timelineDragRow is not null)
        {
            LblTimelineEditInfo.Text = $"正在調整 #{_timelineDragRow.MediaNo:000} | 開始 {_timelineDragRow.Start:0.###}s | 長度 {_timelineDragRow.Duration:0.###}s | 結束 {_timelineDragRow.End:0.###}s | Shift=0.1s 微調 / 一般=0.5s 吸附";
            return;
        }
        double maxEnd = _mediaRows.Count == 0 ? 0 : _mediaRows.Max(r => r.End);
        LblTimelineEditInfo.Text = $"V0.7 Clip Handle：拖中間移動，拖左右把手縮放。影片原片起點/終點可在表格或預覽裁切條編輯，原片終點 0=取到尾。Zoom {_timelinePixelsPerSec:0.#} px/s | 最後片段 {maxEnd:0.0}s / 歌曲 {_project.DurationSec:0.0}s";
    }

    private void SetMediaRows(IEnumerable<MediaClipRow> rows)
    {
        _mediaRows.Clear();
        foreach (var r in rows) _mediaRows.Add(r);
        GridMediaTimeline.Items.Refresh();
        RefreshComposerInfo();
    }

    private void LoadWaveformImage()
    {
        if (_project is null)
        {
            ImgWaveform.Source = null;
            return;
        }
        string path = IOPath.Combine(_project.RootPath, "00_project", "waveform.png");
        if (File.Exists(path)) SetWaveformImage(path);
        else ImgWaveform.Source = null;
    }

    private void SetWaveformImage(string path)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.UriSource = new Uri(path);
        img.EndInit();
        img.Freeze();
        ImgWaveform.Source = img;
    }

    private void CommitMediaGridEdits()
    {
        GridMediaTimeline.CommitEdit(DataGridEditingUnit.Cell, true);
        GridMediaTimeline.CommitEdit(DataGridEditingUnit.Row, true);
    }

    private void RefreshComposerInfo()
    {
        if (_project is null)
        {
            LblComposerInfo.Text = "";
            return;
        }
        double total = MediaTimelineStore.TotalDuration(_mediaRows);
        double diff = total - _project.DurationSec;
        LblComposerInfo.Text = $"剪輯素材 {_mediaRows.Count} 個 / 畫面 {total:0.0}s / 歌曲 {_project.DurationSec:0.0}s / 差 {diff:+0.0;-0.0;0.0}s";
        RebuildVisualTimeline();
        RefreshSubtitleInfo();
    }

    // ---------------- 共用 ----------------

    private bool RequireProject()
    {
        if (_project is null)
        {
            MessageBox.Show("請先在「① 專案設定」建立或開啟專案");
            return false;
        }
        return true;
    }

    private void RefreshHeader(AssetReport? rep = null)
    {
        if (_project is null) return;
        LblProject.Text = $"Project_{_project.Title}  |  {_project.DurationSec:0.0}s  |  " +
                          $"Prompt 分段 {_project.ClipCount} 支  |  風格 {_project.Style}";
        rep ??= SafeCheck();
        if (rep is not null)
        {
            int n = _project.ClipCount;
            LblGap.Text = $"Keyframe 目標 {n} / 已有 {n - rep.MissingKeyframes.Count} / " +
                          $"還缺 {rep.MissingKeyframes.Count}    " +
                          $"影片 目標 {n} / 已有 {n - rep.MissingVideos.Count} / " +
                          $"還缺 {rep.MissingVideos.Count}";
        }
        RefreshComposerInfo();
    }

    private AssetReport? SafeCheck()
    {
        try { return AssetChecker.Check(_project!, probeDetails: false); }
        catch { return null; }
    }
}

public sealed class TimelineClipDragTag
{
    public TimelineClipDragTag(MediaClipRow row, string mode, FrameworkElement clipElement)
    {
        Row = row;
        Mode = mode;
        ClipElement = clipElement;
    }

    public MediaClipRow Row { get; }
    public string Mode { get; }
    public FrameworkElement ClipElement { get; }
}

public class DurationToWidthConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        double seconds = 5;
        if (value is double d) seconds = d;
        else if (value is float f) seconds = f;
        else if (value is int i) seconds = i;
        return Math.Clamp(seconds * 16.0, 80.0, 300.0);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}
