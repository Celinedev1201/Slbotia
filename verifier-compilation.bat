@echo off
chcp 65001 >nul
cd /d "%~dp0"
rem Verifie que le programme compile, sans rien lancer ni arreter.
rem Compile dans un dossier temporaire : le dossier app\ (utilise par Tout-lancer.bat) n'est pas touche.
echo Verification de la compilation (rien n'est lance)...
dotnet build src\SLBot\SLBot.csproj -c Release -o "%TEMP%\slbot-verification"
if errorlevel 1 (
  echo.
  echo La compilation a ECHOUE. Copie les lignes "error" ci-dessus et envoie-les.
  pause
  exit /b 1
)
echo.
echo Compilation propre : tu peux lancer Tout-lancer.bat.
pause
