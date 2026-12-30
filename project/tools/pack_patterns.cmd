@echo off
setlocal
if "%~1"=="" (
    echo Usage: pack_patterns.cmd ^<pattern-folder^> [--check]
    exit /b 2
)
set "source=%~f1"
pushd "%~dp0.." || exit /b 1
if not exist "..\codex_tmp\output" mkdir "..\codex_tmp\output"
set "pack=..\codex_tmp\output\PackPatterns.exe"
"%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe" /nologo /codepage:65001 /optimize+ /target:exe /out:"%pack%" tools\PatternJson.cs tools\PackPatterns.cs
if errorlevel 1 (
    popd
    exit /b 1
)
"%pack%" "%source%" %2
set "code=%errorlevel%"
popd
exit /b %code%
