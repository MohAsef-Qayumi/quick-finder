@echo off
rem Builds QuickFinder.exe with the C# compiler that ships with Windows (.NET Framework 4).
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /out:"%~dp0QuickFinder.exe" /win32icon:"%~dp0QuickFinder.ico" /resource:"%~dp0QuickFinder.ico",QuickFinder.ico /resource:"%~dp0icon-48.png",icon-48.png /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Data.dll /r:Microsoft.CSharp.dll /r:System.Core.dll "%~dp0QuickFinder.cs"
