param(
    [string]$GodotExe = "",
    [string]$Scenario = "res://scenes/studio/studio_main.tscn",
    [string]$Seed = "2026C0DE"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot

if (-not $GodotExe) { $GodotExe = $env:PVZ_WS_GODOT_EXE }
if (-not $GodotExe) { $GodotExe = "godot" }

Write-Host "[v2-validation] Building & testing pure C# core (ProceduralGlitch.Core + OpenPvz.Core)..."
dotnet test (Join-Path $repoRoot "tests\OpenPvz.Tests\OpenPvz.Tests.csproj") --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "[v2-validation] Building OpenPvz.Godot..."
dotnet build (Join-Path $repoRoot "OpenPvz.Godot.csproj") --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "[v2-validation] Running Godot 4.6 .NET headless smoke (mount=none, seed=$Seed)..."
$out1 = & $GodotExe --headless --path $repoRoot -- --headless-smoke "--seed=$Seed" 2>&1 | Out-String
Write-Host $out1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($out1 -match "SCRIPT ERROR|ERROR:") {
    Write-Error "Godot headless smoke emitted errors."
    exit 1
}

$hash1 = ([regex]::Match($out1, "hash=(0x[0-9A-F]+)")).Groups[1].Value
if (-not $hash1) {
    Write-Error "Missing deterministic hash in headless smoke output."
    exit 1
}

$out2 = & $GodotExe --headless --path $repoRoot -- --headless-smoke "--seed=$Seed" 2>&1 | Out-String
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$hash2 = ([regex]::Match($out2, "hash=(0x[0-9A-F]+)")).Groups[1].Value
if ($hash1 -ne $hash2) {
    Write-Error "Determinism mismatch: run1=$hash1 run2=$hash2"
    exit 1
}

Write-Host "[v2-validation] PASS | seed=$Seed | hash=$hash1"
exit 0
