<#
.SYNOPSIS
    Publishes new versions to the sibling XTools.Store by default.
    Use -Plugin to select one plugin, -StoreRoot for another store, or
    -RepositoryRoot to build unindexed local packages only.

.DESCRIPTION
    Each package directory contains only files required by the host: manifest, entry
    assembly, dependency metadata, localization assembly, icons, READMEs and private
    dependencies. Host-owned assemblies, symbols and runtime configuration files are
    excluded.
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$RepositoryRoot = '',
    [Alias('Plugin')][string]$PluginName = '',
    [string]$StoreRoot = '',
    [string]$Changelog = ''
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if ($RepositoryRoot -and $StoreRoot) {
    throw 'Specify either -StoreRoot or -RepositoryRoot.'
}
if (!$RepositoryRoot -and !$StoreRoot) {
    $StoreRoot = Join-Path $PSScriptRoot '..\..\XTools.Store'
}
$plugins = @(
    @{ Name = 'Bookmarks';       Project = 'Bookmarks/Bookmarks.csproj';             Id = 'bookmarks' },
    @{ Name = 'Color';           Project = 'Color/Color.csproj';                         Id = 'color' },
    @{ Name = 'Encode';          Project = 'Encode/Encode.csproj';                      Id = 'encode' },
    @{ Name = 'IconPacks.Gallery'; Project = 'IconPacks.Gallery/IconPacks.Gallery.csproj'; Id = 'iconpacks-gallery' },
    @{ Name = 'Index';           Project = 'Index/Index.csproj';                         Id = 'file-index' },
    @{ Name = 'Json';            Project = 'Json/Json.csproj';                            Id = 'json-editor' },
    @{ Name = 'PowerDisplay';    Project = 'PowerDisplay/PowerDisplay.csproj';    Id = 'power-display' },
    @{ Name = 'Screenshot';      Project = 'Screenshot/Screenshot.csproj';          Id = 'screenshot' },
    @{ Name = 'SystemTools';     Project = 'SystemTools/SystemTools.csproj';       Id = 'systemtools' },
    @{ Name = 'Timestamp';       Project = 'Timestamp/Timestamp.csproj';             Id = 'timestamp' },
    @{ Name = 'Todo';            Project = 'Todo/Todo.csproj';                            Id = 'todo' }
)

