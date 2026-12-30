$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$testDirectory = Join-Path $root 'build\test'

if (-not (Test-Path -LiteralPath $csc)) {
    throw "csc.exe not found"
}

$existing = @(Get-Process -Name 'ruleTestA','ruleTestB','ruleTestC' -ErrorAction SilentlyContinue)
if ($existing.Count -gt 0) {
    throw "A test dummy process is already running; test aborted."
}

if (Test-Path -LiteralPath $testDirectory) {
    Remove-Item -LiteralPath $testDirectory -Recurse -Force
}

New-Item -ItemType Directory -Path $testDirectory -Force | Out-Null

$dummyOutput = Join-Path $testDirectory 'ruleTestA.exe'
$dummyArgs = @(
    '/nologo',
    '/target:winexe',
    '/platform:anycpu',
    ('/out:' + $dummyOutput),
    (Join-Path $root 'tests\DummyProcess.cs')
)
& $csc $dummyArgs
if ($LASTEXITCODE -ne 0) {
    throw "Dummy process build failed."
}

$testOutput = Join-Path $testDirectory 'selftest.exe'
$sources = @(
    (Join-Path $root 'src\NativeMethods.cs'),
    (Join-Path $root 'src\Logger.cs'),
    (Join-Path $root 'src\CustomProcesses.cs'),
    (Join-Path $root 'src\LimiterService.cs'),
    (Join-Path $root 'tests\Selftest.cs')
)
$testArgs = @(
    '/nologo',
    '/target:exe',
    '/platform:anycpu',
    '/codepage:65001',
    '/utf8output',
    '/r:System.dll',
    '/r:System.Core.dll',
    ('/out:' + $testOutput)
) + $sources

& $csc $testArgs
if ($LASTEXITCODE -ne 0) {
    throw "Selftest build failed."
}

& $testOutput
exit $LASTEXITCODE
