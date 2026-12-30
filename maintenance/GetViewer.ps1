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

function Get-TerminalPackage($name,$url,$integrity) {
    $path = Join-Path $folder "$name.tgz"
    if (!(Test-Path -LiteralPath $path)) {
        Invoke-WebRequest -Uri $url -OutFile $path -TimeoutSec 90 -UseBasicParsing
    }
    $digest = [Security.Cryptography.SHA512]::Create()
    try {
        if ([Convert]::ToBase64String($digest.ComputeHash([IO.File]::ReadAllBytes($path))) -cne $integrity) {
            throw "$name checksum mismatch"
        }
    } finally { $digest.Dispose() }
}
Get-TerminalPackage xterm 'https://registry.npmjs.org/@xterm/xterm/-/xterm-6.0.0.tgz' 'TQwDdQGtwwDt+2cgKDLn0IRaSxYu1tSUjgKarSDkUM0ZNiSRXFpjxEsvc/Zgc5kq5omJ+V0a8/kIM2WD3sMOYg=='
Get-TerminalPackage fit 'https://registry.npmjs.org/@xterm/addon-fit/-/addon-fit-0.11.0.tgz' 'jYcgT6xtVYhnhgxh3QgYDnnNMYTcf8ElbxxFzX0IZo+vabQqSPAjC3c1wJrKB5E19VwQei89QCiZZP86DCPF7g=='
