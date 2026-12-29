#requires -Version 7.0
<#
.SYNOPSIS
    Builds local packages and verifies them against the sibling XTools checkout.
    Use -XunitConsole <xunit.console.dll> when VSTest cannot connect to testhost.
    -LiveDiagnostics additionally queries the local index service and physical displays.
#>
[CmdletBinding()]
param(
    [string]$XunitConsole,
    [switch]$LiveDiagnostics
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $repo ".tmp/acceptance-$([guid]::NewGuid().ToString('N'))"
$packages = Join-Path $stage 'plugins'
$previousData = $env:XTOOLS_DATA_DIR
$failures = [Collections.Generic.List[string]]::new()

function Invoke-PluginCheck {
    param([string]$Name, [string[]]$Arguments)
    $log = Join-Path $stage "$Name.log"
    Write-Host "Checking $Name ..."
    & dotnet @Arguments *> $log
    if ($LASTEXITCODE -ne 0) {
        $failures.Add($Name)
        Write-Warning "Failed $Name (see $log)"
        Get-Content -LiteralPath $log -Tail 12
    } else {
        Get-Content -LiteralPath $log -Tail 1
    }
}

if ($XunitConsole) { $XunitConsole = (Resolve-Path -LiteralPath $XunitConsole).Path }
Push-Location $repo
try {
    New-Item -ItemType Directory -Path $stage -Force | Out-Null
    Write-Host "Local packages and logs in $stage"
    $env:XTOOLS_DATA_DIR = Join-Path $stage 'profile'
    & "$PSScriptRoot/publish-plugins.ps1" -RepositoryRoot $stage -Configuration Release
    $plugins = @(Get-ChildItem -LiteralPath $packages -Directory)
    $ids = @(Get-ChildItem -Path './*/plugin.json' -File | Where-Object {
        Test-Path (Join-Path $_.DirectoryName "$($_.Directory.Name).csproj")
    } | ForEach-Object { (Get-Content $_ -Raw -Encoding UTF8 | ConvertFrom-Json).id })
    if (!$ids.Count -or (Compare-Object $ids $plugins.Name -CaseSensitive)) {
        throw 'Staged packages differ from the plugin projects in this checkout.'
    }

    & dotnet build tools/ScreenshotHotPlugProbe -c Release --nologo -v quiet
    if ($LASTEXITCODE) { throw 'Cannot build hot-plug probe.' }
    foreach ($plugin in $plugins) {
        Invoke-PluginCheck "host-$($plugin.Name)" @(
            'tools/ScreenshotHotPlugProbe/bin/Release/net11.0/ScreenshotHotPlugProbe.dll', $plugin.FullName
        )
    }

    $probes = [ordered]@{
        BookmarksProbe = @()
        ColorProbe = @()
        EncodeProbe = @()
        IconPacksGalleryProbe = @('--package', "$packages/iconpacks-gallery")
        JsonProbe = @()
        TodoProbe = @()
        ScreenshotSettingsProbe = @("$stage/settings")
        OcrProbe = @("$stage/ocr")
    }
    if ($LiveDiagnostics) {
        # Query before long UI tests. PulseIndex shuts down after an idle period without clients.
        $probes.Insert(0, 'IndexProbe', @('--wait-ready', 'XTools', '1'))
        $probes['PowerDisplayProbe'] = @()
    }
    foreach ($probe in $probes.GetEnumerator()) {
        Invoke-PluginCheck $probe.Key (@('run', '--project', "tools/$($probe.Key)", '-c', 'Release', '--') + $probe.Value)
    }

    if ($XunitConsole) {
        & dotnet build tests/SystemTools.Tests -c Release --nologo -v quiet
        if ($LASTEXITCODE) { throw 'Cannot build SystemTools.Tests.' }
        Invoke-PluginCheck 'SystemTools.Tests' @('exec', '--roll-forward', 'LatestMajor', $XunitConsole,
            'tests/SystemTools.Tests/bin/Release/net11.0/SystemTools.Tests.dll', '-noColor', '-parallel', 'none')
    } else {
        Invoke-PluginCheck 'SystemTools.Tests' @('test', 'tests/SystemTools.Tests', '-c', 'Release')
    }
    if ($failures.Count) { throw "Failed checks: $($failures -join ', ')" }
    Write-Host "Passed $($plugins.Count) package checks, $($probes.Count) probes and SystemTools.Tests."
} finally {
    $env:XTOOLS_DATA_DIR = $previousData
    Pop-Location
}
