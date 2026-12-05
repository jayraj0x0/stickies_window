@echo off
rem Builds Stickies_Window.exe with the C# compiler that comes with Windows.
rem Nothing to install. Double-click this file.

set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" set FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319
set CSC=%FW%\csc.exe
if not exist "%CSC%" (
  echo Could not find csc.exe. .NET Framework 4.8 is required.
  pause
  exit /b 1
)

rem Close any running copy so the .exe can be replaced
taskkill /im Stickies_Window.exe /f >nul 2>&1
timeout /t 1 /nobreak >nul

cd /d "%~dp0"

rem Reading the address bar of a browser (screenshot sources) needs the UI Automation libraries that come
rem with Windows. They live in the .NET assembly cache. Build with them first. If that doesn't work, show
rem why and build again without that one feature.
set GAC=%WINDIR%\Microsoft.NET\assembly\GAC_MSIL
set GACVER=v4.0_4.0.0.0__31bf3856ad364e35
set UIA1=%GAC%\UIAutomationClient\%GACVER%\UIAutomationClient.dll
set UIA2=%GAC%\UIAutomationTypes\%GACVER%\UIAutomationTypes.dll
set WBASE=%GAC%\WindowsBase\%GACVER%\WindowsBase.dll
if not exist "%UIA1%" set UIA1=%FW%\WPF\UIAutomationClient.dll
if not exist "%UIA2%" set UIA2=%FW%\WPF\UIAutomationTypes.dll
if not exist "%WBASE%" set WBASE=%FW%\WindowsBase.dll
set UIALOG=%TEMP%\stickies_build_uia.txt

"%CSC%" /nologo /target:winexe /optimize+ /define:UIA /out:Stickies_Window.exe ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll ^
  /r:System.Windows.Forms.dll /r:System.Xml.dll ^
  /r:"%WBASE%" /r:"%UIA1%" /r:"%UIA2%" ^
  src\*.cs > "%UIALOG%" 2>&1
if not errorlevel 1 goto done_with_uia

echo.
echo Could not build with the UI Automation libraries. The compiler said:
echo ----------------------------------------------------------------
type "%UIALOG%"
echo ----------------------------------------------------------------
echo (This is saved in %UIALOG%)
echo.
echo Building again without reading browser addresses...
"%CSC%" /nologo /target:winexe /optimize+ /out:Stickies_Window.exe ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll ^
  /r:System.Windows.Forms.dll /r:System.Xml.dll ^
  src\*.cs
if errorlevel 1 goto failed
echo.
echo Done: Stickies_Window.exe  (WITHOUT reading browser addresses)
goto end

:done_with_uia
echo.
echo Done: Stickies_Window.exe
goto end

:failed
echo.
echo Build failed. See the errors above.

:end
pause
