param(
    [string]$GodotExe = "",
    [int]$MaxParallel = 0
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$manifestPath = Join-Path $PSScriptRoot "validation_scenarios.json"
$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json

if (-not $GodotExe) { $GodotExe = $env:PVZ_WS_GODOT_EXE }
if (-not $GodotExe) { $GodotExe = "godot" }

Write-Host "[v2-full] Building OpenPvz.sln..."
dotnet build (Join-Path $repoRoot "OpenPvz.sln") --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "[v2-full] Running full xUnit test suite (10k seed generator + 1k chaotic worlds + classic errata)..."
dotnet test (Join-Path $repoRoot "tests\OpenPvz.Tests\OpenPvz.Tests.csproj") --nologo --no-build
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

foreach ($entry in @($manifest)) {
    $seed = if ($entry.seed) { [string]$entry.seed } else { "2026C0DE" }
    Write-Host "[v2-full] Godot .NET scenario: $($entry.id) (seed=$seed)..."
    $out1 = & $GodotExe --headless --path $repoRoot -- --headless-smoke "--seed=$seed" 2>&1 | Out-String
    Write-Host $out1
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    if ($out1 -match "SCRIPT ERROR|ERROR:") {
        Write-Error "Godot scenario $($entry.id) emitted errors."
        exit 1
    }
    $h1 = ([regex]::Match($out1, "hash=(0x[0-9A-F]+)")).Groups[1].Value
    $out2 = & $GodotExe --headless --path $repoRoot -- --headless-smoke "--seed=$seed" 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    if ($out2 -match "SCRIPT ERROR|ERROR:") {
        Write-Error "Godot scenario $($entry.id) run #2 emitted errors."
        exit 1
    }
    $h2 = ([regex]::Match($out2, "hash=(0x[0-9A-F]+)")).Groups[1].Value
    if (-not $h1 -or $h1 -ne $h2) {
        Write-Error "Determinism failure on $($entry.id): h1=$h1 h2=$h2"
        exit 1
    }
}

Write-Host "[v2-full] ALL SCENARIOS GREEN"
exit 0
