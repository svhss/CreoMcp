# Publishes the MCP server for Claude Desktop without stopping the running one.
# Each publish goes to a new folder C:\CreoMcpServer\builds\<timestamp>, and the launcher C:\mcp\creo.bat is
# rewritten to start that build. Claude Desktop picks it up the next time it starts the creo server
# (restart Claude Desktop). Logs always go to C:\CreoMcpServer\logs. Old builds that are not in use are removed
# (the newest -Keep builds stay).
# Usage: powershell -File tools/publish.ps1 [-Root C:\CreoMcpServer] [-Launcher C:\mcp\creo.bat] [-WorkDir C:\CreoMcpWork]
#        [-CreoRoot 'C:\Program Files\PTC\Creo 12.4.0.0'] [-TemplateDirs 'dir1;dir2'] [-DrawingTemplate a4_drawing]
param(
    [string]$Root = 'C:\CreoMcpServer',
    [string]$Launcher = 'C:\mcp\creo.bat',
    [string]$WorkDir = 'C:\CreoMcpWork',
    [int]$Keep = 3,
    [string]$CreoRoot = 'C:\Program Files\PTC\Creo 12.4.0.0',
    # Template folders, separated by ';'. Default: PTC's. To use your own too, put your folder first.
    [string]$TemplateDirs = '',
    # new_drawing_from_template uses this one by default.
    [string]$DrawingTemplate = 'a4_drawing'
)
$ErrorActionPreference = 'Stop'
if (-not $TemplateDirs) { $TemplateDirs = Join-Path $CreoRoot 'Common Files\templates' }
$repo = Split-Path -Parent $PSScriptRoot
$builds = Join-Path $Root 'builds'
$out = Join-Path $builds (Get-Date -Format 'yyyyMMdd-HHmmss')
$logs = Join-Path $Root 'logs'

dotnet publish (Join-Path $repo 'src\CreoMcp.Host\CreoMcp.Host.csproj') -c Release -o $out --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
$exe = Join-Path $out 'CreoMcp.Host.exe'

$commit = (git -C $repo rev-parse --short HEAD 2>$null)
$bat = @"
@echo off
rem CreoMCP server (Creo Parametric 12.4 via VB API), written by tools\publish.ps1. Build of commit $commit.
"$exe" --workdir=$WorkDir --logdir=$logs "--TemplateDirs=$TemplateDirs" --DefaultDrawingTemplate=$DrawingTemplate
"@
New-Item -ItemType Directory -Force (Split-Path $Launcher) | Out-Null
Set-Content -Path $Launcher -Value $bat -Encoding ascii
Write-Host "Published to $exe"

# Your own start part from tools/make-start-part.ps1, when there is one, goes to the work folder's templates folder.
$tplDir = Join-Path $WorkDir 'templates'
New-Item -ItemType Directory -Force $tplDir | Out-Null
foreach ($t in Get-ChildItem (Join-Path $repo 'creo\templates') -Filter '*.prt' -ErrorAction SilentlyContinue) {
    $dest = Join-Path $tplDir $t.Name
    if (-not (Test-Path $dest) -or (Get-FileHash $dest).Hash -ne (Get-FileHash $t.FullName).Hash) {
        Copy-Item $t.FullName $dest -Force
        Write-Host "Template $($t.Name) -> $tplDir"
    }
}
# UDFs: the description files from creo/udf, and PTC's example hole UDF (not in the repo) from the Creo install.
$udfDir = Join-Path $WorkDir 'udf'
New-Item -ItemType Directory -Force $udfDir | Out-Null
foreach ($u in Get-ChildItem (Join-Path $repo 'creo\udf') -File) {
    $dest = Join-Path $udfDir $u.Name
    if (-not (Test-Path $dest) -or (Get-FileHash $dest).Hash -ne (Get-FileHash $u.FullName).Hash) {
        Copy-Item $u.FullName $dest -Force
        Write-Host "UDF file $($u.Name) -> $udfDir"
    }
}
$ptcUdf = Join-Path $CreoRoot 'Common Files\vbapi\vbapi_examples\models\hole_quadrant.gph'
if ((Test-Path $ptcUdf) -and -not (Test-Path (Join-Path $udfDir 'hole_quadrant.gph'))) {
    Copy-Item $ptcUdf $udfDir
    Write-Host "UDF hole_quadrant.gph (PTC example) -> $udfDir"
}
# Mapkeys for run_mapkey: only when the work folder has no mapkeys.pro yet (the user edits it there).
$mk = Join-Path $WorkDir 'mapkeys.pro'
if (-not (Test-Path $mk)) {
    Copy-Item (Join-Path $repo 'creo\mapkeys.pro') $mk
    Write-Host "mapkeys.pro -> $WorkDir"
}
Write-Host "Launcher $Launcher now starts this build. Restart Claude Desktop to use it."

# Remove old builds that are not running (a running build's exe is locked, so removal fails and it stays).
Get-ChildItem $builds -Directory | Sort-Object Name -Descending | Select-Object -Skip $Keep | ForEach-Object {
    try { Remove-Item $_.FullName -Recurse -Force -ErrorAction Stop; Write-Host "Removed old build $($_.Name)" }
    catch { Write-Host "Kept old build $($_.Name) (in use)" }
}
