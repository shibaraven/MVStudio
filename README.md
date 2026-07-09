# AI MV Studio v0.7 — Source Trim Visual Handles

AI MV Studio 是一個 C# .NET 8 WPF 工具，用來把一首歌作為底層時間軸，將影片與照片素材組合成 MV。V0.7 在 V0.6 橫向 Clip Handle 時間軸、V0.5 XFade、素材預覽、字幕/歌詞軌、照片 Ken Burns 運鏡與選取片段預覽基礎上，新增 **影片 Source Trim 視覺裁切把手**：可以設定原影片從第幾秒開始取、取到第幾秒，同時保留素材在歌曲時間軸上的位置與長度調整。

> 本包是 source code 版。請在 Windows + .NET 8 SDK 環境編譯執行。系統需要 FFmpeg / FFprobe；你電腦已有 FFmpeg 就可以直接使用。

---

## 啟動方式

```bat
dotnet build -c Release
dotnet run --project src\MVStudio.App
```

回歸測試：

```bat
dotnet run --project src\MVStudio.Tests -c Release
```

若要確認 FFmpeg：

```bat
ffmpeg -version
ffprobe -version
```

`mvstudio.py` / `start_mvstudio.bat` 是早期 Legacy Python CLI，仍可用來批次產生分鏡、prompts、音訊分析與原分段 `final_mv.mp4`，但不支援 v0.7 WPF Composer 的 `media_timeline.csv`、字幕軌或影片 source trim。最新剪輯流程請使用 WPF App。

---

## 主要工作流程

1. 到 **① 專案設定** 建立或開啟專案。
2. 選擇歌曲音訊檔：`.mp3 / .wav / .m4a / .aac / .flac / .ogg`。
3. 到 **⑥ MV剪輯時間軸**。
4. 按 **加入影片/照片...** 匯入素材。
5. 使用 V0.7 橫向時間軸調整素材：
   - 拖曳 Clip 中間：移動素材開始時間。
   - 拖曳左邊小把手：調整開始時間並縮短/拉長片段。
   - 拖曳右邊小把手：調整片段長度。
   - 一般拖曳吸附 0.5 秒；按住 Shift 拖曳可用 0.1 秒精度微調。
   - 影片素材可在表格或預覽播放器下方裁切條設定 `sourceIn / sourceOut`，指定原片從第幾秒取到第幾秒；`sourceOut = 0` 代表取到原片結尾。
6. 視需要套用：
   - Beat Sync 自動切點
   - XFade 0.5s
   - 淡入淡出 0.4s
   - 照片慢推近 / 慢拉遠 / 靜態
   - 字幕 / 歌詞軌
7. 按 **輸出 composer_mv.mp4** 產生成品。

---

## V0.7 主要功能

### 1. 橫向 Clip Handle 視覺時間軸

新增一條真正可操作的時間軸軌道：

- 以歌曲秒數為水平軸。
- 素材依 `Start` 和 `Duration` 顯示在時間軸上。
- 點選 Clip 會同步選取下方 DataGrid 素材列。
- 選取素材會以醒目外框顯示。

### 2. 滑鼠拖曳移動素材

拖曳 Clip 中間區域可改變素材開始時間：

- 往左拖：素材提前出現。
- 往右拖：素材延後出現。
- 不會讓開始時間小於 0 秒。
- 放開滑鼠後自動儲存 `media_timeline.csv`。

### 3. 左右拉伸片段長度

每個 Clip 左右有小把手：

- 左把手：改 `Start`，同時保持原本結束點附近，適合修剪片頭。
- 右把手：改 `Duration`，適合拉長/縮短素材。
- 最短片段長度保護為 0.1 秒。

### 4. 時間軸縮放

新增：

- **時間軸縮小**
- **時間軸放大**
- **時間軸適合歌曲**

可依歌曲長度調整時間軸比例，短歌可放大微調，長歌可縮小總覽。

### 5. 時間尺與歌曲結束線

時間軸新增：

- 秒數刻度
- `00:00` / `00:10` 等時間標籤
- 紅色歌曲結束線

這樣可以清楚看到素材畫面是否超過歌曲長度，或是否短於歌曲需要補黑畫面。

### 6. 影片 Source Trim

影片素材新增來源裁切欄位：

- `sourceIn`：原影片內部起點秒數。
- `sourceOut`：原影片內部終點秒數，填 `0` 代表取到原片結尾。
- 選取影片素材時，預覽播放器下方會顯示原片裁切條，可拖藍色/橘色把手調整 in/out。
- 可用快捷按鈕把目前播放位置設為 In/Out、清除裁切，或讓時間軸片段長度等於裁切長度。
- `Start / Duration` 仍控制素材在歌曲時間軸上的位置與長度。
- 若時間軸長度比來源裁切段更長，輸出時會循環該裁切段補滿片段長度。

---

## 既有 V0.5 功能仍保留

- XFade 交叉轉場
- DataGrid 拖曳排序
- 選取片段快速預覽
- 開始時間 ±0.5 秒微調
- Beat Sync 自動切點
- 波形圖產生
- 字幕 / 歌詞軌
- 字幕燒錄到 MV
- 照片 Ken Burns 動態運鏡

---

## media_timeline.csv 欄位

```csv
mediaNo,mediaType,start,duration,end,fitMode,fadeIn,fadeOut,motionMode,transitionMode,transitionSec,sourcePath,status,sourceIn,sourceOut
```

Source Trim 欄位追加在尾端；舊版 V0.2~V0.5 專案仍可載入，缺少欄位時會以 `sourceIn=0 / sourceOut=0` 處理。

---

## 輸出檔案

主要輸出：

```text
06_output/composer_mv.mp4
```

選取素材預覽：

```text
06_output/composer_preview_selected.mp4
```

字幕輸出：

```text
08_subtitles/subtitles.csv
08_subtitles/subtitles.srt
08_subtitles/subtitles.ass
```

音訊分析輸出：

```text
00_project/waveform.png
00_project/audio_energy.csv
00_project/beat_cuts.csv
```

---

## 目前限制

- 仍是單軌時間軸，不是多軌 NLE。
- Clip Handle 調整的是素材在歌曲時間軸上的 `Start / Duration`；影片內部 `sourceIn / sourceOut` 可在表格或預覽播放器下方裁切條編輯。
- 預覽輸出是檔案式 preview，不是即時渲染播放器。
- XFade 適合連續排列素材；若中間有空白段，系統會補黑畫面。

---

## 建議下一版 V0.8

1. 多軌：主畫面軌、疊圖軌、Logo 軌、歌詞軌。
2. 即時 preview scrubber：拖播放頭查看該秒畫面。
3. Source trim 鍵盤快捷鍵：用快捷鍵將目前播放位置設為 in/out。
4. Proxy preview：先產生低解析 720p 快速預覽，再輸出 1080p/4K 正式版。
5. 專案素材管理器：顯示未使用素材、缺檔素材、可批量清理。
