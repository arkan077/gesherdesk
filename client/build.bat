@echo off
REM Builds a single GesherDesk.exe (no .NET install needed on target machines).
REM Requires the .NET 8 SDK: https://dotnet.microsoft.com/download/dotnet/8.0
dotnet publish "%~dp0GesherDesk.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "%~dp0publish"
echo.
echo Done: %~dp0publish\GesherDesk.exe
pause
