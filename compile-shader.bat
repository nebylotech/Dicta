@echo off
chcp 65001 >nul
setlocal enabledelayedexpansion
title DICTA - Compile Glow Shader

set "FXC="
for /f "delims=" %%f in ('dir /b /s "C:\Program Files (x86)\Windows Kits\10\bin\fxc.exe" 2^>nul') do (
  echo %%f | findstr /i /c:"\x64\fxc.exe" >nul
  if not errorlevel 1 if not defined FXC set "FXC=%%f"
)
if not defined FXC (
  echo [!] fxc.exe not found in Windows Kits.
  exit /b 1
)

"%FXC%" /nologo /T ps_3_0 /E GlowPS /Fo "%~dp0glow.ps" "%~dp0GlowShader.hlsl"
if errorlevel 1 (
  echo [!] Shader compilation failed.
  exit /b 1
)
echo [+] glow.ps updated.
