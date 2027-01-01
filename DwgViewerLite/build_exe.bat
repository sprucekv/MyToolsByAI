@echo off
chcp 65001 >nul
echo ============================================
echo  Sestavuji samostatny DwgViewer.exe v5 (Win11)
echo ============================================
echo.

where dotnet >nul 2>&1
if %errorlevel% neq 0 (
    echo CHYBA: .NET 8 SDK nebylo nalezeno.
    echo Stahnete ho z: https://dotnet.microsoft.com/download/dotnet/8.0
    pause
    exit /b 1
)

dotnet publish DwgViewer.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish

if %errorlevel% neq 0 (
    echo.
    echo Sestaveni selhalo. Zkontrolujte vypis vyse.
    pause
    exit /b 1
)

echo.
echo HOTOVO! Samostatny soubor najdete zde:
echo %cd%\publish\DwgViewer.exe
echo.
pause
