@echo off
chcp 65001 >nul
cd /d "%~dp0"
if not exist "app\SLBot.exe" (
  echo Le programme n'est pas encore compile. Lancement de Compiler.bat...
  call Compiler.bat
  if not exist "app\SLBot.exe" (
    echo Le programme n'a pas pu etre compile.
    pause
    exit /b 1
  )
)
echo ============================================================
echo  Console de connexion : http://127.0.0.1:8765/
echo  Page admin de la base : http://127.0.0.1:8766/
echo ============================================================
echo Les deux pages s'ouvrent dans le navigateur. Ctrl+C dans cette fenetre arrete tout.
rem Lance la page admin en arriere-plan, dans cette meme fenetre.
start "" /b "app\SLBot.exe" --admin
rem Ouvre les deux pages quelques secondes plus tard, le temps qu'elles demarrent.
start "" /b cmd /c "ping -n 4 127.0.0.1 >nul & start http://127.0.0.1:8765/ & start http://127.0.0.1:8766/"
"app\SLBot.exe" --panneau
echo.
echo Les pages se sont arretees.
pause
