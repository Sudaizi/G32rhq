# 重新编译内嵌的原生载荷与隐藏工作进程，需要 x86_64-w64-mingw32-gcc 在 PATH 中。
param([string]$Compiler = "gcc", [string]$Windres = "")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if (-not $Windres) {
    $sibling = Join-Path (Split-Path (Get-Command $Compiler).Source) 'windres.exe'
    if (Test-Path -LiteralPath $sibling) { $Windres = $sibling } else { $Windres = 'windres' }
}

& $Windres --codepage=65001 -I $root -O res -o (Join-Path $root 'native\app.res') (Join-Path $root 'native\app.rc')
if ($LASTEXITCODE -ne 0) { throw "app.res 编译失败" }

& $Windres --codepage=65001 -O coff -o (Join-Path $root 'native\FusionWorker.res') (Join-Path $root 'native\FusionWorker.rc')
if ($LASTEXITCODE -ne 0) { throw "FusionWorker.res 编译失败" }

$common = @('-O2','-s','-nostdlib','-fno-builtin','-fno-stack-protector','-fno-asynchronous-unwind-tables',
            '-fno-ident','-ffunction-sections','-fdata-sections','-Wl,--gc-sections','-D_WIN32_WINNT=0x0601')

& $Compiler @common -shared '-Wl,--entry,DllMain' '-Wl,--subsystem,windows' '-Wl,--dynamicbase' '-Wl,--high-entropy-va' `
    -o (Join-Path $root 'Assets\FusionPayload.dll') (Join-Path $root 'native\FusionPayload.c') -lkernel32
if ($LASTEXITCODE -ne 0) { throw "FusionPayload.dll 编译失败" }

& $Compiler @common '-Wl,--entry,Entry' '-Wl,--subsystem,windows' `
    -o (Join-Path $root 'Assets\FusionWorker.exe') (Join-Path $root 'native\FusionWorker.c') (Join-Path $root 'native\FusionWorker.res') -lkernel32
if ($LASTEXITCODE -ne 0) { throw "FusionWorker.exe 编译失败" }

& (Join-Path $PSScriptRoot 'sign-file.ps1') (Join-Path $root 'Assets\FusionWorker.exe')

Get-Item (Join-Path $root 'Assets\FusionPayload.dll'), (Join-Path $root 'Assets\FusionWorker.exe') |
    Select-Object Name, Length
