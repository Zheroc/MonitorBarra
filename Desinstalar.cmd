@echo off
rem Quita MonitorBarra: lo cierra, elimina el arranque con Windows y borra su carpeta.
setlocal
set "DEST=%LOCALAPPDATA%\Programs\MonitorBarra"
set "SYS=%SystemRoot%\System32"

"%SYS%\taskkill.exe" /im MonitorBarra.exe /f >nul 2>&1
"%SYS%\timeout.exe" /t 1 /nobreak >nul
"%SYS%\reg.exe" delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v MonitorBarra /f >nul 2>&1
"%SYS%\reg.exe" delete "HKCU\Software\MonitorBarra" /f >nul 2>&1
if exist "%DEST%\MonitorBarra.exe" del /q "%DEST%\MonitorBarra.exe"
if exist "%DEST%" rmdir "%DEST%" 2>nul

echo MonitorBarra desinstalado.
endlocal
