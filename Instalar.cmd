@echo off
rem Instala MonitorBarra para el usuario actual: lo copia a una carpeta permanente,
rem lo configura para arrancar con Windows y lo pone en marcha.
setlocal
set "DEST=%LOCALAPPDATA%\Programs\MonitorBarra"

rem El .exe no se distribuye en el repositorio: si no existe, se compila ahora.
if not exist "%~dp0MonitorBarra.exe" (
    echo Compilando MonitorBarra.exe...
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0compilar.ps1"
)
if not exist "%~dp0MonitorBarra.exe" (
    echo No se ha podido compilar MonitorBarra.exe. Ejecuta compilar.ps1 para ver el error.
    exit /b 1
)

taskkill /im MonitorBarra.exe /f >nul 2>&1
timeout /t 1 /nobreak >nul
if not exist "%DEST%" mkdir "%DEST%"
copy /y "%~dp0MonitorBarra.exe" "%DEST%\" >nul
if errorlevel 1 (
    echo No se ha podido copiar el programa a "%DEST%".
    exit /b 1
)

reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v MonitorBarra /t REG_SZ /d "\"%DEST%\MonitorBarra.exe\"" /f >nul
start "" "%DEST%\MonitorBarra.exe"

echo MonitorBarra instalado en "%DEST%" y configurado para iniciarse con Windows.
endlocal
