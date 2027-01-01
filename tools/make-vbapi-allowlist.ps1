<#
.SYNOPSIS
    Builds src/CreoMcp.VbApi/vbapi-allowlist.json, the list of VB API members that vbapi_get may call (read only).

.DESCRIPTION
    Candidates come from the interop metadata (lib/Interop.pfcls.dll), not from Creo:
      allow  - readable properties and get-like methods (Get*, List*, Is*, Has*, Eval*, Compute*, Find*, Calc*, Query*)
               whose name has no action verb (Set, Create, Delete, Save, Export, Regenerate, Display, ...).
      review - candidates that need a person's decision: they return a model or window, take a file name or
               path, have Retrieve/Regenerate/Load/Open in the name, or read environment variables.
    Everything else is blocked. vbapi_get calls only members in allow or approved, and never those in denied.

    approved and denied are the manual decisions: move a member from review to approved (or put any member in
    denied) by editing the JSON. Running this script again keeps both lists.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools/make-vbapi-allowlist.ps1
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dll = Join-Path $root 'lib\Interop.pfcls.dll'
$out = Join-Path $root 'src\CreoMcp.VbApi\vbapi-allowlist.json'

$approved = @()
$denied = @()
if (Test-Path $out) {
    $old = Get-Content $out -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($old.approved) { $approved = @($old.approved) }
    if ($old.denied) { $denied = @($old.denied) }
}

$asm = [Reflection.Assembly]::LoadFrom($dll)
$getLike = '^(Get|List|Is|Has|Eval|Compute|Find|Calc|Query)'
$action = 'Set|Create|Delete|Erase|Save|Export|Import|Copy|Rename|Display|Activate|Run|Execute|Backup|Purge|Close|Add|Remove|Insert|Clear|Start|Stop|Write|Commit|Lock|Unlock|Refresh|Repaint|Select|Highlight|Show|Hide|Suppress|Resume|Reorder|Replace|Mark|Change|Update|Apply|Edit|Modify|Checkout|Checkin|Upload|Download|Register|Unregister|Send|Print|Plot'
$doubtName = 'Retrieve|Regenerate|Load|Open'
$modelTypes = @('IpfcModel', 'IpfcSolid', 'IpfcPart', 'IpfcAssembly', 'IpfcDrawing', 'IpfcModel2D', 'IpfcDrawingFormat',
    'IpfcReport', 'IpfcLayout', 'IpfcDiagram', 'IpfcSection2D', 'IpfcNotebook', 'IpfcMFG', 'IpfcWindow', 'CpfcModels', 'CpfcWindows')
# Callbacks, Windchill server and the connection itself are not objects to read from.
$skipTypes = 'Listener|Server|Workspace|AsyncConnection|ActionSource|Callback'

$allow = [ordered]@{}
$review = New-Object System.Collections.Generic.List[object]
$types = $asm.GetTypes() | Where-Object { $_.IsInterface -and $_.Name -like 'Ipfc*' -and $_.Name -notmatch $skipTypes } | Sort-Object Name

foreach ($t in $types) {
    $names = New-Object System.Collections.Generic.List[string]
    foreach ($p in $t.GetProperties() | Sort-Object Name) {
        if (-not $p.CanRead) { continue }
        $member = "$($t.Name).$($p.Name)"
        if ($modelTypes -contains $p.PropertyType.Name) { $review.Add([ordered]@{ member = $member; why = "returns a model or window ($($p.PropertyType.Name))" }); continue }
        $names.Add($p.Name)
    }
    foreach ($m in $t.GetMethods() | Where-Object { -not $_.IsSpecialName } | Sort-Object Name -Unique) {
        if ($m.Name -notmatch $getLike) { continue }
        $member = "$($t.Name).$($m.Name)"
        $why = $null
        if ($m.Name -match $doubtName) { $why = "name has $($Matches[0])" }
        elseif ($m.Name -match $action) { continue }
        elseif ($modelTypes -contains $m.ReturnType.Name) { $why = "returns a model or window ($($m.ReturnType.Name))" }
        elseif ($m.GetParameters() | Where-Object { $_.Name -match 'File|Path|Dir' }) { $why = 'takes a file name or path' }
        elseif ($m.Name -match 'Environment') { $why = 'reads environment variables (may hold secrets)' }
        if ($why) { $review.Add([ordered]@{ member = $member; why = $why }); continue }
        $names.Add($m.Name)
    }
    if ($names.Count -gt 0) { $allow[$t.Name] = @($names | Sort-Object -Unique) }
}

$doc = [ordered]@{
    about    = 'Members vbapi_get may call (read only). Made by tools/make-vbapi-allowlist.ps1 from lib/Interop.pfcls.dll; allow and review are regenerated, approved and denied are kept. Move a member from review to approved to allow it; put any member in denied to block it.'
    interop  = (Get-Item $dll).Length
    approved = @($approved | Sort-Object -Unique)
    denied   = @($denied | Sort-Object -Unique)
    review   = @($review | Sort-Object { $_.member })
    allow    = $allow
}
$json = $doc | ConvertTo-Json -Depth 5
[IO.File]::WriteAllText($out, $json + "`n", (New-Object Text.UTF8Encoding $false))
$count = ($allow.Values | ForEach-Object { $_.Count } | Measure-Object -Sum).Sum
"Wrote $out : $count allowed members in $($allow.Count) types, $($review.Count) for review, $($approved.Count) approved, $($denied.Count) denied."
