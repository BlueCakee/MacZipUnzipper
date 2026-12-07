param(
    [string]$OutExe = ""
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$sourceFile = Join-Path $scriptDir "Program.cs"

if ([string]::IsNullOrWhiteSpace($OutExe)) {
    $distDir = Join-Path $scriptDir "dist"
    if (-not (Test-Path $distDir)) {
        New-Item -ItemType Directory -Path $distDir | Out-Null
    }
    $OutExe = Join-Path $distDir "MacZip解压工具.exe"
} else {
    $outParent = Split-Path -Parent $OutExe
    if ($outParent -and -not (Test-Path $outParent)) {
        New-Item -ItemType Directory -Path $outParent | Out-Null
    }
}

$fwDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $fwDir "csc.exe"

if (-not (Test-Path $csc)) {
    throw "未找到 .NET Framework 4.x 编译器: $csc"
}

& $csc `
    /nologo `
    /target:winexe `
    /optimize+ `
    /platform:anycpu `
    /codepage:65001 `
    /utf8output `
    "/out:$OutExe" `
    "/r:$fwDir\System.Windows.Forms.dll" `
    "/r:$fwDir\System.Drawing.dll" `
    "/r:$fwDir\System.IO.Compression.dll" `
    "/r:$fwDir\System.IO.Compression.FileSystem.dll" `
    $sourceFile

if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$info = Get-Item $OutExe
Write-Output ("Build succeeded: {0} ({1:N1} KB)" -f $info.FullName, ($info.Length / 1KB))
