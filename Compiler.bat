@echo off
chcp 65001 >nul
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo Le SDK .NET 10 n'est pas installe. Installe-le depuis https://dotnet.microsoft.com/download
  pause
  exit /b 1
)
echo Compilation du programme (la premiere fois, les bibliotheques sont telechargees)...
dotnet publish src\SLBot\SLBot.csproj -c Release -o app
if errorlevel 1 (
  echo.
  echo La compilation a echoue. Copie les lignes d'erreur ci-dessus pour obtenir de l'aide.
  pause
  exit /b 1
)
echo.
echo Compilation terminee : app\SLBot.exe
pause
