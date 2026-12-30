@echo off
rem Builds with the compiler that ships with Windows: nothing to install. "build.bat test" also builds the tests (see test.sh).
setlocal
cd /d "%~dp0"
set NET=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set REFS=/r:"%NET%\WPF\PresentationFramework.dll" /r:"%NET%\WPF\PresentationCore.dll" /r:"%NET%\WPF\WindowsBase.dll" /r:"%NET%\System.Xaml.dll" /r:System.Web.Extensions.dll
set COMMON=/nologo /codepage:65001 /optimize+ /warnaserror+ %REFS% /resource:src\MainWindow.xaml,MainWindow.xaml /resource:src\logo.png,logo.png src\SaveFile.cs src\Settings.cs src\ShareCode.cs src\Game.cs src\App.cs
"%NET%\csc.exe" /target:winexe /out:"RL Profiles.exe" /win32icon:src\icon.ico /win32manifest:src\app.manifest %COMMON% || exit /b 1
if not "%1"=="test" exit /b 0
if not exist build mkdir build
"%NET%\csc.exe" /target:exe /main:RLProfils.Tests /out:build\tests.exe /r:"%NET%\WPF\UIAutomationProvider.dll" /r:"%NET%\WPF\UIAutomationTypes.dll" %COMMON% src\Tests.cs || exit /b 1
