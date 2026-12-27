@echo off
:: Builds Switchboard.exe with the C# compiler that ships with Windows. Nothing to install.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /win32icon:src\app.ico /out:Switchboard.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll /r:Microsoft.VisualBasic.dll /resource:System_Cleaner.bat,System_Cleaner.bat src\Switchboard.cs
if %errorlevel% neq 0 (
    echo Build failed.
    pause
    exit /b 1
)
echo Built Switchboard.exe
