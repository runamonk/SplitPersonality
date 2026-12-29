@echo off
setlocal
cd /d "%~dp0" || exit /b 1

echo Closing Split Personality...
rem Let SP save its tabs and ask about active jobs. An update can restart it on exit.
powershell.exe -NoProfile -NonInteractive -Command ^
    "$ErrorActionPreference = 'Stop';" ^
    "foreach ($pass in 1..2) {" ^
    "  Get-Process SplitPersonalityUpdater -ErrorAction SilentlyContinue | Wait-Process -Timeout 60;" ^
    "  $windows = Get-Process SplitPersonality -ErrorAction SilentlyContinue;" ^
    "  foreach ($app in $windows) { [void]$app.CloseMainWindow() }" ^
    "  foreach ($app in $windows) { if (!$app.WaitForExit(30000)) { throw 'Split Personality is still open. Publish cancelled.' } }" ^
    "}" ^
    "Get-Process SplitPersonalityOpen -ErrorAction SilentlyContinue | Stop-Process -Force -PassThru | Wait-Process -Timeout 10;" ^
    "if (Get-Process SplitPersonality,SplitPersonalityOpen,SplitPersonalityUpdater -ErrorAction SilentlyContinue) { throw 'Split Personality is still running. Publish cancelled.' }"
if errorlevel 1 exit /b 1

dotnet publish src/SplitPersonality -c Release -r win-x64 --self-contained true -o C:\my.files\Tools\SplitPersonality || exit /b 1
@rem The folder opener is Native AOT; Visual Studio's linker setup needs vswhere on PATH to find itself.
set "PATH=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer;%PATH%"
dotnet publish src/SplitPersonality.Opener -c Release -o .tmp\opener && copy /y .tmp\opener\SplitPersonalityOpen.exe C:\my.files\Tools\SplitPersonality\
