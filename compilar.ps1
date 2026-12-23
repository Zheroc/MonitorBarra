# Compila MonitorBarra.exe con el compilador de C# que trae Windows (.NET Framework 4.x).
# No hace falta instalar Visual Studio ni el SDK de .NET.
# /codepage:65001 = el fuente esta en UTF-8 (tiene tildes y simbolos como el de grados).
$ErrorActionPreference = 'Stop'
$fw  = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$wpf = Join-Path $fw 'WPF'
$src = Join-Path $PSScriptRoot 'MonitorBarra.cs'
$out = Join-Path $PSScriptRoot 'MonitorBarra.exe'

& (Join-Path $fw 'csc.exe') /nologo /target:winexe /platform:x64 /optimize+ /warn:4 /codepage:65001 `
    "/out:$out" `
    "/r:$wpf\PresentationFramework.dll" "/r:$wpf\PresentationCore.dll" "/r:$wpf\WindowsBase.dll" `
    "/r:$fw\System.Xaml.dll" `
    $src
if ($LASTEXITCODE -ne 0) { throw "La compilacion ha fallado (codigo $LASTEXITCODE)." }
"Compilado: $out"
