$aa=$env:C2VR_BUILD_TOOLS
$ErrorActionPreference='Stop'
$h=$PSScriptRoot
Set-Location -LiteralPath $h
$vc="$aa\dll-rebuild\tools\vc"
$tools="$vc\bin\Hostx64\x64"
$sdk="$aa\dll-rebuild\tools\sdk"
$header="$sdk\Include\10.0.26100.0"
$env:INCLUDE="$vc\include;$header\ucrt;$header\um;$header\shared;$header\winrt"
$env:LIB="$vc\lib\x64;$sdk\ucrt\x64;$sdk\um\x64;$h\lib"
$env:PATH="$tools;$sdk\bin\10.0.26100.0\x64;$env:SystemRoot\System32;$env:SystemRoot;$h\lib"
$env:CL=$env:_CL_=$env:LINK=$env:_LINK_=$null
$env:TEMP=$env:TMP="$h\..\tmp"
$env:VSCMD_SKIP_SENDTELEMETRY='1'
& "$tools\cl.exe" /nologo /c /MT /O2 /D_CRT_SECURE_NO_WARNINGS /Foobj\VisorSurface.obj native\VisorSurface.cpp
if($LASTEXITCODE){throw 'visor surface'}
& "$tools\cl.exe" /nologo /EHsc /W4 /MT native\GrenadeMotionPowerTest.cpp /Feobj\Test.exe
if($LASTEXITCODE){throw 'helper compile'}
& .\obj\Test.exe
if($LASTEXITCODE){throw 'helper assertions'}
& "$tools\ml64.exe" /nologo /c /Foobj\Motion.obj native\Motion.asm
if($LASTEXITCODE){throw 'adapter'}
& "$tools\cl.exe" /nologo /MT /D_CRT_SECURE_NO_WARNINGS /DWIN64 /D_WIN64 /DNDEBUG /W2 /Od /Foobj\Scene.obj /Febin64\Crysis2VR-Campaign.exe "native\Main_min.cpp" obj\Motion.obj obj\VisorSurface.obj "$h\obj\Sight124.obj" "$h\obj\EngineAA.obj" /link /INCREMENTAL:NO "$h\NGX\nvsdk_ngx_s.lib" d3d11.lib d3dcompiler.lib dxgi.lib version.lib advapi32.lib ole32.lib kernel32.lib user32.lib shell32.lib gdi32.lib /HIGHENTROPYVA:NO /MACHINE:X64 /SUBSYSTEM:WINDOWS /MANIFEST:EMBED
if($LASTEXITCODE){throw "native"}
