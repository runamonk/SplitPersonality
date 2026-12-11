dotnet publish src/SplitPersonality -c Release -r win-x64 --self-contained true -o C:\my.files\Tools\SplitPersonality
@rem The folder opener is Native AOT; Visual Studio's linker setup needs vswhere on PATH to find itself.
set "PATH=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer;%PATH%"
dotnet publish src/SplitPersonality.Opener -c Release -o .tmp\opener && copy /y .tmp\opener\SplitPersonalityOpen.exe C:\my.files\Tools\SplitPersonality\
