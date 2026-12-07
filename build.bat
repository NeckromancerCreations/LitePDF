@echo off
rem Builds LitePDF.exe with the C# compiler that ships inside Windows. No SDK needed.
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /out:LitePDF.exe /r:System.Drawing.dll /r:System.Windows.Forms.dll src\*.cs
if errorlevel 1 (echo Build failed.) else (echo Built LitePDF.exe)
pause
