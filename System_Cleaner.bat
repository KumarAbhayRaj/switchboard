@echo off
setlocal EnableExtensions
title System Cleaner
color 0A

:: ============================================================
::  SETTINGS (edit if you want)
:: ============================================================
:: Installers in Downloads (.exe .msi .msix .appx) older than this many days get deleted.
:: Set to -1 to disable the Downloads cleanup completely.
set DL_AGE_DAYS=7
:: Seconds to wait on each question before it picks the default answer (No).
set ASK_TIMEOUT=15

:: ============================================================
::  App mode: Switchboard runs  System_Cleaner.bat /app SHADER DISM GPU
::  (each 1 or 0), already as admin, hidden, and reads the output.
:: ============================================================
set APP_MODE=0
if /i "%~1"=="/app" (
    set APP_MODE=1
    set "DO_SHADER=%~2"
    set "DO_DISM=%~3"
    set "DO_GPU=%~4"
)
if "%APP_MODE%"=="1" (
    if not "%DO_SHADER%"=="1" set DO_SHADER=0
    if not "%DO_DISM%"=="1" set DO_DISM=0
    if not "%DO_GPU%"=="1" set DO_GPU=0
)

:: ============================================================
::  Auto-elevate to Administrator (UAC prompt appears once)
:: ============================================================
fltmc >nul 2>&1
if %errorlevel% neq 0 (
    if "%APP_MODE%"=="1" (
        echo ERROR=Needs administrator rights.
        exit /b 1
    )
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)
if "%APP_MODE%"=="1" goto :run

cls
echo ============================================================
echo                    SYSTEM CLEANER
echo ============================================================
echo.
echo  Optional steps. Press Y or N.
echo  No answer in %ASK_TIMEOUT% seconds = N (skipped).
echo.
echo  Shader caches: frees space, but the first game after may stutter.
choice /c YN /t %ASK_TIMEOUT% /d N /m "  Delete shader caches"
if errorlevel 2 (set DO_SHADER=0) else (set DO_SHADER=1)
echo.
echo  Windows component cleanup: removes old update files. Takes 5 to 15 minutes.
choice /c YN /t %ASK_TIMEOUT% /d N /m "  Run component cleanup"
if errorlevel 2 (set DO_DISM=0) else (set DO_DISM=1)
echo.
echo  GPU refresh: all screens go black for a few seconds. Close games first.
choice /c YN /t %ASK_TIMEOUT% /d N /m "  Refresh graphics driver at the end"
if errorlevel 2 (set DO_GPU=0) else (set DO_GPU=1)

:run
cls
echo ============================================================
echo                    SYSTEM CLEANER  (running)
echo ============================================================
echo.

for /f %%A in ('powershell -NoProfile -Command "(Get-PSDrive $env:SystemDrive.Substring(0,1)).Free"') do set FREE_BEFORE=%%A

echo [1/12] Temp folders
call :CleanDir "%TEMP%" "User temp"
call :CleanDir "%LOCALAPPDATA%\Temp" "Local AppData temp"
call :CleanDir "%WINDIR%\Temp" "Windows temp"

echo [2/12] Prefetch
call :CleanDir "%WINDIR%\Prefetch" "Prefetch"

echo [3/12] Recent files and File Explorer history
set "RECENT=%APPDATA%\Microsoft\Windows\Recent"
del /f /q "%RECENT%\*" >nul 2>&1
echo   - Recent items
call :CleanDir "%RECENT%\CustomDestinations" "Jump lists (custom)"
:: Keep f01b4d95* = it holds your PINNED Quick Access folders
powershell -NoProfile -Command "Get-ChildItem -LiteralPath (Join-Path $env:APPDATA 'Microsoft\Windows\Recent\AutomaticDestinations') -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -notlike 'f01b4d95*' } | Remove-Item -Force -ErrorAction SilentlyContinue"
echo   - Jump lists (automatic)
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\TypedPaths" /f >nul 2>&1
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\RunMRU" /f >nul 2>&1
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\WordWheelQuery" /f >nul 2>&1
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\RecentDocs" /f >nul 2>&1
echo   - Address bar, Run box and search history

echo [4/12] Windows Update download cache
net stop wuauserv /y >nul 2>&1
net stop bits /y >nul 2>&1
call :CleanDir "%WINDIR%\SoftwareDistribution\Download" "Update cache"
net start bits >nul 2>&1
net start wuauserv >nul 2>&1

echo [5/12] Crash dumps and error reports
call :CleanDir "%LOCALAPPDATA%\CrashDumps" "Crash dumps"
call :CleanDir "%WINDIR%\Minidump" "Minidumps"
call :CleanDir "%ProgramData%\Microsoft\Windows\WER\ReportQueue" "Error report queue"
call :CleanDir "%ProgramData%\Microsoft\Windows\WER\ReportArchive" "Error report archive"

