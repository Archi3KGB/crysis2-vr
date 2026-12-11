param([string]$Name = "Crysis2VR-Campaign", [Parameter(Mandatory)][string]$Kit)
$ErrorActionPreference='Stop'
if (!(Test-Path -LiteralPath (Join-Path $Kit "bin\x86\amd64\cl.exe"))) { throw "Choose a compatible Windows Driver Kit root." }
$env:PATH="$kit\bin\x86\amd64;$kit\bin\x86;$env:PATH"
$env:INCLUDE="$kit\inc\crt;$kit\inc\api"
$env:LIB="$kit\lib\crt\amd64;$kit\lib\win7\amd64"
New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot 'build') -Force | Out-Null
Push-Location (Join-Path $PSScriptRoot 'build')
try {
    & cl.exe /nologo /c /EHsc /MD /DWIN64 /D_WIN64 /Folauncher.obj (Join-Path $PSScriptRoot 'native\Main_min.cpp')
    if ($LASTEXITCODE) { throw "Compiler exited with $LASTEXITCODE." }
    & link.exe /NOLOGO launcher.obj (Join-Path $PSScriptRoot 'native\hand.res') "/OUT:$Name.exe" kernel32.lib user32.lib shell32.lib gdi32.lib /MACHINE:X64 /SUBSYSTEM:WINDOWS /MANIFEST:NO
    if ($LASTEXITCODE) { throw "Linker exited with $LASTEXITCODE." }
} finally { Pop-Location }