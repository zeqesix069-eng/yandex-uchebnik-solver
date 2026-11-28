param([switch]$Ui)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root ("build\checks-" + [Guid]::NewGuid().ToString("N"))
& (Join-Path $root "build.ps1") -OutputDirectory $out
if ($LASTEXITCODE -ne 0) { throw "Application build failed." }

& g++ -std=c++20 -O0 -static (Join-Path $PSScriptRoot "SolverCoreTests.cpp") -lwinhttp -o (Join-Path $out "SolverCoreTests.exe")
if ($LASTEXITCODE -ne 0) { throw "Native check compilation failed." }
& (Join-Path $out "SolverCoreTests.exe")
if ($LASTEXITCODE -ne 0) { throw "Native checks failed." }

$framework = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
$compiler = Join-Path $framework "csc.exe"
$assembly = Join-Path $out "YandexSolver.exe"
& $compiler /nologo /target:exe /platform:x64 "/out:$out\SolverChecks.exe" "/reference:$assembly" /reference:System.Web.Extensions.dll /reference:System.Net.Http.dll (Join-Path $PSScriptRoot "SolverChecks.cs") (Join-Path $root "YandexSolver\ActionPlan.cs") (Join-Path $root "YandexSolver\ApiDiagnostic.cs") (Join-Path $root "YandexSolver\ReleaseClient.cs") (Join-Path $root "YandexSolver\AssemblyInfo.cs")
if ($LASTEXITCODE -ne 0) { throw "Managed check compilation failed." }
& (Join-Path $out "SolverChecks.exe")
if ($LASTEXITCODE -ne 0) { throw "Managed checks failed." }
& python (Join-Path $PSScriptRoot "ApiChecks.py") (Join-Path $out "SolverCore.dll")
if ($LASTEXITCODE -ne 0) { throw "HTTP checks failed." }

if ($Ui) {
    $browser = @(
        (Join-Path ${env:ProgramFiles(x86)} "Microsoft\Edge\Application\msedge.exe"),
        (Join-Path $env:ProgramFiles "Google\Chrome\Application\chrome.exe")
    ) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $browser) { throw "Edge or Chrome is required for UI checks." }
    $wpf = Join-Path $framework "WPF"
    & $compiler /nologo /target:exe /platform:x64 "/out:$out\edutools-ui-checks.exe" "/reference:$assembly" "/reference:$wpf\PresentationFramework.dll" "/reference:$wpf\PresentationCore.dll" "/reference:$wpf\WindowsBase.dll" /reference:System.Xaml.dll /reference:System.Web.Extensions.dll (Join-Path $PSScriptRoot "UiChecks.cs") (Join-Path $PSScriptRoot "DragChecks.cs") (Join-Path $PSScriptRoot "HighlightChecks.cs") (Join-Path $PSScriptRoot "ImageChoiceChecks.cs")
    if ($LASTEXITCODE -ne 0) { throw "UI check compilation failed." }
    & python (Join-Path $PSScriptRoot "UiServer.py") $browser $out
    if ($LASTEXITCODE -ne 0) { throw "WPF or CDP checks failed." }
}
