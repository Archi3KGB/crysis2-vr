param([switch]$Diagnostic,[switch]$DetailQA)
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
[void][IO.Directory]::CreateDirectory("$h\obj")
$fxc="$sdk\bin\10.0.26100.0\x64\fxc.exe"
& $fxc /nologo /T cs_5_0 /E Prepare /O3 /D QUALITY_MOTION=1 /Fh obj\QualityMotion.h /Vn codeQualityMotion src\EngineAA.hlsl
if($LASTEXITCODE){throw 'shader build failed'}
& $fxc /nologo /T cs_5_0 /E Prepare /O3 /Fo qa\original.cso src\EngineAA.hlsl
if($LASTEXITCODE -or (Get-FileHash qa\original.cso).Hash -ne (Get-FileHash "$aa\compiled\Prepare.cso").Hash){throw 'Unexpected stock shader'}
& $fxc /nologo /T ps_5_0 /E Composite /O3 /D QUALITY_DETAIL=1 /Fh obj\Detail.h /Vn codeDetail src\Composite.hlsl
if($LASTEXITCODE){throw 'detail compile'}
& $fxc /nologo /T cs_5_0 /E Prepare /O3 /D EYE_FLOW=1 /Fh obj\EyeFlow.h /Vn codeEyeFlow src\EngineAA.hlsl
if($LASTEXITCODE){throw 'eye flow compile'}
& $fxc /nologo /T cs_5_0 /E Prepare /O3 /D EYE_FLOW=1 /D QUALITY_MOTION=1 /Fh obj\QualityFlow.h /Vn codeQualityFlow src\EngineAA.hlsl
if($LASTEXITCODE){throw 'quality flow compile'}
& $fxc /nologo /T cs_5_0 /E Focus /O3 /Fh obj\Focus.h /Vn codeFocus src\Focus.hlsl
if($LASTEXITCODE){throw 'distance detail compile'}
& $fxc /nologo /T cs_5_0 /E Weight /O3 /Fh obj\Weight.h /Vn codeWeight src\Focus.hlsl
if($LASTEXITCODE){throw 'weight compile'}
& $fxc /nologo /T cs_5_0 /E Prepare /O3 /D EYE_FLOW=1 /D MATCH_METER=1 /Fh obj\MatchedAA.h /Vn codeMatchedAA src\EngineAA.hlsl
if($LASTEXITCODE){throw 'DLAA exposure compile'}
& $fxc /nologo /T cs_5_0 /E Prepare /O3 /D EYE_FLOW=1 /D QUALITY_MOTION=1 /D MATCH_METER=1 /Fh obj\MatchedQuality.h /Vn codeMatchedQuality src\EngineAA.hlsl
if($LASTEXITCODE){throw 'DLSS exposure compile'}
if($DetailQA){$env:CL='/DC2_DETAIL_QA'}
$entry='native\Main_min.cpp'
if($Diagnostic){
    $entry='native\Replay.cpp'
    $env:CL='/DFOCUS_DIAG'
    $key='if (!ReadCameraPos(pos)) continue;'
    $source=[IO.File]::ReadAllText("$h\native\Main_min.cpp")
    if($source.IndexOf($key) -lt 0 -or $source.IndexOf($key) -ne $source.LastIndexOf($key)){throw 'Unexpected camera trace code'}
    $hook=$key+"`n#ifdef FOCUS_DIAG`n"+'#include "../qa/Route.inl"'+"`n#endif`n"
    [IO.File]::WriteAllText("$h\$entry",$source.Replace($key,$hook))
}
& "$tools\cl.exe" /nologo /MT /D_CRT_SECURE_NO_WARNINGS /DWIN64 /D_WIN64 /DNDEBUG /W2 /O2 /EHsc /Iobj /INGX /c /Foobj\EngineAA.obj src\EngineAA.cpp
if($LASTEXITCODE){throw 'AA compile failed'}
& "$tools\cl.exe" /nologo /MT /D_CRT_SECURE_NO_WARNINGS /DWIN64 /D_WIN64 /DNDEBUG /W2 /Od /Foobj\Scene.obj /Febin64\Crysis2VR-Campaign.exe $entry "$h\obj\Sight124.obj" "$h\obj\EngineAA.obj" /link /INCREMENTAL:NO "$h\NGX\nvsdk_ngx_s.lib" d3d11.lib d3dcompiler.lib dxgi.lib version.lib advapi32.lib ole32.lib kernel32.lib user32.lib shell32.lib gdi32.lib /HIGHENTROPYVA:NO /MACHINE:X64 /SUBSYSTEM:WINDOWS /MANIFEST:EMBED
if($LASTEXITCODE){throw 'Native compile failed'}
(Get-FileHash bin64\Crysis2VR-Campaign.exe).Hash
