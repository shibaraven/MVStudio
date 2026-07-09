#!/usr/bin/env python3
"""
AI MV Studio - Legacy Python CLI Prototype (V0.05)
==================================================
這是早期 P0 邏輯鏈的可執行原型，保留給批次產生分鏡、prompts、
音訊分析與原分段 final_mv.mp4 合成使用。

目前桌面版主線是 C#/.NET WPF v0.7 Composer，支援 media_timeline.csv、
影片/照片 Composer、字幕、XFade、Beat Sync、視覺 Clip Handle 與影片
source trim。這個 Python CLI 不支援 Composer media_timeline.csv 或
sourceIn/sourceOut，若要使用最新剪輯功能請執行:

  dotnet run --project src/MVStudio.App

指令:
  init      建立專案資料夾結構與 project.json
  timeline  依歌曲長度與片段秒數切分歌詞時間軸 -> timeline.csv
  prompts   產生 Keyframe / Video prompts -> keyframe_prompts.txt, video_prompts.txt
  check     素材缺口檢查 (04_keyframes / 05_video_clips) -> missing_report.txt
  render    Preflight + FFmpeg 合成 final_mv.mp4 (exact / trim / loop 自動判斷)

用法範例:
  python3 mvstudio.py init --root ./Projects --title 突然想起你 --duration 346 --clip-sec 10
  python3 mvstudio.py timeline --project ./Projects/Project_突然想起你
  python3 mvstudio.py prompts  --project ./Projects/Project_突然想起你
  python3 mvstudio.py check    --project ./Projects/Project_突然想起你
  python3 mvstudio.py render   --project ./Projects/Project_突然想起你
"""

import argparse
import csv
import json
import math
import os
import re
import shutil
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

# ---------------------------------------------------------------- constants

FOLDERS = [
    "00_project",
    "01_audio",
    "02_lyrics",
    "03_character_refs",
    "04_keyframes",
    "05_video_clips",
    "06_output",
]

# 8.1 角色鎖定 Block（來自企畫書，可由 project.json 覆寫）
DEFAULT_IDENTITY_BLOCK = (
    "Keep the heroine exactly the same as the reference images: the same "
    "beautiful young East Asian woman, long dark auburn hair, fair skin, "
    "refined oval face, soft expressive eyes, natural makeup, slim attractive "
    "well-proportioned feminine figure, elegant and graceful mature charm. "
    "Preserve her identity, hairstyle, beauty, and body proportions. "
    "Do not change her into a different person."
)

# 8.2 影片生成共用 Block
DEFAULT_VIDEO_BLOCK = (
    "Use the corresponding keyframe image for this clip. Create a cinematic "
    "Korean drama style music video shot with subtle natural motion only. "
    "Silent video, no audio, no dialogue, no subtitles, no on-screen text, "
    "no watermark."
)

DEFAULT_NEGATIVE = (
    "cartoon, anime, text, subtitles, watermark, extra people, "
    "different face, changed age, changed hair color, distorted anatomy"
)

KEYFRAME_RULES = (
    "Photorealistic cinematic still, 16:9. No text, no subtitles, "
    "no watermark, no logo."
)

RENDER_TOLERANCE_SEC = 0.2  # 10.3 驗收標準：總長誤差 < 0.2 秒


# ---------------------------------------------------------------- helpers

def die(msg: str, code: int = 1):
    print(f"[ERROR] {msg}", file=sys.stderr)
    sys.exit(code)


def info(msg: str):
    print(f"[MV] {msg}")


def load_project(project_dir: Path) -> dict:
    pj = project_dir / "00_project" / "project.json"
    if not pj.exists():
        die(f"找不到 {pj}，請先執行 init")
    return json.loads(pj.read_text(encoding="utf-8"))


def save_project(project_dir: Path, data: dict):
    pj = project_dir / "00_project" / "project.json"
    pj.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")


def ffprobe_duration(path: Path) -> float:
    out = subprocess.run(
        ["ffprobe", "-v", "error", "-show_entries", "format=duration",
         "-of", "default=noprint_wrappers=1:nokey=1", str(path)],
        capture_output=True, text=True,
    )
    if out.returncode != 0:
        die(f"ffprobe 失敗: {path}\n{out.stderr}")
    return float(out.stdout.strip())


def ffprobe_video_props(path: Path) -> dict:
    out = subprocess.run(
        ["ffprobe", "-v", "error", "-select_streams", "v:0",
         "-show_entries", "stream=width,height,r_frame_rate",
         "-of", "json", str(path)],
        capture_output=True, text=True,
    )
    if out.returncode != 0:
        die(f"ffprobe 失敗: {path}\n{out.stderr}")
    s = json.loads(out.stdout)["streams"][0]
    num, den = s["r_frame_rate"].split("/")
    fps = float(num) / float(den) if float(den) else 0.0
    return {"width": s["width"], "height": s["height"], "fps": round(fps, 3)}


