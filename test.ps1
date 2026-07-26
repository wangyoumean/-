$ErrorActionPreference = 'Stop'

$compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $compiler)) {
    throw 'The built-in C# compiler was not found.'
}

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$testDirectory = Join-Path $env:TEMP 'MouseDebounceV2Tests'
$engineOutput = Join-Path $testDirectory 'MouseDebounceEngineTests.exe'
$lifecycleOutput = Join-Path $testDirectory 'HookServiceLifecycleTests.exe'
New-Item -ItemType Directory -Path $testDirectory -Force | Out-Null

& $compiler /nologo /warn:4 /warnaserror+ /checked+ /target:exe /optimize- `
    "/out:$engineOutput" /main:MouseDebounceTests.MouseDebounceEngineTests `
    (Join-Path $root 'MouseDebounceEngine.cs') `
    (Join-Path $root 'tests\MouseDebounceEngineTests.cs')
if ($LASTEXITCODE -ne 0) {
    throw "Engine test build failed with exit code $LASTEXITCODE"
}

& $engineOutput
if ($LASTEXITCODE -ne 0) {
    throw "Engine tests failed with exit code $LASTEXITCODE"
}

& $compiler /nologo /warn:4 /warnaserror+ /checked+ /target:exe /optimize- `
    /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
    "/out:$lifecycleOutput" /main:MouseDebounceTests.HookServiceLifecycleTests `
    (Join-Path $root 'MouseDebounceEngine.cs') `
    (Join-Path $root 'HookService.cs') `
    (Join-Path $root 'tests\HookServiceLifecycleTests.cs')
if ($LASTEXITCODE -ne 0) {
    throw "Lifecycle test build failed with exit code $LASTEXITCODE"
}

& $lifecycleOutput
if ($LASTEXITCODE -ne 0) {
    throw "Lifecycle tests failed with exit code $LASTEXITCODE"
}

Write-Host 'All MouseDebounceV2 tests passed.'
