# Generates lib/Interop.pfcls.dll from the Creo VB API type library.
# `dotnet build` cannot resolve <COMReference> (MSB4803), so we reference a TlbImp-generated assembly.
# Re-run after a Creo update. Usage: powershell -File tools/gen-interop.ps1 [-CreoRoot <path>]
param(
    [string]$CreoRoot = 'C:\Program Files\PTC\Creo 12.4.0.0'
)
$ErrorActionPreference = 'Stop'

$typeLib = Join-Path $CreoRoot 'Common Files\x86e_win64\obj\pfclscom.exe'
if (-not (Test-Path $typeLib)) { throw "Type library host not found: $typeLib" }

$tlbimp = Get-ChildItem "${env:ProgramFiles(x86)}\Microsoft SDKs\Windows" -Recurse -Filter TlbImp.exe -ErrorAction SilentlyContinue |
    Where-Object { $_.DirectoryName -like '*\x64' } | Select-Object -First 1
if (-not $tlbimp) { throw 'TlbImp.exe (x64) not found. Install the .NET Framework 4.8 Developer Pack / Windows SDK.' }

$repo = Split-Path -Parent $PSScriptRoot
$libDir = Join-Path $repo 'lib'
New-Item -ItemType Directory -Force $libDir | Out-Null
$out = Join-Path $libDir 'Interop.pfcls.dll'

& $tlbimp.FullName $typeLib /out:$out /namespace:pfcls /silent
if ($LASTEXITCODE -ne 0) { throw "TlbImp failed with exit code $LASTEXITCODE" }
Write-Host "Wrote $out"
