@echo off
rem Quita MonitorBarra: lo cierra, elimina el arranque con Windows y borra su carpeta.
setlocal
set "DEST=%LOCALAPPDATA%\Programs\MonitorBarra"

taskkill /im MonitorBarra.exe /f >nul 2>&1
timeout /t 1 /nobreak >nul
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v MonitorBarra /f >nul 2>&1
if exist "%DEST%\MonitorBarra.exe" del /q "%DEST%\MonitorBarra.exe"
if exist "%DEST%" rmdir "%DEST%" 2>nul

echo MonitorBarra desinstalado.
endlocal
