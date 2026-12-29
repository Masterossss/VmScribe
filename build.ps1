# Run after extracting the source next to the VmScribe folder. Requires .NET 10 SDK and MinGW-w64 UCRT x64.
param([string]$AppDir = (Join-Path $PSScriptRoot 'runtime'))
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$AppDir=(Resolve-Path -LiteralPath $AppDir).Path
$env:DOTNET_CLI_HOME=Join-Path $PSScriptRoot 'cli'
$deps='deps\lib\net10.0'
$native='deps\runtimes\win-x64\native'
New-Item -ItemType Directory -Force -Path $deps,$native | Out-Null
Copy-Item -LiteralPath (Join-Path $AppDir 'sherpa-onnx.dll') -Destination $deps
foreach($dll in 'sherpa-onnx-c-api.dll','onnxruntime.dll'){
    Copy-Item -LiteralPath (Join-Path $AppDir $dll) -Destination $native
}
g++ -O2 -std=c++17 -shared -static src/loop.cpp -o src/VmLoop.dll -lmmdevapi -lole32 -luuid
if($LASTEXITCODE -ne 0){throw 'C++ build failed'}
dotnet publish src -c Release -o bin --no-self-contained
if($LASTEXITCODE -ne 0){throw 'C# build failed'}
foreach($dir in 'model','licenses'){
    New-Item -ItemType Directory -Force -Path "bin\$dir" | Out-Null
    Get-ChildItem -LiteralPath (Join-Path $AppDir $dir) -File | Copy-Item -Destination "bin\$dir"
}
Write-Host 'Ready: bin\VmScribe.exe'
