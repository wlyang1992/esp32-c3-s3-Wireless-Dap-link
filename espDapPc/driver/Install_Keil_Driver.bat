@echo off
setlocal enabledelayedexpansion
title ESP32-C3 Wireless DAPLink - Keil Driver Installer

echo ============================================================
echo   ESP32-C3 Wireless DAPLink - Keil MDK Driver Installer
echo ============================================================
echo.

:: Check if Keil uVision is running
tasklist /FI "IMAGENAME eq UV4.exe" 2>nul | find /I "UV4.exe" >nul
if %errorlevel%==0 (
    echo [WARNING] Keil uVision ^(UV4.exe^) is currently running!
    echo Please close Keil first so elaphureLink.dll can be updated.
    echo.
    pause
    exit /b 1
)

:: Auto-detect Keil MDK installation path from Registry
set "KEIL_DIR="
for /f "tokens=2,*" %%A in ('reg query "HKLM\SOFTWARE\WOW6432Node\Keil\Products\MDK" /v Path 2^>nul ^| find /I "Path"') do (
    set "ARM_PATH=%%B"
)
if defined ARM_PATH (
    if "!ARM_PATH:~-1!"=="\" set "ARM_PATH=!ARM_PATH:~0,-1!"
    for %%I in ("!ARM_PATH!\..") do set "KEIL_DIR=%%~fI"
)

if not defined KEIL_DIR (
    for %%D in ("C:\Keil_v5" "D:\Keil_v5" "E:\Keil_v5" "C:\Program Files\KEIL5") do (
        if exist "%%~D\TOOLS.INI" set "KEIL_DIR=%%~D"
    )
)

if defined KEIL_DIR (
    if exist "!KEIL_DIR!\TOOLS.INI" (
        echo Detected Keil MDK directory: !KEIL_DIR!
        set /p "CONFIRM=Install/Update driver here? [Y/n]: "
        if /I "!CONFIRM!"=="n" set "KEIL_DIR="
    ) else (
        set "KEIL_DIR="
    )
)

if not defined KEIL_DIR (
    echo Please enter your Keil MDK root directory ^(the folder containing TOOLS.INI^):
    echo Example: C:\Keil_v5
    set /p "KEIL_DIR=Keil Path: "
    set "KEIL_DIR=!KEIL_DIR:"=!"
)

if not exist "!KEIL_DIR!\TOOLS.INI" (
    echo.
    echo [ERROR] TOOLS.INI not found in "!KEIL_DIR!".
    pause
    exit /b 1
)

echo.
echo Installing elaphureLink.dll ^& elaphureRddi.dll to "!KEIL_DIR!" ...
"%~dp0DriverInstallHelper.exe" "!KEIL_DIR!"
if %errorlevel%==0 (
    echo.
    echo [OK] Keil driver installed/updated successfully!
    echo      You can now open Keil and select "elaphureLink Debugger".
) else (
    echo.
    echo [ERROR] Installation failed ^(code %errorlevel%^). Try running as Administrator.
)
echo.
pause
