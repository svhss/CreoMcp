# Builds creo/templates/start_part.prt from PTC's solid_part_mmks_abs.prt:
#   datum planes TOP, FRONT, RIGHT; csys CS0; units mmKs; parameters PART_NUMBER, DESCRIPTION, MATERIAL, DESIGNER
#   (empty strings); no other features.
# Needs a running Creo 12.4. Changes nothing on disk except the output folder; the PTC template file stays as it is.
# Usage: powershell -File tools/make-start-part.ps1 [-OutDir <repo>\creo\templates]
param(
    [string]$OutDir = (Join-Path $PSScriptRoot '..\creo\templates'),
    [string]$Source = 'C:\Program Files\PTC\Creo 12.4.0.0\Common Files\templates\solid_part_mmks_abs.prt'
)
$ErrorActionPreference = 'Stop'
$asm = [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot '..\lib\Interop.pfcls.dll'))
function E($type, $name) { [int][Enum]::Parse($asm.GetType("pfcls.$type"), $name) }

$OutDir = [IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force $OutDir | Out-Null
if (Get-ChildItem $OutDir -Filter 'start_part.prt*' -ErrorAction SilentlyContinue) { throw "start_part.prt already exists in $OutDir; delete it first." }
$srcName = [IO.Path]::GetFileName($Source)

$c = (New-Object -ComObject 'pfcls.pfcAsyncConnection').Connect('', '', '.', 10)
$s = $c.Session
$previousDir = $s.GetCurrentDirectory()
$tempDir = Join-Path ([IO.Path]::GetTempPath()) ("creomcp-start-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $tempDir | Out-Null
$m = $null
try {
    foreach ($n in $srcName, 'start_part.prt') { if ($s.GetModelFromFileName($n)) { throw "$n is already open in Creo; close it first." } }
    $d = (New-Object -ComObject 'pfcls.pfcModelDescriptor').CreateFromFileName($srcName)
    $d.Path = [IO.Path]::GetDirectoryName($Source) + '\'
    $opts = (New-Object -ComObject 'pfcls.pfcRetrieveModelOptions').Create(); $opts.AskUserAboutReps = $false
    $m = $s.RetrieveModelWithOpts($d, $opts) # RetrieveModel with a descriptor path throws XToolkitNotFound

    # Features: exactly three datum planes and one csys, which becomes CS0.
    $feats = $m.ListItems((E 'EpfcModelItemType' 'EpfcITEM_FEATURE'))
    $planes = @(); $csys = @()
    for ($i = 0; $i -lt $feats.Count; $i++) {
        $f = $feats.Item($i)
        switch ($f.FeatType) {
            (E 'EpfcFeatureType' 'EpfcFEATTYPE_DATUM_PLANE') { $planes += $f.GetName() }
            (E 'EpfcFeatureType' 'EpfcFEATTYPE_COORD_SYS') { $csys += $f }
            default { throw "Unexpected feature $($f.GetName()) (type $($f.FeatTypeName)) in $srcName." }
        }
    }
    if ((($planes | Sort-Object) -join ',') -ne 'FRONT,RIGHT,TOP' -or $csys.Count -ne 1) { throw "Expected datums FRONT, RIGHT, TOP and one csys; found $($planes -join ', ') and $($csys.Count) csys." }
    $csys[0].SetName('CS0')

    # Parameters: exactly PART_NUMBER, DESCRIPTION, MATERIAL, DESIGNER (user parameters; PTC_* system ones stay).
    $mi = New-Object -ComObject 'pfcls.MpfcModelItem'
    $empty = { $mi.CreateStringParamValue('') }
    $params = $m.ListParams()
    for ($i = $params.Count - 1; $i -ge 0; $i--) {
        $p = $params.Item($i)
        if ($p.Name -notlike 'PTC_*' -and $p.Name -notin 'PART_NUMBER', 'DESCRIPTION', 'MATERIAL', 'DESIGNER') { $p.Delete() }
    }
    foreach ($n in 'PART_NUMBER', 'DESCRIPTION', 'MATERIAL', 'DESIGNER') {
        $p = $m.GetParam($n)
        if ($p) { $p.Value = (& $empty) } else { $null = $m.CreateParam($n, (& $empty)) }
    }

    # Rename in session only (Creo renames files on disk too when they are in its working directory).
    $s.ChangeDirectory($tempDir)
    $m.Rename('start_part', $false)
    $s.ChangeDirectory($previousDir)

    $units = $m.GetPrincipalUnits().Name
    $m.Regenerate((New-Object -ComObject 'pfcls.pfcRegenInstructions').Create($false, $null, $null))
    $target = (New-Object -ComObject 'pfcls.pfcModelDescriptor').CreateFromFileName('start_part.prt')
    $target.Path = $OutDir + '\'
    $m.Backup($target)
    "units: $units; csys: $($csys[0].GetName()); datums: $($planes -join ', ')"
} finally {
    if ($s.GetCurrentDirectory().TrimEnd('\') -ne $previousDir.TrimEnd('\')) { $s.ChangeDirectory($previousDir) }
    if ($m) { try { $m.Erase() } catch { "erase: $($_.Exception.Message)" } }
    Remove-Item $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    $c.Disconnect(2)
}
# Backup writes start_part.prt.1; keep it without a version number in the repo.
$written = Get-ChildItem $OutDir -Filter 'start_part.prt.*' | Sort-Object Name | Select-Object -Last 1
Move-Item $written.FullName (Join-Path $OutDir 'start_part.prt')
Get-ChildItem $OutDir -Filter 'start_part.prt*' | ForEach-Object { "written: $($_.FullName) ($($_.Length) bytes)" }
