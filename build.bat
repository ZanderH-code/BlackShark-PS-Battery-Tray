@echo off
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo Error: .NET Framework 4.0 csc.exe not found at %CSC%
    pause
    exit /b 1
)
"%CSC%" /nologo /target:winexe /optimize /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Microsoft.CSharp.dll /out:BlackSharkBattery.exe BlackSharkBattery.cs
if %errorlevel% equ 0 (
    echo Build succeeded: BlackSharkBattery.exe
) else (
    echo Build failed!
)
pause
