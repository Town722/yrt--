$ErrorActionPreference='Stop'
$env:PATH = "$env:WINDIR\System32;$env:WINDIR;$env:WINDIR\System32\Wbem;$env:PATH"
$root=Split-Path $PSScriptRoot
$r="$root\localization-v1\deploy\patrol-vision-nav"
$o="$root\_runtime\vision-nav-v1\third_party\opencv\opencv\build"
$t="$PSScriptRoot\Assets\Plugins\x86_64"
$b='D:\locbuild\forestBridgeV2'
New-Item -ItemType Directory -Force -Path $b | Out-Null
$vc='C:\Program Files\Microsoft Visual Studio\18\Insiders\VC\Auxiliary\Build\vcvars64.bat'
$command="call ""$vc"" >nul && cd /d $b && cl /nologo /LD /utf-8 /O2 /EHsc /MD /std:c++17 /I ""$r\include"" /I ""$o\include"" ""$PSScriptRoot\Native\Bridge.cpp"" ""$r\src\common.cpp"" ""$r\src\bev.cpp"" ""$r\src\road.cpp"" ""$r\src\junction.cpp"" /Fe:PatrolRoad.dll /link /LIBPATH:""$o\x64\vc16\lib"" opencv_world4100.lib"
& "$env:WINDIR\System32\cmd.exe" /c $command
if($LASTEXITCODE){throw 'build failed'}
Copy-Item "$b\PatrolRoad.dll","$o\x64\vc16\bin\opencv_world4100.dll" $t -Force
New-Item -ItemType Directory -Force -Path "$PSScriptRoot\Assets\StreamingAssets" | Out-Null
Copy-Item "$r\config\default.cfg" "$PSScriptRoot\Assets\StreamingAssets\default.cfg" -Force