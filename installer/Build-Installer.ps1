[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Compiler,
    [Parameter(Mandatory)][string] $ReleaseRoot,
    [Parameter(Mandatory)][string] $GameSource,
    [Parameter(Mandatory)][string] $OutputDirectory,
    [ValidatePattern('^[\w.-]+$')][string] $OutputName = 'Crysis2VR-0.3.0-Setup',
    [switch] $DisposableInstall
)

$ErrorActionPreference = 'Stop'
$ReleaseRoot = (Resolve-Path -LiteralPath $ReleaseRoot).Path
$GameSource = (Resolve-Path -LiteralPath $GameSource).Path
$Compiler = (Resolve-Path -LiteralPath $Compiler).Path
$markerHash = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'profile-marker')).Hash
$files = [System.Collections.Generic.List[object]]::new()

function Add-File($Source, $Destination) {
    $files.Add([pscustomobject]@{
        Source = (Get-Item -LiteralPath $Source).FullName
        Destination = $Destination
    })
}

$groups = @(
    @{ Source = 'bridge'; Destination = 'bridge'; Recurse = $false },
    @{ Source = 'licenses'; Destination = 'licenses'; Recurse = $false },
    @{ Source = 'payload\gamecrysis2'; Destination = 'game\gamecrysis2'; Recurse = $true },
    @{ Source = 'runtime'; Destination = 'runtime'; Recurse = $true }
)
foreach ($group in $groups) {
    $sourceDirectory = Join-Path $ReleaseRoot $group.Source
    $groupFiles = @(Get-ChildItem -LiteralPath $sourceDirectory -File -Recurse:$group.Recurse)
    if (!$groupFiles.Count) { throw "No package files in $sourceDirectory" }
    foreach ($file in ($groupFiles | Sort-Object FullName)) {
        $relative = $file.FullName.Substring($sourceDirectory.Length + 1)
        Add-File $file.FullName (Join-Path $group.Destination $relative)
    }
}
Add-File (Join-Path $ReleaseRoot 'payload\Crysis2VR-Campaign.exe') 'game\Bin64\Crysis2VR-Campaign.exe'
$optionalDlss=Join-Path $ReleaseRoot 'payload\nvngx_dlss.dll'
if(Test-Path -LiteralPath $optionalDlss){Add-File $optionalDlss 'game\Bin64\nvngx_dlss.dll'}
foreach ($name in 'Play-Crysis2VR.dll', 'Play-Crysis2VR.deps.json', 'Play-Crysis2VR.runtimeconfig.json') {
    Add-File (Join-Path $ReleaseRoot $name) $name
}
# The published bootstrap comes from the baseline. Keep compatibility with the repository build layout.
$bootstrap = Join-Path $ReleaseRoot 'Play-Crysis2VR.exe'
if (!(Test-Path -LiteralPath $bootstrap)) { $bootstrap = Join-Path $PSScriptRoot 'Play-Crysis2VR.exe' }
Add-File $bootstrap 'Play-Crysis2VR.exe'
Add-File (Join-Path $PSScriptRoot 'Readme.txt') 'Readme.txt'
Add-File (Join-Path $PSScriptRoot 'art\Crysis2VR.ico') 'Crysis2VR.ico'

if (@($files | Group-Object Destination | Where-Object Count -gt 1).Count) {
    throw 'Two package files target the same destination.'
}

$output = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
$generated = Join-Path $output ($OutputName + '-compiler-input')
New-Item -ItemType Directory -Path $generated -Force | Out-Null
$filesInclude = Join-Path $generated 'payload-files.iss'
$manifestInclude = Join-Path $generated 'payload-manifest.iss'
$manifest = [System.Collections.Generic.List[string]]::new()
$manifest.Add('procedure LoadPayloadManifest;')
$manifest.Add('begin')
$manifest.Add("  SetArrayLength(Payload, $($files.Count));")
$entries = for ($index = 0; $index -lt $files.Count; $index++) {
    $entry = $files[$index]
    $source = Get-Item -LiteralPath $entry.Source
    $hash = (Get-FileHash -LiteralPath $entry.Source).Hash
    $name = Split-Path -Leaf $entry.Destination
    $folder = Split-Path -Parent $entry.Destination
    $destination = '{app}'
    if ($folder) { $destination += '\' + $folder }
    $pathLiteral = $entry.Destination.Replace("'", "''")
    $manifest.Add("  AddPayloadFile($index, '$pathLiteral', '$hash', $($source.Length));")
    'Source: "{0}"; DestDir: "{1}"; DestName: "{2}"; Flags: ignoreversion; Check: ShouldInstallPayload({3})' -f
        $entry.Source, $destination, $name, $index
}
$manifest.Add('end;')
Set-Content -LiteralPath $filesInclude -Value $entries -Encoding UTF8
Set-Content -LiteralPath $manifestInclude -Value $manifest -Encoding UTF8

$arguments = @(
    "/O$output", "/DOutputName=$OutputName", "/DProfileMarkerHash=$markerHash",
    "/DPayloadFiles=$filesInclude", "/DPayloadManifest=$manifestInclude"
)
foreach ($directory in 'Engine', 'gamecrysis2', 'patch') {
    $source = Join-Path $GameSource $directory
    $bytes = (Get-ChildItem -LiteralPath $source -Recurse -File | Measure-Object Length -Sum).Sum
    if (!$bytes) { throw "No original game files in $source" }
    $define = switch ($directory) { 'Engine' { 'EngineBytes' } 'gamecrysis2' { 'GameBytes' } 'patch' { 'PatchBytes' } }
    $arguments += "/D$define=$([long]$bytes)"
}
if ($DisposableInstall) { $arguments += '/DDisposableInstall' }
& $Compiler @arguments (Join-Path $PSScriptRoot 'Setup.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup exited with $LASTEXITCODE." }
