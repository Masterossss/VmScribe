$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$progressPreference='SilentlyContinue'
$checks=Get-Content -Raw runtime-sha256.json | ConvertFrom-Json
$ver='1.13.5'
$base='https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/resolve/98590b7ed6443e77b714204da2757d75e1a642f4'
New-Item -ItemType Directory -Path runtime/model -Force | Out-Null
Copy-Item -Recurse -Path licenses -Destination runtime -Force
function Install-VerifiedFile($src,$dest){
    $filename=Split-Path $dest -Leaf
    if((Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash -ne $checks.$filename){throw "Hash mismatch: $filename"}
    Copy-Item -LiteralPath $src -Destination $dest -Force
}
foreach($pkg in 'org.k2fsa.sherpa.onnx','org.k2fsa.sherpa.onnx.runtime.win-x64'){
    Invoke-WebRequest -UseBasicParsing "https://api.nuget.org/v3-flatcontainer/$pkg/$ver/$pkg.$ver.nupkg" -OutFile "runtime/$pkg.zip"
    Expand-Archive "runtime/$pkg.zip" -DestinationPath "runtime/$pkg" -Force
}
Install-VerifiedFile 'runtime/org.k2fsa.sherpa.onnx/lib/net10.0/sherpa-onnx.dll' 'runtime/sherpa-onnx.dll'
foreach($name in 'sherpa-onnx-c-api.dll','onnxruntime.dll'){
    Install-VerifiedFile "runtime/org.k2fsa.sherpa.onnx.runtime.win-x64/runtimes/win-x64/native/$name" "runtime/$name"
}
$files=@{'encoder.onnx'='encoder-epoch-99-avg-1.int8.onnx';'decoder.onnx'='decoder-epoch-99-avg-1.onnx';'joiner.onnx'='joiner-epoch-99-avg-1.int8.onnx';'tokens.txt'='tokens.txt'}
foreach($key in $files.Keys){
    Invoke-WebRequest -UseBasicParsing "$base/$($files[$key])" -OutFile "runtime/$key.part"
    Install-VerifiedFile "runtime/$key.part" "runtime/model/$key"
}
