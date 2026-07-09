#!/usr/bin/env python3
"""
AI MV Studio - 一鍵環境自我測試 (selftest.py)
================================================
自動執行完整流程驗證：
  1. 建立 TEST 專案 (26 秒 -> 3 支片段)
  2. 寫入測試歌詞
  3. 產生時間軸 + prompts
  4. 用 FFmpeg 生成 3 支假影片 + 1 首假歌曲
  5. 缺件檢查 (故意先缺一支，驗證檢查功能)
  6. 補齊後一鍵合成 final_mv.mp4 並驗收

全部通過 = 你的環境可以跑真實專案。
"""

import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
MVSTUDIO = HERE / "mvstudio.py"
PY = sys.executable

PASS, FAIL = "  [PASS]", "  [FAIL]"
results = []


def step(name, ok, detail=""):
    print(f"{PASS if ok else FAIL} {name}" + (f"  {detail}" if detail else ""))
    results.append(ok)
    if not ok:
        print("\n>>> 測試中止，請把上面的錯誤訊息貼給 Claude。")
        sys.exit(1)


def run(cmd, expect_fail=False):
    r = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    ok = (r.returncode != 0) if expect_fail else (r.returncode == 0)
    if not ok:
        print(r.stdout)
        print(r.stderr)
    return ok, r


def main():
    print("=" * 56)
    print(" AI MV Studio 環境自我測試")
    print("=" * 56)

    # 0. 前置檢查
    step("mvstudio.py 存在", MVSTUDIO.exists(), str(MVSTUDIO))
    ok, r = run(["ffmpeg", "-version"])
    step("FFmpeg 可用", ok, r.stdout.splitlines()[0] if ok else "")
    ok, r = run(["ffprobe", "-version"])
    step("FFprobe 可用", ok)

    proj = HERE / "Project_TEST"

    # 1. init
    ok, r = run([PY, str(MVSTUDIO), "init", "--root", str(HERE),
                 "--title", "TEST", "--duration", "26",
                 "--clip-sec", "10", "--force"])
    step("建立專案 (26s -> 3 clips)", ok and proj.exists())

    # 2. 歌詞
    lyrics = "突然想起你\n在這場雨裡\n不能說的愛\n還亮在心底\n霓虹慢慢落在玻璃窗\n像你眼裡閃過的慌張\n"
    (proj / "02_lyrics" / "lyrics.txt").write_text(lyrics, encoding="utf-8")
    step("寫入測試歌詞 (UTF-8)", True)

    # 3. timeline + prompts
    ok, _ = run([PY, str(MVSTUDIO), "timeline", "--project", str(proj)])
    step("產生時間軸 timeline.csv", ok and (proj / "00_project" / "timeline.csv").exists())
    ok, _ = run([PY, str(MVSTUDIO), "prompts", "--project", str(proj)])
    step("產生 Keyframe / Video prompts", ok and
         (proj / "00_project" / "keyframe_prompts.txt").exists())

    # 4. 假素材：先只做 01、03，故意缺 02
    vc = proj / "05_video_clips"
    specs = [("01.mp4", "testsrc2", 10), ("03.mp4", "smptebars", 6)]
    for name, src, dur in specs:
        ok, _ = run(["ffmpeg", "-y", "-loglevel", "error", "-f", "lavfi",
                     "-i", f"{src}=size=1280x720:rate=30:duration={dur}",
                     "-pix_fmt", "yuv420p", str(vc / name)])
        step(f"生成假影片 {name} ({dur}s)", ok)
    ok, _ = run(["ffmpeg", "-y", "-loglevel", "error", "-f", "lavfi",
                 "-i", "sine=frequency=440:duration=26",
                 "-c:a", "libmp3lame", str(proj / "01_audio" / "song.mp3")])
    step("生成假歌曲 song.mp3 (26s)", ok)

    # 5. 缺件檢查：應該抓到缺 02
    ok, r = run([PY, str(MVSTUDIO), "check", "--project", str(proj)])
    caught = ok and "[2]" in r.stdout
    step("缺件檢查抓到缺號 [2]", caught)

    # 6. render 在缺件時應該擋下 (Preflight)
    ok, _ = run([PY, str(MVSTUDIO), "render", "--project", str(proj)], expect_fail=True)
    step("Preflight 正確擋下缺件合成", ok)

    # 7. 補齊 02 後合成
    ok, _ = run(["ffmpeg", "-y", "-loglevel", "error", "-f", "lavfi",
                 "-i", "testsrc=size=1280x720:rate=30:duration=10",
                 "-pix_fmt", "yuv420p", str(vc / "02.mp4")])
    step("補齊假影片 02.mp4", ok)
    ok, r = run([PY, str(MVSTUDIO), "render", "--project", str(proj)])
    final = proj / "06_output" / "final_mv.mp4"
    step("一鍵合成 final_mv.mp4", ok and final.exists())
    step("長度驗收 (<0.2s)", "合格" in r.stdout)

    print("\n" + "=" * 56)
    print(f" 全部 {len(results)} 項測試通過！環境就緒，可以跑真實專案。")
    print(f" 測試成品: {final}")
    print(" (Project_TEST 資料夾可自行刪除)")
    print("=" * 56)


if __name__ == "__main__":
    try:
        main()
    except Exception as e:
        print(f"\n[FAIL] 未預期錯誤: {e}")
        sys.exit(1)