def fmt_ts(sec: float) -> str:
    m = int(sec // 60)
    s = sec - m * 60
    return f"{m}:{s:04.1f}".replace(".0", "") if s == int(s) else f"{m}:{s:04.1f}"



AUDIO_EXTS = (".mp3", ".wav", ".m4a", ".aac", ".flac", ".ogg")


def find_audio(project_dir: Path):
    d = project_dir / "01_audio"
    if not d.exists():
        return []
    return sorted(f for f in d.iterdir()
                  if f.is_file() and f.suffix.lower() in AUDIO_EXTS)


# ---------------------------------------------------------------- init

def cmd_init(args):
    title = args.title
    root = Path(args.root)
    project_dir = root / f"Project_{title}"
    if project_dir.exists() and not args.force:
        die(f"{project_dir} 已存在（用 --force 覆蓋 metadata，不會刪素材）")
    for f in FOLDERS:
        (project_dir / f).mkdir(parents=True, exist_ok=True)

    # 歌曲長度來源：--audio 自動偵測 > --duration 手動
    if args.audio:
        src = Path(args.audio)
        if not src.exists():
            die(f"找不到音訊檔: {src}")
        duration = ffprobe_duration(src)
        dst = project_dir / "01_audio" / f"song{src.suffix.lower()}"
        if src.resolve() != dst.resolve():
            shutil.copy2(src, dst)
        info(f"已匯入音訊 {src.name} -> 01_audio/，自動偵測長度 {duration:.2f}s")
    elif args.duration:
        duration = float(args.duration)
    else:
        die("請提供 --audio 歌曲檔路徑（自動讀長度）或 --duration 秒數")
    duration = float(duration) if not isinstance(duration, float) else duration
    clip_sec = float(args.clip_sec)
    clip_count = math.ceil(duration / clip_sec)
    last_clip_sec = round(duration - (clip_count - 1) * clip_sec, 3)
    if clip_count > 1 and last_clip_sec < 1.0:  # 避免 0.03s 這種碎片尾段
        clip_count -= 1
        last_clip_sec = round(duration - (clip_count - 1) * clip_sec, 3)

    project = {
        "schemaVersion": "0.1",
        "title": title,
        "artist": args.artist,
        "durationSec": duration,
        "aspectRatio": args.aspect,
        "fps": args.fps,
        "clipSec": clip_sec,
        "clipCount": clip_count,
        "lastClipSec": last_clip_sec,
        "style": args.style,
        "identityPrompt": DEFAULT_IDENTITY_BLOCK,
        "videoCommonBlock": DEFAULT_VIDEO_BLOCK,
        "negativePrompt": DEFAULT_NEGATIVE,
        "createdAt": datetime.now(timezone.utc).isoformat(),
    }
    save_project(project_dir, project)
    info(f"專案建立完成: {project_dir}")
    info(f"歌曲 {duration:.0f}s -> {clip_count} 支片段 "
         f"(Clip 01-{clip_count - 1:02d} 各 {clip_sec:.0f}s, "
         f"Clip {clip_count:02d} = {last_clip_sec:.0f}s)")
    info(f"需要 Keyframe: {clip_count} 張 / 影片: {clip_count} 支")


# ---------------------------------------------------------------- timeline

def load_templates() -> dict:
    tpl_path = Path(__file__).resolve().parent / "templates.json"
    if not tpl_path.exists():
        return {}
    return json.loads(tpl_path.read_text(encoding="utf-8")).get("templates", {})


def assign_scenes(style: str, n: int):
    """依風格模板把場景分配到 n 個片段。回傳 list of dict 或 None。"""
    templates = load_templates()
    tpl = templates.get(style)
    if not tpl:
        return None
    acts = tpl["acts"]
    # 依 endRatio 決定每個片段屬於哪一幕
    clip_act = []
    for i in range(1, n + 1):
        ratio = (i - 0.5) / n
        act = next((a for a in acts if ratio <= a["endRatio"]), acts[-1])
        clip_act.append(act)
    # 幕內鏡頭分配：片段少於鏡頭數 -> 平均取樣；多於 -> 循環
    result = []
    for act in acts:
        idxs = [i for i, a in enumerate(clip_act) if a is act]
        shots = act["shots"]
        for k, i in enumerate(idxs):
            if len(idxs) <= len(shots):
                shot = shots[round(k * (len(shots) - 1) / max(len(idxs) - 1, 1))]
            else:
                shot = shots[k % len(shots)]
            if i == n - 1:  # 全片最後一段固定用該幕收尾鏡頭
                shot = shots[-1]
            clip_act[i] = {
                "sceneZh": f"{act['labelZh']}｜{shot['zh']}",
                "scene": f"{shot['en']}, in {act['setting']}. Mood: {act['mood']}",
            }
    return clip_act


def adaptive_segments(dur: float, chorus: list, verse_sec: float, chorus_sec: float):
    """依副歌段落產生變長度切分。副歌用短片段、切點對齊副歌邊界。"""
    def in_chorus(t):
        return any(a <= t < b for a, b in chorus)
    segs, t = [], 0.0
    while t < dur - 0.01:
        step = chorus_sec if in_chorus(t) else verse_sec
        end = min(t + step, dur)
        # 切點對齊副歌邊界，讓副歌從新片段開始/結束
        for a, b in chorus:
            if t < a < end - 1.0:
                end = a; break
            if in_chorus(t) and t < b < end - 1.0:
                end = b; break
        if dur - end < 3.0:  # 尾段吸收，避免碎片
            end = dur
        mid = (t + end) / 2
        segs.append((t, end, "chorus" if in_chorus(mid) else "verse"))
        t = end
    # 碎片合併：短於 5 秒的片段併入前一支（配合平台最短生成長度）
    merged = []
    for s in segs:
        if merged and (s[1] - s[0]) < 5.0:
            prev = merged[-1]
            merged[-1] = (prev[0], s[1], prev[2])
        elif not merged and (s[1] - s[0]) < 5.0 and len(segs) > 1:
            # 首段太短 -> 留待與下一段合併
            merged.append(s)
        else:
            merged.append(s)
    # 若首段仍過短，與第二段合併
    if len(merged) >= 2 and (merged[0][1] - merged[0][0]) < 5.0:
        merged[1] = (merged[0][0], merged[1][1], merged[1][2])
        merged.pop(0)
    return merged


def cmd_timeline(args):
    project_dir = Path(args.project)
    p = load_project(project_dir)
    lyrics_path = project_dir / "02_lyrics" / "lyrics.txt"
    lines = []
    if lyrics_path.exists():
        lines = [ln.strip() for ln in
                 lyrics_path.read_text(encoding="utf-8").splitlines()
                 if ln.strip()]
    else:
        info("(尚無 02_lyrics/lyrics.txt，時間軸將以空白歌詞產生)")

    clip_sec, dur = p["clipSec"], p["durationSec"]

    # --- 切分：固定 or 自適應 ---
    if getattr(args, "adaptive", False):
        ana_path = project_dir / "00_project" / "analysis.json"
        if not ana_path.exists():
            die("找不到 analysis.json，請先執行: python mvstudio.py analyze --project ...")
        ana = json.loads(ana_path.read_text(encoding="utf-8"))
        chorus = ana.get("chorusSegments", [])
        chorus_sec = float(getattr(args, "chorus_sec", 6) or 6)
        segs = adaptive_segments(dur, chorus, clip_sec, chorus_sec)
        info(f"自適應切分: 副歌 {chorus_sec:.0f}s / verse {clip_sec:.0f}s，"
             f"副歌段 {len(chorus)} 處 -> 共 {len(segs)} 支片段")
        # 片段數改變 -> 回寫 project.json
        p["clipCount"] = len(segs)
        p["lastClipSec"] = round(segs[-1][1] - segs[-1][0], 3)
        save_project(project_dir, p)
    else:
        n0 = p["clipCount"]
        segs = [((i - 1) * clip_sec, min(i * clip_sec, dur), "verse")
                for i in range(1, n0 + 1)]

    n = len(segs)
    scenes = assign_scenes(p.get("style", ""), n)
    if scenes:
        info(f"套用風格模板: {p['style']}")
    else:
        info(f"(風格 '{p.get('style')}' 無對應模板，scene 欄留白可手填；"
             f"可用模板見: python mvstudio.py templates)")
    rows = []
    for i, (start, end, section) in enumerate(segs, start=1):
        # 歌詞分配：平均映射
        if lines:
            lo = math.floor((i - 1) * len(lines) / n)
            hi = math.floor(i * len(lines) / n)
            text = " / ".join(lines[lo:hi]) if hi > lo else ""
        else:
            text = ""
        sc = scenes[i - 1] if scenes else {"sceneZh": "", "scene": ""}
        rows.append({
            "clipNo": i,
            "start": round(start, 3),
            "end": round(end, 3),
            "timecode": f"{fmt_ts(start)}-{fmt_ts(end)}",
            "section": section,
            "lyric": text,
            "sceneZh": sc["sceneZh"],
            "scene": sc["scene"],
            "keyframe": f"{i:02d}.png",
            "video": f"{i:02d}.mp4",
        })

    out = project_dir / "00_project" / "timeline.csv"
    with out.open("w", newline="", encoding="utf-8-sig") as f:
        w = csv.DictWriter(f, fieldnames=rows[0].keys())
        w.writeheader()
        w.writerows(rows)
    info(f"時間軸輸出: {out}（{n} 段，歌詞 {len(lines)} 行已平均分配；"
         f"scene/sceneZh 欄可再手動微調後重跑 prompts）")


def cmd_templates(args):
    templates = load_templates()
    if not templates:
        die("找不到 templates.json（需與 mvstudio.py 同資料夾）")
    print("可用 MV 風格模板:\n")
    for key, t in templates.items():
        total = sum(len(a["shots"]) for a in t["acts"])
        print(f"  {key:<20} {t['label']}  ({len(t['acts'])} 幕 / {total} 種鏡頭)")
        print(f"  {'':<20} {t['description']}\n")


# ---------------------------------------------------------------- prompts

def read_timeline(project_dir: Path):
    tl = project_dir / "00_project" / "timeline.csv"
    if not tl.exists():
        die("找不到 timeline.csv，請先執行 timeline")
    with tl.open(encoding="utf-8-sig") as f:
        return list(csv.DictReader(f))


def cmd_prompts(args):
    project_dir = Path(args.project)
    p = load_project(project_dir)
    rows = read_timeline(project_dir)

    kf_out, vd_out = [], []
    for r in rows:
        no = int(r["clipNo"])
        zh = r.get("sceneZh", "").strip()
        section = r.get("section", "verse").strip() or "verse"
        seg_len = float(r["end"]) - float(r["start"])
        tag = (f" [{section.upper()}]" if section == "chorus" else "") + (f" {zh}" if zh else "")
        scene = r["scene"].strip() or f"Scene for lyric: {r['lyric'] or '(instrumental)'}"
        motion = ("emotional intensity — slow dolly-in, heavier rain, wind in hair, "
                  "raindrops streaking, deeper breathing"
                  if section == "chorus" else
                  "subtle only — blinking, breathing, slow push-in, "
                  "drifting rain or hair movement")
        kf_out.append(
            f"=== Keyframe {no:02d} [{r['timecode']}]{tag} ===\n"
            f"{scene}. {p['identityPrompt']} {KEYFRAME_RULES}\n"
            f"Negative: {p['negativePrompt']}\n"
        )
        vd_out.append(
            f"=== Video {no:02d} [{r['timecode']}] ({seg_len:.0f}s){tag} (use {r['keyframe']}) ===\n"
            f"{p['videoCommonBlock']} Scene: {scene}. Motion: {motion}. {p['identityPrompt']}\n"
            f"Negative: {p['negativePrompt']}\n"
        )

    d = project_dir / "00_project"
    (d / "keyframe_prompts.txt").write_text("\n".join(kf_out), encoding="utf-8")
    (d / "video_prompts.txt").write_text("\n".join(vd_out), encoding="utf-8")
    info(f"已輸出 {len(rows)} 組 Keyframe prompts + {len(rows)} 組 Video prompts -> 00_project/")


# ---------------------------------------------------------------- check

def scan_assets(project_dir: Path, p: dict):
    n = p["clipCount"]
    kf_dir = project_dir / "04_keyframes"
    vc_dir = project_dir / "05_video_clips"
    missing_kf, missing_vc, bad_len = [], [], []
    clips = {}
    for i in range(1, n + 1):
        kfs = list(kf_dir.glob(f"{i:02d}*.png")) + list(kf_dir.glob(f"{i:02d}*.jpg"))
        if not kfs:
            missing_kf.append(i)
        vc = vc_dir / f"{i:02d}.mp4"
        if not vc.exists():
            missing_vc.append(i)
        else:
            clips[i] = vc
    return missing_kf, missing_vc, clips


def cmd_check(args):
    project_dir = Path(args.project)
    p = load_project(project_dir)
    n = p["clipCount"]
    missing_kf, missing_vc, clips = scan_assets(project_dir, p)

    report = [f"素材檢查報告  {datetime.now().isoformat(timespec='seconds')}",
              f"目標: Keyframe {n} 張 / 影片 {n} 支", ""]
    report.append(f"Keyframe: 已有 {n - len(missing_kf)} / 缺 {len(missing_kf)}"
                  + (f" -> 缺號: {missing_kf}" if missing_kf else " ✓"))
    report.append(f"影片:     已有 {n - len(missing_vc)} / 缺 {len(missing_vc)}"
                  + (f" -> 缺號: {missing_vc}" if missing_vc else " ✓"))

    if clips:
        # 預期長度：優先用 timeline.csv 的實際切分（支援自適應變長度）
        expected_map = {}
        tl = project_dir / "00_project" / "timeline.csv"
        if tl.exists():
            with tl.open(encoding="utf-8-sig") as f:
                for r in csv.DictReader(f):
                    expected_map[int(r["clipNo"])] = float(r["end"]) - float(r["start"])
        report.append("\n影片長度/規格:")
        for i, path in sorted(clips.items()):
            d = ffprobe_duration(path)
            props = ffprobe_video_props(path)
            expected = expected_map.get(i, p["lastClipSec"] if i == n else p["clipSec"])
            flag = "" if abs(d - expected) <= 1.0 else f"  ⚠ 預期約 {expected:.1f}s"
            report.append(f"  {i:02d}.mp4  {d:6.2f}s  "
                          f"{props['width']}x{props['height']} @{props['fps']}fps{flag}")

    text = "\n".join(report)
    (project_dir / "00_project" / "missing_report.txt").write_text(text, encoding="utf-8")
    print(text)


# ---------------------------------------------------------------- render

ASPECTS = {"16:9": 16 / 9, "9:16": 9 / 16, "1:1": 1.0}


def aspect_filter(target: str) -> str:
    """回傳置中裁切至目標比例的 FFmpeg 濾鏡（並保證偶數尺寸）。"""
    r = ASPECTS[target]
    return (f"crop='if(gt(iw/ih,{r}),ih*{r},iw)':'if(gt(iw/ih,{r}),ih,iw/{r})',"
            f"scale=trunc(iw/2)*2:trunc(ih/2)*2")


def cmd_render(args):
    project_dir = Path(args.project)
    p = load_project(project_dir)
    n = p["clipCount"]
    aspect = getattr(args, "aspect", None)  # None = 維持素材原比例

    # --- Preflight (7.1 / 10.3) ---
    audio_candidates = find_audio(project_dir)
    if not audio_candidates:
        die("Preflight 失敗: 01_audio/ 沒有音訊檔 (mp3/wav/m4a/aac/flac/ogg)")
    audio = audio_candidates[0]
    audio_dur = ffprobe_duration(audio)

    _, missing_vc, clips = scan_assets(project_dir, p)
    if missing_vc:
        die(f"Preflight 失敗: 缺影片 {missing_vc}（先執行 check 看報告）")

    props0 = ffprobe_video_props(clips[1])
    mixed = any(ffprobe_video_props(c) != props0 for c in clips.values())
    info(f"Preflight OK: {n} 支影片齊全 | 音訊 {audio_dur:.2f}s | "
         f"規格 {'不一致->將重編碼統一' if mixed else '一致'} "
         f"({props0['width']}x{props0['height']} @{props0['fps']}fps)")

    total_video = sum(ffprobe_duration(c) for c in clips.values())
    if abs(total_video - audio_dur) <= RENDER_TOLERANCE_SEC:
        mode = "exact"
    elif total_video > audio_dur:
        mode = "trim"
    else:
        mode = "loop"
    info(f"影片總長 {total_video:.2f}s vs 音樂 {audio_dur:.2f}s -> 模式: {mode.upper()}")

    out_dir = project_dir / "06_output"
    work = out_dir / "_work"
    work.mkdir(parents=True, exist_ok=True)

    # concat list（統一重編碼，確保安全合併）
    list_file = work / "list.txt"
    with list_file.open("w", encoding="utf-8") as f:
        for i in sorted(clips):
            f.write(f"file '{clips[i].resolve()}'\n")

    video_only = work / "video_only.mp4"
    fps = str(p.get("fps", 30))
    run = lambda cmd: subprocess.run(cmd, capture_output=True, text=True)

    concat_cmd = ["ffmpeg", "-y", "-f", "concat", "-safe", "0", "-i", str(list_file)]
    if aspect:
        concat_cmd += ["-vf", aspect_filter(aspect)]
        info(f"輸出比例: {aspect}（置中裁切）")
    concat_cmd += ["-c:v", "libx264", "-pix_fmt", "yuv420p", "-r", fps,
                   "-an", str(video_only)]
    r = run(concat_cmd)
    if r.returncode != 0:
        die(f"合併失敗:\n{r.stderr[-1500:]}")

    suffix = f"_{aspect.replace(':', 'x')}" if aspect else ""
    final = out_dir / f"final_mv{suffix}.mp4"
    if mode == "loop":
        r = run(["ffmpeg", "-y", "-stream_loop", "-1", "-i", str(video_only),
                 "-i", str(audio), "-map", "0:v:0", "-map", "1:a:0",
                 "-c:v", "libx264", "-pix_fmt", "yuv420p", "-r", fps,
                 "-c:a", "aac", "-b:a", "320k",
                 "-t", f"{audio_dur:.3f}", str(final)])
    else:  # exact / trim 都以音樂長度為準
        r = run(["ffmpeg", "-y", "-i", str(video_only), "-i", str(audio),
                 "-map", "0:v:0", "-map", "1:a:0",
                 "-c:v", "copy", "-c:a", "aac", "-b:a", "320k",
                 "-t", f"{audio_dur:.3f}", str(final)])
    if r.returncode != 0:
        die(f"合成失敗:\n{r.stderr[-1500:]}")

    # --- 驗收 (10.3) ---
    final_dur = ffprobe_duration(final)
    diff = abs(final_dur - audio_dur)
    ok = diff <= RENDER_TOLERANCE_SEC
    info(f"輸出: {final}")
    info(f"驗收: 成品 {final_dur:.3f}s / 音樂 {audio_dur:.3f}s / "
         f"誤差 {diff:.3f}s -> {'合格 ✓' if ok else '不合格 ✗ (>0.2s)'}")
    shutil.rmtree(work, ignore_errors=True)
    if not ok:
        sys.exit(2)


# ---------------------------------------------------------------- analyze (V0.3)

def decode_audio_mono(path: Path, sr: int = 22050):
    """用 ffmpeg 解碼為 mono float32 PCM。"""
    import numpy as np
    r = subprocess.run(
        ["ffmpeg", "-v", "error", "-i", str(path), "-ac", "1", "-ar", str(sr),
         "-f", "f32le", "-"],
        capture_output=True)
    if r.returncode != 0:
        die(f"音訊解碼失敗: {r.stderr.decode(errors='replace')[-500:]}")
    return np.frombuffer(r.stdout, dtype=np.float32), sr


def analyze_audio(path: Path) -> dict:
    """回傳 {bpm, energyHop, energy[], chorusSegments[[start,end],...]}"""
    import numpy as np
    y, sr = decode_audio_mono(path)
    dur = len(y) / sr

    # --- 能量曲線 (0.5s 窗) ---
    hop = int(sr * 0.5)
    n_win = len(y) // hop
    rms = np.array([np.sqrt(np.mean(y[i*hop:(i+1)*hop] ** 2)) for i in range(n_win)])
    if rms.max() > 0:
        rms = rms / rms.max()
    # 平滑 (移動平均 3 窗)
    kernel = np.ones(3) / 3
    smooth = np.convolve(rms, kernel, mode="same")

    # --- 副歌偵測: 去趨勢化 —— 相對於局部基準線 (滾動中位數 30s) 的能量抬升 ---
    # 真實混音常有整體漸強 (動態壓縮)，絕對門檻會誤判；改看「比前後 30 秒突出多少」
    base_w = 60  # 60 點 x 0.5s = 30s
    pad = base_w // 2
    padded = np.concatenate([smooth[:pad][::-1], smooth, smooth[-pad:][::-1]])
    baseline = np.array([np.median(padded[i:i + base_w])
                         for i in range(len(smooth))])
    lift = smooth - baseline
    thr = max(0.025, float(np.percentile(lift, 78)))
    hot = lift >= thr
    segs, start = [], None
    for i, h in enumerate(hot):
        t = i * 0.5
        if h and start is None:
            start = t
        elif not h and start is not None:
            segs.append([start, t]); start = None
    if start is not None:
        segs.append([start, n_win * 0.5])
    # 合併相近 (<5s) 段落，過濾過短 (<8s) 段落
    merged = []
    for s in segs:
        if merged and s[0] - merged[-1][1] < 5.0:
            merged[-1][1] = s[1]
        else:
            merged.append(list(s))
    chorus = [[round(a, 1), round(min(b, dur), 1)] for a, b in merged if b - a >= 8.0]

    # --- BPM: 細窗能量包絡 -> 起音強度 -> 自相關（拋物線內插提高精度） ---
    fine = 512
    n_f = len(y) // fine
    env = np.array([np.sqrt(np.mean(y[i*fine:(i+1)*fine] ** 2)) for i in range(n_f)])
    onset = np.maximum(np.diff(env), 0)
    onset = onset - onset.mean()
    bpm = 0.0
    if len(onset) > 256 and onset.std() > 1e-9:
        ac = np.correlate(onset, onset, mode="full")[len(onset) - 1:]
        hop_sec = fine / sr
        lo, hi = int(60 / 180 / hop_sec), int(60 / 60 / hop_sec)  # 180..60 BPM
        if hi > lo and hi < len(ac) - 1:
            lag = lo + int(np.argmax(ac[lo:hi]))
            # 半拍校正: 若測得偏慢 (<95 BPM)，檢查半 lag（倍速）峰值是否夠強
            half = lag // 2
            if half > lo and 60.0 / (lag * hop_sec) < 95:
                w = max(1, lag // 10)
                seg = ac[max(half - w, 1):half + w + 1]
                if seg.max() >= 0.6 * ac[lag]:
                    lag = max(half - w, 1) + int(np.argmax(seg))
            # 拋物線內插
            y1, y2, y3 = ac[lag - 1], ac[lag], ac[lag + 1]
            denom = (y1 - 2 * y2 + y3)
            delta = 0.5 * (y1 - y3) / denom if abs(denom) > 1e-12 else 0.0
            bpm = round(60.0 / ((lag + float(delta)) * hop_sec), 1)

    return {
        "durationSec": round(dur, 2),
        "bpm": bpm,
        "energyHopSec": 0.5,
        "energy": [round(float(v), 3) for v in smooth],
        "chorusSegments": chorus,
    }


def cmd_analyze(args):
    project_dir = Path(args.project)
    p = load_project(project_dir)
    audio = find_audio(project_dir)
    if not audio:
        die("01_audio/ 沒有音訊檔 (mp3/wav/m4a/aac/flac/ogg)")
    try:
        import numpy  # noqa
    except ImportError:
        die("需要 numpy: pip install numpy")

    info(f"分析 {audio[0].name} ...")
    result = analyze_audio(audio[0])
    out = project_dir / "00_project" / "analysis.json"
    out.write_text(json.dumps(result, ensure_ascii=False, indent=1), encoding="utf-8")

    info(f"BPM: {result['bpm'] or '無法判定'}")
    if result["chorusSegments"]:
        for a, b in result["chorusSegments"]:
            info(f"高潮/副歌段: {fmt_ts(a)} - {fmt_ts(b)}  ({b-a:.0f}s)")
    else:
        info("未偵測到明顯高潮段（能量平坦）")
    info(f"分析結果 -> {out}；執行 timeline --adaptive 產生自適應時間軸")


# ---------------------------------------------------------------- rename

def normalize_number(filename: str):
    """從檔名抽出片段編號。規則：取檔名中第一組 1-3 位數字。"""
    m = re.search(r"(\d{1,3})", Path(filename).stem)
    return int(m.group(1)) if m else None


def batch_rename(folder: Path, exts: tuple, n: int) -> list:
    """把資料夾中含編號的檔案統一為 NN.ext。回傳 log 行。"""
    log = []
    files = [f for f in sorted(folder.iterdir())
             if f.is_file() and f.suffix.lower() in exts]
    plan = {}
    for f in files:
        num = normalize_number(f.name)
        if num is None or not (1 <= num <= n):
            log.append(f"  略過 {f.name}（無法辨識 1-{n} 的編號）")
            continue
        target = folder / f"{num:02d}{f.suffix.lower()}"
        if f.name == target.name:
            continue
        if num in plan or (target.exists() and target not in files):
            log.append(f"  ⚠ 衝突 {f.name} -> {target.name}（編號重複，未處理）")
            continue
        plan[num] = (f, target)
    for num, (src, dst) in sorted(plan.items()):
        if dst.exists() and dst != src:
            log.append(f"  ⚠ 衝突 {src.name} -> {dst.name}（目標已存在，未處理）")
            continue
        src.rename(dst)
        log.append(f"  {src.name} -> {dst.name}")
    if not log:
        log.append("  （無需變更）")
    return log


def cmd_rename(args):
    project_dir = Path(args.project)
    p = load_project(project_dir)
    n = p["clipCount"]
    print("04_keyframes:")
    for line in batch_rename(project_dir / "04_keyframes", (".png", ".jpg", ".jpeg"), n):
        print(line)
    print("05_video_clips:")
    for line in batch_rename(project_dir / "05_video_clips", (".mp4", ".mov"), n):
        print(line)


def cmd_export(args):
    project_dir = Path(args.project)
    p = load_project(project_dir)
    rows = read_timeline(project_dir)
    platform = args.platform
    out = []
    if platform == "runway":
        out.append(f"# Runway image-to-video prompts — {p['title']}"
                   f"（每段用對應 Keyframe 當首幀，長度 {p['clipSec']:.0f}s）\n")
    else:
        out.append(f"# Kling image-to-video prompts — {p['title']}"
                   f"（每段上傳對應 Keyframe，長度 {p['clipSec']:.0f}s，負面詞貼到 Negative 欄）\n")
    for r in rows:
        scene = r["scene"].strip() or f"Scene for lyric: {r['lyric']}"
        zh = f" {r['sceneZh']}" if r.get("sceneZh", "").strip() else ""
        out.append(f"----- Clip {int(r['clipNo']):02d} [{r['timecode']}]{zh} "
                   f"| 首幀圖: {r['keyframe']} -----")
        if platform == "runway":
            out.append(f"{scene}. Subtle natural motion only: blinking, breathing, "
                       f"slow push-in, gentle rain or hair drift. Cinematic, photorealistic. "
                       f"{p['identityPrompt']} No text, no subtitles, no watermark, silent.\n")
        else:
            out.append("PROMPT:")
            out.append(f"{p['videoCommonBlock']} Scene: {scene}. Motion: subtle only — "
                       f"blinking, breathing, slow push-in, drifting rain or hair movement. "
                       f"{p['identityPrompt']}")
            out.append("NEGATIVE:")
            out.append(p["negativePrompt"] + "\n")
    path = project_dir / "00_project" / f"{platform}_prompts.txt"
    path.write_text("\n".join(out), encoding="utf-8")
    info(f"已輸出 {len(rows)} 段 {platform} prompts -> {path}")




# ---------------------------------------------------------------- photomv (靜態圖直出MV)

KB_STYLES = ["zoom_in", "zoom_out", "pan_lr", "pan_rl"]


def kb_filter(style: str, dur: float, fps: int, w: int, h: int) -> str:
    """Ken Burns 濾鏡：先放大再 zoompan，四種運鏡循環。"""
    n = max(int(dur * fps), 1)
    pre = f"scale={w*2}:-2,crop={w*2}:{h*2}:(iw-{w*2})/2:(ih-{h*2})/2,"
    if style == "zoom_in":
        zp = (f"zoompan=z='1+0.22*on/{n}':x='(iw-iw/zoom)/2':"
              f"y='(ih-ih/zoom)/2':d={n}:s={w}x{h}:fps={fps}")
    elif style == "zoom_out":
        zp = (f"zoompan=z='1.22-0.22*on/{n}':x='(iw-iw/zoom)/2':"
              f"y='(ih-ih/zoom)/2':d={n}:s={w}x{h}:fps={fps}")
    elif style == "pan_lr":
        zp = (f"zoompan=z='1.18':x='(iw-iw/zoom)*on/{n}':"
              f"y='(ih-ih/zoom)/2':d={n}:s={w}x{h}:fps={fps}")
    else:  # pan_rl
        zp = (f"zoompan=z='1.18':x='(iw-iw/zoom)*(1-on/{n})':"
              f"y='(ih-ih/zoom)/2':d={n}:s={w}x{h}:fps={fps}")
    return pre + zp + ",format=yuv420p"


def cmd_photomv(args):
    """用 04_keyframes 的靜態圖（1~N 張）直接產出整支 MV。"""
    project_dir = Path(args.project)
    p = load_project(project_dir)
    rows = read_timeline(project_dir)
    fps = int(p.get("fps", 30))
    w, h = 1280, 720

    imgs = sorted([f for f in (project_dir / "04_keyframes").iterdir()
                   if f.suffix.lower() in (".png", ".jpg", ".jpeg")]) \
        if (project_dir / "04_keyframes").exists() else []
    if not imgs:
        die("04_keyframes/ 沒有任何圖片，至少放 1 張")

    audio_candidates = find_audio(project_dir)
    if not audio_candidates:
        die("01_audio/ 沒有音訊檔")
    audio = audio_candidates[0]
    audio_dur = ffprobe_duration(audio)

    # 圖片分配：優先用同編號 keyframe；否則依比例分配現有圖片
    by_no = {}
    for f in imgs:
        num = normalize_number(f.name)
        if num:
            by_no.setdefault(num, f)

    out_dir = project_dir / "06_output"
    work = out_dir / "_photomv"
    work.mkdir(parents=True, exist_ok=True)
    n = len(rows)
    info(f"以 {len(imgs)} 張圖產生 {n} 支動態片段 (Ken Burns)...")

    run = lambda cmd: subprocess.run(cmd, capture_output=True, text=True)
    list_file = work / "list.txt"
    with list_file.open("w", encoding="utf-8") as lf:
        for idx, r in enumerate(rows):
            no = int(r["clipNo"])
            dur = float(r["end"]) - float(r["start"])
            img = by_no.get(no) or imgs[math.floor(idx * len(imgs) / n)]
            style = KB_STYLES[idx % len(KB_STYLES)]
            clip = work / f"{no:02d}.mp4"
            if clip.exists() and abs(ffprobe_duration(clip) - dur) < 0.1:
                lf.write(f"file '{clip.resolve()}'\n")
                continue  # 斷點續跑：已完成片段直接沿用
            rr = run(["ffmpeg", "-y", "-loglevel", "error", "-loop", "1",
                      "-i", str(img), "-vf", kb_filter(style, dur, fps, w, h),
                      "-t", f"{dur:.3f}", "-r", str(fps),
                      "-c:v", "libx264", "-preset", "veryfast",
                      "-pix_fmt", "yuv420p", str(clip)])
            if rr.returncode != 0:
                die(f"片段 {no:02d} 生成失敗:\n{rr.stderr[-800:]}")
            lf.write(f"file '{clip.resolve()}'\n")

    info("串接並鋪上音訊...")
    final = out_dir / "final_mv_photo.mp4"
    rr = run(["ffmpeg", "-y", "-loglevel", "error",
              "-f", "concat", "-safe", "0", "-i", str(list_file),
              "-i", str(audio), "-map", "0:v:0", "-map", "1:a:0",
              "-c:v", "copy", "-c:a", "aac", "-b:a", "320k",
              "-t", f"{audio_dur:.3f}", str(final)])
    if rr.returncode != 0:
        die(f"合成失敗:\n{rr.stderr[-800:]}")

    final_dur = ffprobe_duration(final)
    diff = abs(final_dur - audio_dur)
    info(f"輸出: {final}")
    info(f"驗收: 成品 {final_dur:.3f}s / 音樂 {audio_dur:.3f}s / 誤差 {diff:.3f}s "
         f"-> {'合格 ✓' if diff <= RENDER_TOLERANCE_SEC else '不合格 ✗'}")
    shutil.rmtree(work, ignore_errors=True)


# ---------------------------------------------------------------- main

def main():
    ap = argparse.ArgumentParser(description="AI MV Studio core engine prototype")
    sub = ap.add_subparsers(dest="cmd", required=True)

    a = sub.add_parser("init")
    a.add_argument("--root", default="./Projects")
    a.add_argument("--title", required=True)
    a.add_argument("--artist", default="")
    a.add_argument("--audio", default=None, help="歌曲檔路徑（自動偵測長度並複製到 01_audio）")
    a.add_argument("--duration", default=None, help="歌曲秒數（未給 --audio 時使用），例如 346 (=5:46)")
    a.add_argument("--clip-sec", default=10, type=float)
    a.add_argument("--aspect", default="16:9")
    a.add_argument("--fps", default=30, type=int)
    a.add_argument("--style", default="korean_drama_rain")
    a.add_argument("--force", action="store_true")
    a.set_defaults(fn=cmd_init)

    t = sub.add_parser("templates")
    t.set_defaults(fn=cmd_templates)

    for name, fn in [("prompts", cmd_prompts),
                     ("check", cmd_check),
                     ("rename", cmd_rename), ("analyze", cmd_analyze),
                     ("photomv", cmd_photomv)]:
        s = sub.add_parser(name)
        s.add_argument("--project", required=True)
        s.set_defaults(fn=fn)

    rd = sub.add_parser("render")
    rd.add_argument("--project", required=True)
    rd.add_argument("--aspect", choices=["16:9", "9:16", "1:1"], default=None,
                    help="輸出比例（置中裁切）；不給則維持素材原比例")
    rd.set_defaults(fn=cmd_render)

    tl = sub.add_parser("timeline")
    tl.add_argument("--project", required=True)
    tl.add_argument("--adaptive", action="store_true",
                    help="依 analysis.json 副歌段落做變長度切分（需先執行 analyze）")
    tl.add_argument("--chorus-sec", default=6, type=float,
                    help="副歌片段秒數（預設 6）")
    tl.set_defaults(fn=cmd_timeline)

    x = sub.add_parser("export")
    x.add_argument("--project", required=True)
    x.add_argument("--platform", required=True, choices=["runway", "kling"])
    x.set_defaults(fn=cmd_export)

    args = ap.parse_args()
    args.fn(args)


if __name__ == "__main__":
    main()
