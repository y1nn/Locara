<#
.SYNOPSIS
Exercises the standalone Windows updater on a private Windows desktop with local release files.
.DESCRIPTION
Build Locara.slnx in Release and package the candidate with Publish-Windows.ps1 first.
Pass an older standalone Locara.Desktop.exe, the candidate ZIP with its adjacent .sha256,
and the path to the project's pinned .NET SDK executable.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$PreviousExecutable,
    [Parameter(Mandatory)] [string]$Package,
    [Parameter(Mandatory)] [string]$Dotnet,
    [switch]$KeepArtifacts
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'This check requires Windows.' }

$repository = Split-Path -Parent $PSScriptRoot
$previous = (Get-Item -LiteralPath $PreviousExecutable).FullName
$zip = (Get-Item -LiteralPath $Package).FullName
$dotnetExe = (Get-Item -LiteralPath $Dotnet).FullName
Get-Item -LiteralPath "$zip.sha256" | Out-Null
$core = Join-Path $repository 'src/Locara.Core/bin/Release/net10.0/Locara.Core.dll'
if (-not (Test-Path -LiteralPath $core -PathType Leaf)) {
    throw 'Build Locara.slnx in Release before running this check.'
}

$artifacts = [IO.Path]::GetFullPath((Join-Path $repository 'artifacts'))
for ($ancestor = [IO.DirectoryInfo]::new($artifacts); $null -ne $ancestor; $ancestor = $ancestor.Parent) {
    if ($ancestor.Exists -and ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'The test artifacts directory must have no linked ancestors.'
    }
}
New-Item -ItemType Directory -Force -Path $artifacts | Out-Null
$root = Join-Path $artifacts ('update-check-' + [Guid]::NewGuid().ToString('N'))
$root = (New-Item -ItemType Directory -Path $root).FullName
$project = Join-Path $root 'Runner.csproj'
$escapedCore = [Security.SecurityElement]::Escape($core)
$escapedSource = [Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'UpdateChecks/Program.cs'))

$passed = $false
Push-Location -LiteralPath $repository
try {
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    $projectXml = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$escapedSource" />
    <Reference Include="Locara.Core" HintPath="$escapedCore" />
  </ItemGroup>
</Project>
"@
    [System.IO.File]::WriteAllText($project, $projectXml, $utf8NoBom)
    [System.IO.File]::WriteAllText((Join-Path $root 'packages.lock.json'), '{"version": 1, "dependencies": {"net10.0": {}}}', $utf8NoBom)
    $offlineSource = (New-Item -ItemType Directory -Path (Join-Path $root 'empty-nuget-source')).FullName
    & $dotnetExe restore $project --locked-mode --source $offlineSource
    if ($LASTEXITCODE -ne 0) { throw "Updater test runner restore failed with exit code $LASTEXITCODE." }
    & $dotnetExe build $project -c Release --no-restore -p:TreatWarningsAsErrors=true
    if ($LASTEXITCODE -ne 0) { throw "Updater test runner build failed with exit code $LASTEXITCODE." }
    $runner = Join-Path $root 'bin/Release/net10.0/Runner.dll'
    & $dotnetExe $runner $root $previous $zip
    if ($LASTEXITCODE -ne 0) { throw "Updater field check failed with exit code $LASTEXITCODE." }
    $passed = $true
}
finally {
    Pop-Location
    if ($passed -and -not $KeepArtifacts) {
        $createdRoot = Get-Item -LiteralPath $root
        $resolvedRoot = $createdRoot.FullName
        if ([IO.Path]::GetDirectoryName($resolvedRoot) -ne $artifacts -or
            ($createdRoot.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'The test root resolved outside the artifacts directory.'
        }
        # Windows can keep the executable mapped briefly after the private job closes.
        for ($attempt = 0; $attempt -lt 20; $attempt++) {
            if (-not (Test-Path -LiteralPath $resolvedRoot)) { break }
            if ((Get-Item -LiteralPath $resolvedRoot).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'The test root became a link.'
            }
            try {
                Remove-Item -LiteralPath $resolvedRoot -Recurse -Force -ErrorAction Stop
                break
            }
            catch [UnauthorizedAccessException], [IO.IOException] {
                if ($attempt -eq 19) { throw }
                Start-Sleep -Milliseconds 250
            }
        }
    }
    else {
        Write-Host "Updater field check artifacts: $root"
    }
}
