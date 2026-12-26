@echo off
setlocal enabledelayedexpansion
chcp 65001 >nul
title DICTA - Dev Runner

for /F %%a in ('echo prompt $E ^| cmd') do set "ESC=%%a"
set "C_RESET=%ESC%[0m"
set "C_DIM=%ESC%[90m"
set "C_CYAN=%ESC%[96m"
set "C_GREEN=%ESC%[92m"
set "C_YELLOW=%ESC%[93m"
set "C_RED=%ESC%[91m"
set "C_BOLD=%ESC%[1m"

set "ROOT_DIR=%~dp0"
if "%ROOT_DIR:~-1%"=="\" set "ROOT_DIR=%ROOT_DIR:~0,-1%"
cd /d "%ROOT_DIR%"

set "DICTA_DEV=1"

echo.
echo %C_CYAN%%C_BOLD%  DICTA // DEV%C_RESET%
echo %C_DIM%  --------------------------------------------------%C_RESET%
echo   MODE : %C_CYAN%Development%C_RESET% %C_DIM%(debug UI + live logs)%C_RESET%
echo   HOST : %C_CYAN%Dicta.exe%C_RESET% %C_DIM%(WPF + Native 2D Overlay)%C_RESET%
echo   BIND : %C_CYAN%Hold Right Alt%C_RESET% %C_DIM%(push-to-talk) / Esc cancel%C_RESET%
echo %C_DIM%  --------------------------------------------------%C_RESET%
echo.

powershell -NoProfile -Command ^
  "$logPath = Join-Path $env:LOCALAPPDATA 'Dicta\app.log';" ^
  "if (-not (Test-Path (Split-Path $logPath))) { New-Item -ItemType Directory -Path (Split-Path $logPath) -Force | Out-Null };" ^
  "if (-not (Test-Path $logPath)) { New-Item -ItemType File -Path $logPath -Force | Out-Null };" ^
  "Write-Host '  [..] Building and launching Dicta...' -ForegroundColor Cyan;" ^
  "Write-Host '  --------------------------------------------------' -ForegroundColor DarkGray;" ^
  "Write-Host '';" ^
  "$offset = (Get-Item $logPath).Length;" ^
  "$proc = Start-Process -FilePath 'dotnet' -ArgumentList 'run','--project','Dicta.csproj' -PassThru -NoNewWindow;" ^
  "while (-not $proc.HasExited) {" ^
  "  Start-Sleep -Milliseconds 150;" ^
  "  $len = (Get-Item $logPath -ErrorAction SilentlyContinue).Length;" ^
  "  if ($len -lt $offset) { $offset = 0 };" ^
  "  if ($len -gt $offset) {" ^
  "    $fs = [System.IO.File]::Open($logPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite);" ^
  "    $fs.Seek($offset, [System.IO.SeekOrigin]::Begin) | Out-Null;" ^
  "    $sr = New-Object System.IO.StreamReader($fs, [System.Text.Encoding]::UTF8);" ^
  "    while (($line = $sr.ReadLine()) -ne $null) {" ^
  "      if ($line -match 'error|exception|failed|blocked|rejected') { Write-Host $line -ForegroundColor Red }" ^
  "      elseif ($line -match 'warn|timeout|cancel|retry') { Write-Host $line -ForegroundColor Yellow }" ^
  "      elseif ($line -match '\[Dev\]|\[Lifecycle\]|\[WebView\]|\[Hotkey\]|\[Whisper\]|\[Input\]|\[Audio\]') { Write-Host $line -ForegroundColor Cyan }" ^
  "      else { Write-Host $line -ForegroundColor DarkGray }" ^
  "    };" ^
  "    $offset = $fs.Position;" ^
  "    $sr.Dispose(); $fs.Dispose();" ^
  "  }" ^
  "};" ^
  "exit $proc.ExitCode"

set "EXIT_CODE=%errorlevel%"
echo.
echo %C_DIM%  --------------------------------------------------%C_RESET%
echo %C_YELLOW%  [--]%C_RESET% Dicta exited (code %EXIT_CODE%).
exit /b %EXIT_CODE%
