<#
.SYNOPSIS
  Builds the standalone exes for a release into artifacts\release.
.DESCRIPTION
  Used both on a developer PC and by .github/workflows/release.yml, so both build the same way.
  The version comes from AVPathInspector.csproj.
.EXAMPLE
  .\scripts\publish.ps1
.EXAMPLE
  .\scripts\publish.ps1 -Runtime win-x64
#>
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string[]]$Runtime = @('win-x64', 'win-arm64')
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\AVPathInspector\AVPathInspector.csproj'
$releaseDir = Join-Path $root 'artifacts\release'

$version = ([xml](Get-Content $project -Raw)).SelectSingleNode('//Version').InnerText

# Start clean so an exe from an older version can't end up in a release.
if (Test-Path $releaseDir) { Remove-Item $releaseDir -Recurse -Force }
New-Item -ItemType Directory $releaseDir | Out-Null

foreach ($rid in $Runtime) {
    $publishDir = Join-Path $root "artifacts\publish\AVPathInspector\release_$rid"
    dotnet publish $project -c Release -r $rid --self-contained true -nologo -v quiet `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none `
        -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $rid" }

    $target = Join-Path $releaseDir "AVPathInspector-$version-$rid.exe"
    Copy-Item (Join-Path $publishDir 'AVPathInspector.exe') $target
    '{0}  ({1:N1} MB)' -f $target, ((Get-Item $target).Length / 1MB)
}

# The exes contain third-party code, so its license terms travel with them.
Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.txt') $releaseDir