echo [6/12] Thumbnail cache, internet cache, delivery optimization
del /f /q "%LOCALAPPDATA%\Microsoft\Windows\Explorer\thumbcache_*.db" >nul 2>&1
echo   - Thumbnail cache
call :CleanDir "%LOCALAPPDATA%\Microsoft\Windows\INetCache" "Internet cache"
call :CleanDir "%WINDIR%\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache" "Delivery Optimization cache"

echo [7/12] Browser caches (only browsers that are closed)
powershell -NoProfile -Command "$b=@(@('Chrome','chrome','Google\Chrome\User Data'),@('Edge','msedge','Microsoft\Edge\User Data'),@('Brave','brave','BraveSoftware\Brave-Browser\User Data')); foreach($x in $b){ $root=Join-Path $env:LOCALAPPDATA $x[2]; if(-not(Test-Path $root)){continue}; if(Get-Process -Name $x[1] -ErrorAction SilentlyContinue){Write-Host ('  - '+$x[0]+' is open, skipped'); continue}; Write-Host ('  - '+$x[0]); Get-ChildItem $root -Directory -ErrorAction SilentlyContinue | Where-Object {$_.Name -eq 'Default' -or $_.Name -like 'Profile *'} | ForEach-Object { foreach($c in 'Cache','Code Cache','GPUCache','Service Worker\CacheStorage'){ $t=Join-Path $_.FullName $c; if(Test-Path $t){Remove-Item $t -Recurse -Force -ErrorAction SilentlyContinue} } } }"

echo [8/12] Old installers in Downloads
if "%DL_AGE_DAYS%"=="-1" (
    echo   Skipped by setting.
) else (
    powershell -NoProfile -Command "$d=$null; try{$d=(New-Object -ComObject Shell.Application).NameSpace('shell:Downloads').Self.Path}catch{}; if(-not $d){$d=Join-Path $env:USERPROFILE 'Downloads'}; $ext=@('.exe','.msi','.msix','.msixbundle','.appx','.appxbundle'); if(Test-Path $d){Get-ChildItem -LiteralPath $d -File -ErrorAction SilentlyContinue | Where-Object { $ext -contains $_.Extension.ToLower() -and $_.LastWriteTime -lt (Get-Date).AddDays(-%DL_AGE_DAYS%) } | ForEach-Object { Write-Host ('  Deleting ' + $_.Name); Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue }}"
)

echo [9/12] Recycle Bin, DNS cache
powershell -NoProfile -Command "Clear-RecycleBin -Force -ErrorAction SilentlyContinue" >nul 2>&1
ipconfig /flushdns >nul 2>&1
echo   Done.

echo [10/12] Shader caches
if "%DO_SHADER%"=="1" (
    call :CleanDir "%LOCALAPPDATA%\D3DSCache" "DirectX shader cache"
    call :CleanDir "%LOCALAPPDATA%\NVIDIA\DXCache" "NVIDIA DX cache"
    call :CleanDir "%LOCALAPPDATA%\NVIDIA\GLCache" "NVIDIA GL cache"
    call :CleanDir "%LOCALAPPDATA%\AMD\DxCache" "AMD DX cache"
) else (
    echo   Skipped.
)

echo [11/12] Windows component cleanup
if "%DO_DISM%"=="1" (
    echo   This takes a few minutes. Do not close the window.
    Dism /Online /Cleanup-Image /StartComponentCleanup
) else (
    echo   Skipped.
)

echo [12/12] Graphics driver refresh
if "%DO_GPU%"=="1" (
    echo   Screens may go black for a few seconds...
    powershell -NoProfile -Command "Get-PnpDevice -Class Display -Status OK -ErrorAction SilentlyContinue | ForEach-Object { pnputil /restart-device $_.InstanceId | Out-Null }"
) else (
    echo   Skipped.
)

for /f %%A in ('powershell -NoProfile -Command "(Get-PSDrive $env:SystemDrive.Substring(0,1)).Free"') do set FREE_AFTER=%%A
for /f %%A in ('powershell -NoProfile -Command "[math]::Round((%FREE_AFTER% - %FREE_BEFORE%)/1MB,1)"') do set FREED=%%A

echo.
echo ============================================================
echo   CLEANING COMPLETE
echo   Space freed on %SystemDrive% about %FREED% MB
echo   (Files in use by running programs were skipped safely.)
echo ============================================================
echo.
if "%APP_MODE%"=="1" (
    echo FREED_MB=%FREED%
    exit /b 0
)
echo This window closes in 15 seconds...
timeout /t 15 >nul
exit /b

:: ============================================================
::  Helper: delete everything INSIDE a folder, keep the folder.
::  Safety: refuses empty, relative, or drive-root paths.
:: ============================================================
:CleanDir
set "P=%~1"
if not defined P exit /b
if not "%P:~1,2%"==":\" exit /b
if "%P:~3%"=="" exit /b
if not exist "%~1\" exit /b
echo   - %~2
del /f /s /q "%~1\*" >nul 2>&1
for /d %%D in ("%~1\*") do rd /s /q "%%D" >nul 2>&1
exit /b
