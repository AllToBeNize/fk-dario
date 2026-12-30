$ErrorActionPreference = 'Stop'
$folder = Join-Path $PSScriptRoot 'obj/desktop'
$file = Join-Path $folder 'novnc.tgz'
$pin = 'sha512-ucEJOx4T2avIRCleodk7YobZj5O2Ga2AeLfQ69A/yjG9HHba2+PDgwSkN3FttrmG+70ZGx21sElNFouK13RzyA=='
[void][IO.Directory]::CreateDirectory($folder)
if (-not (Test-Path -LiteralPath $file)) {
    Invoke-WebRequest -Uri 'https://registry.npmjs.org/@novnc/novnc/-/novnc-1.7.0.tgz' -OutFile $file -TimeoutSec 90 -UseBasicParsing
}
$hash = [Security.Cryptography.SHA512]::Create()
try {
    $actual = 'sha512-' + [Convert]::ToBase64String($hash.ComputeHash([IO.File]::ReadAllBytes($file)))
    if ($actual -cne $pin) { throw 'noVNC package checksum mismatch' }
} finally { $hash.Dispose() }
