@echo off
chcp 65001 >nul
cd /d "%~dp0"
rem Met a jour le programme. Ne touche jamais a tes bots ni a ta base.
rem Le script est lance depuis une copie, et la derniere ligne est lue en entier : ce fichier peut etre remplace.
copy /y "outils\mise-a-jour.ps1" "%TEMP%\slbot-mise-a-jour.ps1" >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%TEMP%\slbot-mise-a-jour.ps1" -Racine "%~dp0." & pause & exit /b
