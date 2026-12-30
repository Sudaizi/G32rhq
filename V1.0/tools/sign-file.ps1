# 用项目内的代码签名证书给指定 PE 文件签名；证书根由程序首次运行时加入当前用户受信任根。
param([Parameter(Mandatory = $true)][string]$Path)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$pfx = Join-Path $root "native\signing\FusionSign.pfx"
$cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($pfx, "fusiondesk")
$sig = Set-AuthenticodeSignature -FilePath $Path -Certificate $cert -HashAlgorithm SHA256
if (-not $sig.SignerCertificate) { throw "签名失败：$($sig.StatusMessage)" }
Get-Item $Path | Select-Object Name, Length