param(
    [switch]$TestBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path -LiteralPath $csc)) {
    throw "找不到 .NET Framework 4.x 编译器：$csc"
}

$outputDirectory = Join-Path $root 'build'
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null

$sources = @(Get-ChildItem -LiteralPath (Join-Path $root 'src') -Filter '*.cs' |
    Sort-Object Name |
    ForEach-Object { $_.FullName })

$references = @(
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll'
)

$common = @(
    '/nologo',
    '/target:winexe',
    '/platform:anycpu',
    '/optimize+',
    '/codepage:65001',
    '/utf8output',
    '/warn:4'
) + $references

if ($TestBuild) {
    $testDirectory = Join-Path $outputDirectory 'test'
    New-Item -ItemType Directory -Path $testDirectory -Force | Out-Null
    $output = Join-Path $testDirectory 'ProcessLimiter.Test.exe'
    & $csc @common "/out:$output" @sources
    if ($LASTEXITCODE -ne 0) {
        throw "编译失败，csc 退出码：$LASTEXITCODE"
    }

    Write-Host "已生成：$output"
    Get-Item -LiteralPath $output | Select-Object FullName, Length, LastWriteTime
}
else {
    $manifest = Join-Path $root 'src\app.manifest'
    $icon = Join-Path $root 'assets\app.ico'
    $output = Join-Path $outputDirectory 'ProcessLimiter.exe'

    & $csc @common "/win32manifest:$manifest" "/win32icon:$icon" "/out:$output" @sources
    if ($LASTEXITCODE -ne 0) {
        throw "编译失败，csc 退出码：$LASTEXITCODE"
    }

    Write-Host "已生成：$output"
    Get-Item -LiteralPath $output | Select-Object FullName, Length, LastWriteTime
}
