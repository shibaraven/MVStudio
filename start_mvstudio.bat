@echo off
chcp 65001 >nul
title AI MV Studio Legacy Python CLI v0.05
cd /d "%~dp0"

if not exist "%~dp0mvstudio.py" (
    echo [FAIL] 找不到 mvstudio.py，請與本批次檔放同一資料夾。
    pause & exit /b 1
)

:menu
cls
echo ========================================================
echo  AI MV Studio - Legacy Python CLI        (資料夾: %CD%)
echo ========================================================
echo   最新 v0.7 WPF Composer/source trim 請使用:
echo   dotnet run --project src\MVStudio.App
echo --------------------------------------------------------
echo   [1] 建立新專案
echo   [2] 產生歌詞時間軸 timeline.csv
echo   [3] 產生 Keyframe / Video prompts
echo   [4] 素材缺件檢查
echo   [5] 一鍵合成 final_mv.mp4
echo   [6] 音訊分析 (BPM + 副歌偵測, 需 pip install numpy)
echo   [7] 自適應時間軸 (副歌自動切短片段, 需先執行 [6])
echo   [8] 批量重新命名素材
echo   [0] 離開
echo ========================================================
set /p CHOICE=請選擇: 

if "%CHOICE%"=="1" goto init
if "%CHOICE%"=="2" goto timeline
if "%CHOICE%"=="3" goto prompts
if "%CHOICE%"=="4" goto check
if "%CHOICE%"=="5" goto render
if "%CHOICE%"=="6" goto analyze
if "%CHOICE%"=="7" goto adaptive
if "%CHOICE%"=="8" goto rename
if "%CHOICE%"=="0" exit /b 0
goto menu

:init
echo.
set /p TITLE=歌曲名稱 (將建立 Project_名稱 資料夾): 
echo.
echo 可用風格: korean_drama_rain (韓劇雨夜) / city_pop / campus_memory
set /p STYLE=風格 [直接 Enter = korean_drama_rain]: 
if "%STYLE%"=="" set STYLE=korean_drama_rain
set /p CLIPSEC=每支片段秒數 [直接 Enter = 10]: 
if "%CLIPSEC%"=="" set CLIPSEC=10
echo.
echo 把 MP3/WAV 檔「拖曳」到這個視窗再按 Enter (會自動讀取長度並複製進專案)
echo (或直接按 Enter 改為手動輸入秒數)
set AUDIO=
set /p AUDIO=音訊檔: 
if "%AUDIO%"=="" goto init_manual
python mvstudio.py init --root . --title "%TITLE%" --audio %AUDIO% --clip-sec %CLIPSEC% --style %STYLE%
goto init_done

:init_manual
set /p DUR=歌曲長度秒數 (例 5:46 = 346): 
python mvstudio.py init --root . --title "%TITLE%" --duration %DUR% --clip-sec %CLIPSEC% --style %STYLE%

:init_done
echo.
echo 歌詞 (一行一句, UTF-8) 存成 Project_%TITLE%\02_lyrics\lyrics.txt 後執行 [2]
pause & goto menu

:timeline
call :pickproj
python mvstudio.py timeline --project "%PROJ%"
echo.
echo 提示: 可打開 %PROJ%\00_project\timeline.csv 填 scene 欄後再執行 [3]
pause & goto menu

:prompts
call :pickproj
python mvstudio.py prompts --project "%PROJ%"
pause & goto menu

:check
call :pickproj
python mvstudio.py check --project "%PROJ%"
pause & goto menu

:render
call :pickproj
python mvstudio.py render --project "%PROJ%"
pause & goto menu

:analyze
call :pickproj
python mvstudio.py analyze --project "%PROJ%"
pause & goto menu

:adaptive
call :pickproj
set /p CSEC=副歌片段秒數 [直接 Enter = 6]: 
if "%CSEC%"=="" set CSEC=6
python mvstudio.py timeline --project "%PROJ%" --adaptive --chorus-sec %CSEC%
echo.
echo 時間軸已更新為變長度切分，記得重新執行 [3] 產生 prompts
pause & goto menu

:rename
call :pickproj
python mvstudio.py rename --project "%PROJ%"
pause & goto menu

:pickproj
echo.
echo 現有專案:
dir /b /ad Project_* 2>nul
set /p PROJ=輸入專案資料夾名稱 (例 Project_突然想起你): 
exit /b