if ($PluginName) {
    $plugins = @($plugins | Where-Object { $_.Id -eq $PluginName -or $_.Name -eq $PluginName })
    if ($plugins.Count -ne 1) { throw "Unknown plugin: $PluginName" }
}
if ($StoreRoot) {
    $StoreRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($StoreRoot)
    Write-Host "Store: $StoreRoot"
    $publisher = Join-Path $repoRoot '../XTools/tools/publish-plugin.ps1'
    foreach ($plugin in $plugins) {
        $projectDir = Split-Path -Parent (Join-Path $repoRoot $plugin.Project)
        $manifest = Get-Content -LiteralPath (Join-Path $projectDir 'plugin.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        $history = Join-Path $StoreRoot "plugins/$($plugin.Id)/versions.json"
        if (Test-Path -LiteralPath $history) {
            $versions = (Get-Content -LiteralPath $history -Raw -Encoding UTF8 | ConvertFrom-Json).versions
            if ($manifest.version -cin $versions.version) {
                Write-Host "Skipping $($plugin.Id) $($manifest.version) (already published)."
                continue
            }
        }

        # The store publisher requires PowerShell 7.5. Keep version checks usable on Windows PowerShell.
        if ($PSVersionTable.PSVersion -lt [version]'7.5') {
            $pwsh = Get-Command pwsh -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
            if (!$pwsh -or $pwsh.Version -lt [version]'7.5') {
                throw 'Publishing new versions requires PowerShell 7.5 or later (pwsh) on PATH.'
            }
            $publishArgs = @('-Plugin', $plugin.Id, '-Configuration', $Configuration, '-StoreRoot', $StoreRoot)
            if ($Changelog) { $publishArgs += @('-Changelog', $Changelog) }
            & $pwsh.Source -NoProfile -File $PSCommandPath @publishArgs
            if ($LASTEXITCODE -ne 0) { throw "Failed to publish $($plugin.Id) with pwsh." }
            continue
        }

        # Build outside the store so replacing a package cannot erase older versions.
        $stage = [IO.Directory]::CreateTempSubdirectory('XTools-Publish-')
        try {
            & $PSCommandPath -Plugin $plugin.Id -Configuration $Configuration -RepositoryRoot $stage.FullName
            $package = Join-Path $stage.FullName "plugins/$($plugin.Id)"
            & $publisher -PackagePath $package -StoreRoot $StoreRoot -Changelog $Changelog
        } finally {
            $stage.Delete($true)
        }
    }
    return
}

if (Test-Path -LiteralPath (Join-Path $RepositoryRoot 'index.json')) {
    throw 'Use -StoreRoot for an indexed store. Local packaging replaces plugin directories.'
}
$targetRoot = [System.IO.Path]::GetFullPath((Join-Path $RepositoryRoot 'plugins'))
New-Item -ItemType Directory -Force -Path $targetRoot | Out-Null

$forbiddenNames = @(
    'XTools.Contracts.dll', 'XTools.Contracts.pdb', 'XTools.Contracts.xml',
    'xtools_pinyin_native.dll', 'System.Drawing.Common.dll',
    'FluentAvalonia.dll', 'MicroCom.Runtime.dll',
    'SkiaSharp.dll', 'HarfBuzzSharp.dll'
)

function Test-HostSharedFile {
    param([System.IO.FileInfo]$File)
    if ($forbiddenNames -contains $File.Name) { return $true }
    if ($File.Name -like 'AwAUI*.dll' -or $File.Name -like 'AwA.Arc*.dll') { return $true }
    if ($File.Name -like 'Avalonia*.dll') { return $true }
    if ($File.Name -like 'Echoes*.dll') { return $true }
    if ($File.Name -like 'SkiaSharp*.dll') { return $true }
    if ($File.Name -like 'HarfBuzzSharp*.dll') { return $true }
    if ($File.Name -like 'System.Reactive*.dll') { return $true }
    if ($File.Extension -in @('.pdb', '.pri')) { return $true }
    if ($File.Name -like '*.runtimeconfig*.json') { return $true }
    return $false
}

foreach ($plugin in $plugins) {
    Write-Host "==> Building $($plugin.Name)" -ForegroundColor Cyan
    $projectPath = Join-Path $repoRoot $plugin.Project
    & dotnet build $projectPath -c $Configuration --nologo -v minimal
    if ($LASTEXITCODE -ne 0) {
        throw "Build failed: $($plugin.Project)"
    }

    $projectDir = Split-Path -Parent $projectPath
    $outputDir = Join-Path $projectDir "bin/$Configuration/net11.0"
    if (-not (Test-Path -LiteralPath $outputDir)) {
        throw "Build output not found: $outputDir"
    }

    $targetDir = [System.IO.Path]::GetFullPath((Join-Path $targetRoot $plugin.Id))
    if (-not $targetDir.StartsWith($targetRoot + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to replace a directory outside plugins: $targetDir"
    }

    if (Test-Path -LiteralPath $targetDir) {
        [System.IO.Directory]::Delete($targetDir, $true)
    }
    New-Item -ItemType Directory -Force -Path $targetDir | Out-Null

    Get-ChildItem -LiteralPath $outputDir -Recurse -File | ForEach-Object {
        if (Test-HostSharedFile $_) { return }
        $relative = $_.FullName.Substring($outputDir.Length + 1)
        $destination = Join-Path $targetDir $relative
        $parent = Split-Path -Parent $destination
        if (-not (Test-Path -LiteralPath $parent)) {
            New-Item -ItemType Directory -Force -Path $parent | Out-Null
        }
        Copy-Item -LiteralPath $_.FullName -Destination $destination -Force
    }

    $manifestPath = Join-Path $targetDir 'plugin.json'
    if (-not (Test-Path -LiteralPath $manifestPath)) {
        throw "Published package is missing plugin.json: $targetDir"
    }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($manifest.id -ne $plugin.Id) {
        throw "Manifest id '$($manifest.id)' does not match package folder '$($plugin.Id)'."
    }
    if (-not (Test-Path -LiteralPath (Join-Path $targetDir $manifest.entryAssembly))) {
        throw "Published package is missing entry assembly '$($manifest.entryAssembly)'."
    }
    $forbidden = Get-ChildItem -LiteralPath $targetDir -Recurse -File | Where-Object { Test-HostSharedFile $_ }
    if ($forbidden) {
        throw "Package contains host-owned files: $($forbidden.Name -join ', ')"
    }

    $files = Get-ChildItem -LiteralPath $targetDir -Recurse -File
    $sizeMb = [math]::Round(($files | Measure-Object Length -Sum).Sum / 1MB, 2)
    Write-Host "    $targetDir ($($files.Count) files, $sizeMb MB)" -ForegroundColor Green
}

Write-Host ''
Write-Host "Published $($plugins.Count) plugins to $targetRoot." -ForegroundColor Green
