param([string]$OutputDirectory = "build\Release")

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$outDir = if ([IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory } else { Join-Path $root $OutputDirectory }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$env:Path = [System.Environment]::GetEnvironmentVariable("Path", "Machine") + ";" + [System.Environment]::GetEnvironmentVariable("Path", "User")
$gpp = Get-Command g++ -ErrorAction SilentlyContinue
if (-not $gpp) {
    $gppCandidate = Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages\BrechtSanders.WinLibs*\mingw64\bin\g++.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($gppCandidate) {
        $env:Path = $gppCandidate.DirectoryName + ";" + $env:Path
        $gpp = $gppCandidate
    }
}
if (-not $gpp) {
    throw "g++.exe not found."
}

$dllPath = Join-Path $outDir "SolverCore.dll"
& g++ -std=c++20 -O2 -shared -static (Join-Path $root "SolverCore\SolverCore.cpp") -lwinhttp -o $dllPath
if ($LASTEXITCODE -ne 0) { throw "g++ build failed with code $LASTEXITCODE" }

$msbuild = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"
& $msbuild (Join-Path $root "YandexSolver\YandexSolver.csproj") /p:Configuration=Release /p:Platform=x64 "/p:OutputPath=$outDir\" "/p:NativeCorePath=$dllPath" /nologo /v:minimal
if ($LASTEXITCODE -ne 0) { throw "MSBuild failed with code $LASTEXITCODE" }

Write-Host "Built: $dllPath"
Write-Host "Built: $(Join-Path $outDir 'YandexSolver.exe')"
