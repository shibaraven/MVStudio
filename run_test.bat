@echo off
chcp 65001 >nul
title AI MV Studio Legacy Python CLI - One-Click Test
cd /d "%~dp0"

echo ========================================================
echo  AI MV Studio Legacy Python CLI - 一鍵環境測試
echo  位置: %CD%
echo ========================================================
echo.

rem ---- 檢查 Python ----
where python >nul 2>nul
if errorlevel 1 (
    echo [FAIL] 找不到 Python！
    echo        請到 https://www.python.org 安裝 3.10 以上版本，
    echo        安裝時務必勾選 "Add Python to PATH"。
    echo.
    pause
    exit /b 1
)

rem ---- 檢查 FFmpeg ----
where ffmpeg >nul 2>nul
if errorlevel 1 (
    echo [FAIL] 找不到 FFmpeg！
    echo        請在 PowerShell 執行:  winget install ffmpeg
    echo        安裝完請關閉並重新開啟本視窗再試一次。
    echo.
    pause
    exit /b 1
)

rem ---- 檢查 mvstudio.py ----
if not exist "%~dp0mvstudio.py" (
    echo [FAIL] 本資料夾找不到 mvstudio.py！
    echo        請把 mvstudio.py 和本批次檔放在同一個資料夾。
    echo.
    pause
    exit /b 1
)

rem ---- 執行自我測試 ----
python "%~dp0selftest.py"
set RESULT=%errorlevel%

echo.
if %RESULT%==0 (
    echo ★ Legacy Python CLI 測試全部通過！
    echo   最新 v0.7 WPF Composer 請另外執行: dotnet run --project src\MVStudio.App
) else (
    echo ✗ 測試未通過，請把上面訊息截圖或複製給 Claude。
)
echo.
pause
exit /b %RESULT%
