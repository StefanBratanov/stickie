@echo off
rem Builds Stickie.exe with the C# compiler that ships with Windows (.NET Framework 4.8).
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /out:Stickie.exe ^
  /win32icon:docs\stickie.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll Stickie.cs
