# Builds release packages into ./artifacts
#   SR510Label-<ver>-win-x64.zip          : self-contained single exe (no .NET install needed)  ← 一般向け
#   SR510Label-<ver>-win-x64-fdd.zip      : small build that needs the .NET 10 Desktop Runtime
# Usage:  powershell -ExecutionPolicy Bypass -File .\build-release.ps1
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

[xml]$props = Get-Content .\Directory.Build.props
$ver = $props.Project.PropertyGroup.Version
$art = Join-Path $PSScriptRoot 'artifacts'
if (Test-Path $art) { Remove-Item $art -Recurse -Force }
New-Item -ItemType Directory $art | Out-Null

$proj = 'src\Sr510.Label\Sr510.Label.csproj'
$docs = @('LICENSE', 'THIRD-PARTY-NOTICES.md', 'CHANGELOG.md')

function Pack($name, $publishArgs) {
    $out = Join-Path $art $name
    dotnet publish $proj -c Release -r win-x64 -o $out @publishArgs -p:DebugType=None
    if ($LASTEXITCODE -ne 0) { throw "publish failed: $name" }
    Copy-Item $docs $out
    # manual with its images (docs\MANUAL.md links to images\...)
    $manual = Join-Path $out 'manual'
    New-Item -ItemType Directory $manual | Out-Null
    Copy-Item docs\MANUAL.md $manual
    Copy-Item docs\images (Join-Path $manual 'images') -Recurse
    Get-ChildItem $out -Filter *.pdb | Remove-Item
    Compress-Archive -Path (Join-Path $out '*') -DestinationPath (Join-Path $art "$name.zip")
    Write-Host "created artifacts\$name.zip"
}

Pack "SR510Label-$ver-win-x64" @('--self-contained', 'true', '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true')
Pack "SR510Label-$ver-win-x64-fdd" @('--self-contained', 'false', '-p:PublishSingleFile=true')
