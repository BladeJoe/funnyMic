@echo off
rem Uses the C# compiler that ships with Windows. Nothing to install.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /platform:x64 /target:winexe /out:FunnyMic.exe /resource:..\filters.txt,filters.txt App.cs Games.cs Preview.cs Battle.cs Audio.cs Dsp.cs Voice.cs
