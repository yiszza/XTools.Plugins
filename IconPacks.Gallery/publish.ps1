[CmdletBinding()]
param(
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$pluginRoot = $PSScriptRoot
$repoRoot = Split-Path -Parent $pluginRoot
$projectPath = Join-Path $pluginRoot 'IconPacks.Gallery.csproj'
$outputDir = Join-Path $pluginRoot "bin/$Configuration/net11.0"
$targetDir = Join-Path $repoRoot 'plugins/iconpacks-gallery'

$resolvedTarget = [System.IO.Path]::GetFullPath($targetDir)
$expectedRoot = [System.IO.Path]::GetFullPath((Join-Path $repoRoot 'plugins'))
if (-not $resolvedTarget.StartsWith($expectedRoot + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "目标目录不在预期 plugins 目录内：$resolvedTarget"
}

& dotnet build $projectPath -c $Configuration --nologo -v minimal
if ($LASTEXITCODE -ne 0) {
    throw "构建失败：$projectPath"
}

if (Test-Path -LiteralPath $resolvedTarget) {
    [System.IO.Directory]::Delete($resolvedTarget, $true)
}
New-Item -ItemType Directory -Force -Path $resolvedTarget | Out-Null

# 显式白名单发布：入口 DLL、deps.json、本地化 DLL、svg_union 原生库、11 个 IconPacks 私有依赖、清单、图标与 README。
$whitelistFiles = @(
    'plugin.json',
    'icon.svg',
    'IconPacks.Gallery.dll',
    'IconPacks.Gallery.deps.json',
    'IconPacks.Gallery.Localization.dll',
    'svg_union.dll',
    'README.md',
    'README.zh.md',
    'IconPacks.Feather.dll',
    'IconPacks.Fluent.dll',
    'IconPacks.FontAwesome.dll',
    'IconPacks.Hero.dll',
    'IconPacks.Ionic.dll',
    'IconPacks.Lucide.dll',
    'IconPacks.Material.dll',
    'IconPacks.MaterialCommunity.dll',
    'IconPacks.Remix.dll',
    'IconPacks.Tabler.dll',
    'IconPacks.Tags.dll'
)

foreach ($name in $whitelistFiles) {
    $source = Join-Path $outputDir $name
    if (-not (Test-Path -LiteralPath $source)) {
        throw "缺少发布文件：$source"
    }
    Copy-Item -LiteralPath $source -Destination (Join-Path $resolvedTarget $name) -Force
}

$iconsTarget = Join-Path $resolvedTarget 'icons'
New-Item -ItemType Directory -Force -Path $iconsTarget | Out-Null
Copy-Item -Path (Join-Path $outputDir 'icons/*.svg') -Destination $iconsTarget -Force

# 发布前自检：不得混入宿主共享程序集、调试符号或运行时配置。
$forbidden = Get-ChildItem -Path $resolvedTarget -Recurse -File | Where-Object {
    $_.Name -match '^(XTools\.Contracts|Avalonia|FluentAvalonia|AwAUI|AwA\.Arc|Echoes|SkiaSharp|ShimSkiaSharp|HarfBuzzSharp|Svg\.)' -or
    $_.Extension -in @('.pdb', '.pri') -or
    $_.Name -like '*.runtimeconfig*.json'
}
if ($forbidden) {
    throw "发布目录包含不应打包的文件：$($forbidden.Name -join ', ')"
}

$files = Get-ChildItem -Path $resolvedTarget -Recurse -File
$sizeMb = [math]::Round(($files | Measure-Object Length -Sum).Sum / 1MB, 2)
Write-Host "IconPacks.Gallery 已发布到 $resolvedTarget（$($files.Count) 个文件，约 $sizeMb MB）" -ForegroundColor Green