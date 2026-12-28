[CmdletBinding()]
param([Parameter(Mandatory)][string]$Tag)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$props = [xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)
$version = $props.Project.PropertyGroup.Version.InnerText
if ($Tag -cnotmatch '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z' -or $Tag -cne "v$version") {
    throw "Expected v$version, got $Tag."
}
foreach ($output in @(
    'Locara.Desktop/bin/Release/net10.0-windows/Locara.Desktop.dll',
    'Locara.Core/bin/Release/net10.0/Locara.Core.dll',
    'Locara.Cli/bin/Release/net10.0/Locara.Cli.dll',
    'Locara.UnityRtlFix/bin/Release/netstandard2.0/Locara.UnityRtlFix.dll'
)) {
    $file = (Get-Item -LiteralPath (Join-Path $root "src/$output")).FullName
    $product = [Diagnostics.FileVersionInfo]::GetVersionInfo($file).ProductVersion.Split('+')[0]
    $assembly = [Reflection.AssemblyName]::GetAssemblyName($file).Version.ToString()
    if ($product -cne $version -or $assembly -cne "$version.0") {
        throw "$output has product version $product and assembly version $assembly. Expected $version."
    }
}
$plugin = Get-Content -LiteralPath (Join-Path $root 'src/Locara.UnityRtlFix/UnityRtlFixPlugin.cs') -Raw
if ($plugin -cnotmatch ('public const string PluginVersion = "' + [regex]::Escape($version) + '";')) {
    throw "BepInEx PluginVersion differs from $version."
}
$guide = [IO.File]::ReadAllText((Join-Path $root 'docs/Windows-Release.md'), [Text.Encoding]::UTF8)
$guideVersions = [regex]::Matches($guide, '\u0646\u0633\u062E\u0629\s+(?<ver>\d+\.\d+\.\d+)')
if ($guideVersions.Count -eq 0 -or ($guideVersions | Where-Object { $_.Groups['ver'].Value -cne $version })) {
    throw "docs/Windows-Release.md release version differs from $version."
}
Write-Host "Release version $Tag verified."
