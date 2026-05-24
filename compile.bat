@echo off
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /target:winexe /out:MusicScreenSaver.scr /r:System.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll /r:C:\Windows\System32\WinMetadata\Windows.Foundation.winmd /r:C:\Windows\System32\WinMetadata\Windows.Media.winmd /r:C:\Windows\System32\WinMetadata\Windows.Storage.winmd /r:C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Runtime.dll ScreenSaver.cs
if %ERRORLEVEL% NEQ 0 (
    echo *** COMPILATION FAILED! Error code: %ERRORLEVEL% ***
) else (
    echo *** COMPILATION SUCCESS ***
)
pause
