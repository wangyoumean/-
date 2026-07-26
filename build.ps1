$ErrorActionPreference = 'Stop'

$compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $compiler)) {
    throw 'The built-in C# compiler was not found.'
}

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$output = Join-Path $root 'MouseDebounceV2.exe'
$sources = @(
    (Join-Path $root 'AssemblyInfo.cs')
    (Join-Path $root 'Program.cs')
    (Join-Path $root 'AppSettings.cs')
    (Join-Path $root 'MouseDebounceEngine.cs')
    (Join-Path $root 'HookService.cs')
    (Join-Path $root 'Ui.cs')
    (Join-Path $root 'MainForm.cs')
)

& $compiler /nologo /target:winexe /optimize+ /platform:anycpu `
    /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
    "/out:$output" $sources

if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE"
}

Write-Host 'Build completed: MouseDebounceV2.exe'
