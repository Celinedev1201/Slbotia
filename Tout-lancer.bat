@echo off
chcp 65001 >nul
cd /d "%~dp0"
rem Recompile a chaque lancement. Le panneau lance lui-meme la page admin (un seul mot de passe).
rem Le SDK .NET 10 est obligatoire.
dotnet --list-sdks 2>nul | findstr /b /c:"10." >nul
if errorlevel 1 (
  echo Le SDK .NET 10 n'est pas installe.
  echo Telecharge-le ici, puis relance ce fichier : https://dotnet.microsoft.com/download/dotnet/10.0
  pause
  exit /b 1
)
rem Premier lancement : cree les reglages vides, puis les ouvre pour les remplir.
if not exist "bots\bots.toml" (
  copy "bots\bots.exemple.toml" "bots\bots.toml" >nul
  echo Premier lancement : remplis la ligne proprietaire, enregistre, puis ferme le Bloc-notes.
  notepad "bots\bots.toml"
)
rem Signale une mise a jour, sans rien installer. Sans internet, continue.
powershell -NoProfile -ExecutionPolicy Bypass -File "outils\mise-a-jour.ps1" -Racine "%~dp0." -Verifier
echo Compilation du programme...
dotnet publish src\SLBot\SLBot.csproj -c Release -o app
if errorlevel 1 (
  echo La compilation a echoue. Copie les lignes d'erreur ci-dessus.
  pause
  exit /b 1
)
echo ============================================================
echo  Console de connexion : http://127.0.0.1:8765/
echo  Page admin de la base : http://127.0.0.1:8766/
echo ============================================================
echo Le panneau lance la page admin et ouvre les deux pages. Ctrl+C dans cette fenetre arrete tout.
"app\SLBot.exe" --panneau
echo.
echo Les pages se sont arretees.
pause
