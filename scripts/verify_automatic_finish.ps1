<#
.SYNOPSIS
    Runs isolated WinForms automatic-finish checks with a fake ESM/LM API and virtual clock.
.DESCRIPTION
    Default scenario all runs AT-01..AT-28. AT-16 (persistent HTTP 500/2035 until the
    180-second budget expires) is always included in all. Use -Scenario AT-13..AT-28
    to run one check in isolation. -Json emits one JSON line per PASS/FAIL and one
    metrics line per completed check with actual POST counts (separately from method
    call counts), POST time and count by KKT, virtual time and LM states by target
    address.
.PARAMETER Configuration
    Build configuration used for the temporary check executable (default Release).
.PARAMETER Build
    Rebuild the Legacy WinForms project before copying it into the temporary folder.
.PARAMETER Scenario
    all (default) or an individual check from AT-01 to AT-28.
.PARAMETER Targets
    Comma-separated target counts for AT-09 and AT-14 (default 2,5,10).
.PARAMETER ReadyAfter
    Seconds after its own first check when a target becomes ready in AT-09 (default 175).
.PARAMETER TimeoutTargets
    Number of leading targets that time out in AT-09 (default 1).
.PARAMETER Init2035Count
    Number of explicit 2035 responses before a retry succeeds in AT-05 (default 1).
.PARAMETER Always2035
    Run the AT-05 wait as persistent 2035. AT-16 always runs this mode regardless of the switch.
.PARAMETER Json
    Emit machine-readable JSON result and metrics lines.
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [switch]$Build,
    [string]$Scenario = "all",
    [string]$Targets = "2,5,10",
    [double]$ReadyAfter = 175,
    [int]$TimeoutTargets = 1,
    [int]$Init2035Count = 1,
    [switch]$Always2035,
    [switch]$Json
)

$ErrorActionPreference = "Stop"
$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $scriptRoot ".."))
. (Join-Path $scriptRoot "build_tools.ps1")

$appPath = Join-Path $repositoryRoot (
    "src\EsmTspiot.Legacy.WinForms\bin\{0}\net48\EsmTspiot.Legacy.WinForms.exe" -f $Configuration)
if ($Build -or -not (Test-Path -LiteralPath $appPath -PathType Leaf)) {
    $msbuild = Get-KrsMSBuildPath
    Push-Location $repositoryRoot
    try {
        & $msbuild @(
            "src\EsmTspiot.Legacy.WinForms\EsmTspiot.Legacy.WinForms.csproj",
            "/restore", "/t:Rebuild", "/p:Configuration=$Configuration",
            "/p:LangVersion=5", "/m", "/v:minimal"
        )
        if ($LASTEXITCODE -ne 0) {
            throw "Legacy C# 5 build failed with exit code $LASTEXITCODE."
        }
    }
    finally {
        Pop-Location
    }
}

$sharedPath = Join-Path (Split-Path -Parent $appPath) "EsmTspiot.Shared.dll"
$antdPath = Join-Path (Split-Path -Parent $appPath) "AntdUI.dll"
if (-not (Test-Path -LiteralPath $sharedPath -PathType Leaf) -or
    -not (Test-Path -LiteralPath $antdPath -PathType Leaf)) {
    throw "Built operator dependencies were not found next to $appPath."
}

$temporaryRoot = Join-Path ([IO.Path]::GetTempPath()) (
    "MultiKKT-AutomaticFinish-" + [Guid]::NewGuid().ToString("N"))
[IO.Directory]::CreateDirectory($temporaryRoot) | Out-Null
try {
    Copy-Item -LiteralPath $appPath -Destination $temporaryRoot
    Copy-Item -LiteralPath $sharedPath -Destination $temporaryRoot
    Copy-Item -LiteralPath $antdPath -Destination $temporaryRoot
    $exePath = Join-Path $temporaryRoot "MultiKKT.WinFormsChecks.exe"
    $csc = Get-KrsNetFrameworkCscPath
    $sources = @(Resolve-Path (
        Join-Path $repositoryRoot "tests\WinFormsChecks\LmAutomaticFinishCheck.cs")).Path
    $compilerArguments = @(
        "/nologo", "/target:exe", "/platform:x86", "/codepage:65001",
        "/out:$exePath",
        "/r:System.Windows.Forms.dll",
        "/r:System.Drawing.dll",
        "/r:System.Net.Http.dll",
        "/r:System.Core.dll",
        "/r:System.Web.Extensions.dll",
        "/r:System.Runtime.Serialization.dll",
        "/r:$appPath",
        "/r:$sharedPath",
        "/r:$antdPath"
    ) + $sources
    & $csc @compilerArguments
    if ($LASTEXITCODE -ne 0) {
        throw "Automatic finish check compilation failed with exit code $LASTEXITCODE."
    }

    $runArguments = @(
        "--scenario", $Scenario,
        "--targets", $Targets,
        "--ready-after", $ReadyAfter.ToString([Globalization.CultureInfo]::InvariantCulture),
        "--timeout-targets", $TimeoutTargets.ToString([Globalization.CultureInfo]::InvariantCulture),
        "--init-2035-count", $Init2035Count.ToString([Globalization.CultureInfo]::InvariantCulture)
    )
    if ($Always2035) { $runArguments += "--always-2035" }
    if ($Json) { $runArguments += "--json" }
    & $exePath @runArguments
    if ($LASTEXITCODE -ne 0) {
        throw "Automatic finish checks failed with exit code $LASTEXITCODE."
    }
}
finally {
    if (Test-Path -LiteralPath $temporaryRoot) {
        Remove-Item -LiteralPath $temporaryRoot -Recurse -Force
    }
}
