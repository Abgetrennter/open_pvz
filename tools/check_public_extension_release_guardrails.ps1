param(
    [string[]]$PublicRoots = @("packs", "extensions")
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$issues = New-Object System.Collections.Generic.List[string]

function Add-Issue([string]$Message) {
    $issues.Add($Message) | Out-Null
}

function Test-JsonManifest([string]$ManifestPath) {
    try {
        return Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    }
    catch {
        Add-Issue "Invalid pack manifest JSON: $ManifestPath"
        return $null
    }
}

function Test-PrivateReference([object]$Value, [string]$Path) {
    if ($null -eq $Value) { return }
    if ($Value -is [string]) {
        $normalized = $Value.Replace('\', '/')
        if ($normalized.Contains('local_refs') -or
            $normalized.Contains('vendor/out_files') -or
            $normalized.Contains('local_extensions') -or
            $normalized.Contains('local_packs') -or
            $normalized.Contains('classic_original_assets') -or
            ($normalized -match '^[A-Za-z]:/')) {
            Add-Issue "Public pack file references private or absolute path at ${Path}: $Value"
        }
        return
    }
    if ($Value -is [System.Array]) {
        for ($i = 0; $i -lt $Value.Count; $i++) {
            Test-PrivateReference $Value[$i] "$Path[$i]"
        }
        return
    }
    if ($Value -is [pscustomobject]) {
        foreach ($property in $Value.PSObject.Properties) {
            Test-PrivateReference $property.Value "$Path.$($property.Name)"
        }
    }
}

$checkedAny = $false
foreach ($relRoot in $PublicRoots) {
    $rootPath = Join-Path $repoRoot $relRoot
    if (-not (Test-Path -LiteralPath $rootPath)) { continue }
    $checkedAny = $true

    $manifestFiles = @(Get-ChildItem -LiteralPath $rootPath -Recurse -File | Where-Object { $_.Name -in @("pack.json", "extension.json") })
    foreach ($manifestFile in $manifestFiles) {
        $manifest = Test-JsonManifest $manifestFile.FullName
        if ($null -eq $manifest) { continue }

        $packId = if ($manifest.pack_id) { [string]$manifest.pack_id } else { $manifestFile.Directory.Name }
        $publishPolicy = if ($manifest.publish_policy) { [string]$manifest.publish_policy } else { "public" }
        if ($publishPolicy -ne "public") {
            Add-Issue "Public root '$relRoot' contains non-public pack '$packId' (publish_policy=$publishPolicy)."
            continue
        }

        if ($manifest.contains_original_assets -eq $true) {
            Add-Issue "Public pack $packId must not set contains_original_assets=true."
        }
        if ($manifest.generated_from_private_source -eq $true) {
            Add-Issue "Public pack $packId must not set generated_from_private_source=true."
        }

        # Check all JSON files inside the public pack for private path leakage
        $packJsonFiles = Get-ChildItem -LiteralPath $manifestFile.Directory.FullName -Recurse -File -Filter "*.json"
        foreach ($jf in $packJsonFiles) {
            $parsed = Test-JsonManifest $jf.FullName
            if ($null -ne $parsed) { Test-PrivateReference $parsed $jf.FullName }
        }

        $forbiddenExts = @(".reanim", ".cs", ".gd", ".dll", ".exe", ".so", ".dylib", ".py", ".ps1")
        $forbiddenFiles = Get-ChildItem -LiteralPath $manifestFile.Directory.FullName -Recurse -File |
            Where-Object { $forbiddenExts -contains $_.Extension.ToLowerInvariant() }
        foreach ($forbiddenFile in $forbiddenFiles) {
            Add-Issue "Public pure-asset pack $packId must not contain forbidden/executable file: $($forbiddenFile.FullName)"
        }
    }
}

if (-not $checkedAny) {
    Write-Host "[PublicExtensionGuardrail] No public pack/extension roots found."
    exit 0
}

if ($issues.Count -gt 0) {
    Write-Host "[PublicExtensionGuardrail] FAILED"
    foreach ($issue in $issues) { Write-Host " - $issue" }
    exit 1
}

Write-Host "[PublicExtensionGuardrail] OK"
exit 0
