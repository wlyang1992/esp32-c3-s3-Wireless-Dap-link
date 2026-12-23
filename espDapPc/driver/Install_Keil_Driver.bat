@echo off
setlocal enabledelayedexpansion
title ESP32-C3 Wireless DAPLink - Universal Keil Driver Installer

:: Auto-elevate to Administrator (required when Keil is under C:\Program Files or C:\Keil_v5)
net session >nul 2>&1
if %errorlevel% neq 0 (
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b 0
)

echo ============================================================
echo   ESP32-C3 Wireless DAPLink - Keil MDK Driver Installer
echo ============================================================
echo.

:: Check if Keil uVision is running
:check_uv4
tasklist /FI "IMAGENAME eq UV4.exe" 2>nul | find /I "UV4.exe" >nul
if %errorlevel%==0 (
    echo [WARNING] Keil uVision ^(UV4.exe^) is currently running!
    echo           Please close Keil first so elaphureLink.dll can be updated.
    echo.
    set /p "RETRY=Close Keil and press Enter to continue ^(or Q to quit^): "
    if /I "!RETRY!"=="q" exit /b 1
    goto check_uv4
)

:: 1. Auto-detect Keil MDK from Registry (32-bit/64-bit HKLM & HKCU)
set "KEIL_DIR="
for %%K in (
    "HKLM\SOFTWARE\WOW6432Node\Keil\Products\MDK"
    "HKLM\SOFTWARE\Keil\Products\MDK"
    "HKCU\SOFTWARE\Keil\Products\MDK"
) do (
    if not defined KEIL_DIR (
        for /f "tokens=2,*" %%A in ('reg query %%~K /v Path 2^>nul ^| find /I "Path"') do (
            set "ARM_PATH=%%B"
            if "!ARM_PATH:~-1!"=="\" set "ARM_PATH=!ARM_PATH:~0,-1!"
            for %%I in ("!ARM_PATH!\..") do (
                if exist "%%~fI\TOOLS.INI" set "KEIL_DIR=%%~fI"
            )
        )
    )
)

:: 2. Fallback: scan common install paths across drives
if not defined KEIL_DIR (
    for %%D in (
        "C:\Keil_v5" "D:\Keil_v5" "E:\Keil_v5" "F:\Keil_v5" "G:\Keil_v5"
        "C:\Program Files\KEIL5" "C:\Program Files (x86)\Keil_v5"
    ) do (
        if not defined KEIL_DIR (
            if exist "%%~D\TOOLS.INI" set "KEIL_DIR=%%~D"
        )
    )
)

if defined KEIL_DIR (
    echo Detected Keil MDK directory: !KEIL_DIR!
    set /p "CONFIRM=Install/Update driver here? [Y=Yes / B=Browse another folder]: "
    if /I "!CONFIRM!"=="b" set "KEIL_DIR="
    if /I "!CONFIRM!"=="n" set "KEIL_DIR="
)

:: 3. GUI Folder Picker if not detected or user chose Browse
if not defined KEIL_DIR (
    echo Opening folder picker... Please select your Keil MDK root folder ^(containing TOOLS.INI^).
    for /f "usebackq delims=" %%F in (`powershell -NoProfile -STA -Command "Add-Type -AssemblyName System.Windows.Forms; $d = New-Object System.Windows.Forms.FolderBrowserDialog; $d.Description = 'Select Keil MDK root folder (containing TOOLS.INI)'; if ($d.ShowDialog() -eq 'OK') { Write-Output $d.SelectedPath }"`) do (
        set "KEIL_DIR=%%F"
    )
)

if not defined KEIL_DIR (
    echo [CANCELLED] No folder selected.
    pause
    exit /b 1
)

if not exist "!KEIL_DIR!\TOOLS.INI" (
    echo.
    echo [ERROR] TOOLS.INI not found in "!KEIL_DIR!".
    echo         Make sure you selected the Keil root directory ^(e.g. C:\Keil_v5^), not ARM\BIN.
    pause
    exit /b 1
)

:: Backup TOOLS.INI once before modifying
if not exist "!KEIL_DIR!\TOOLS.INI.bak" (
    copy /Y "!KEIL_DIR!\TOOLS.INI" "!KEIL_DIR!\TOOLS.INI.bak" >nul 2>&1
)

echo.
echo Installing patched elaphureLink.dll ^& elaphureRddi.dll to "!KEIL_DIR!" ...
"%~dp0DriverInstallHelper.exe" "!KEIL_DIR!"
if %errorlevel%==0 (
    echo.
    echo ============================================================
    echo   [OK] Keil driver installed / updated successfully!
    echo        Open Keil -> Options for Target -> Debug ->
    echo        Select "elaphureLink Debugger".
    echo ============================================================
) else (
    echo.
    echo [ERROR] Installation failed ^(code %errorlevel%^).
)
echo.
pause
