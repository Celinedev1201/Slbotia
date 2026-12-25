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
echo Page admin de la base : http://127.0.0.1:8766/
rem Ouvre le navigateur quelques secondes plus tard, le temps que la page demarre.
start "" /b cmd /c "ping -n 4 127.0.0.1 >nul & start http://127.0.0.1:8766/"
"app\SLBot.exe" --admin
echo.
echo La page admin s'est arretee.
pause
