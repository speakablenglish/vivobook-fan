param(
    [string] $DotNet = 'dotnet',
    [string] $OutputName = 'VivobookFan.exe'
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'VivobookFan.csproj'
$publish = Join-Path $PSScriptRoot '.build\publish'
$artifacts = Join-Path $PSScriptRoot '.build\artifacts'
& $DotNet publish $project --configuration Release --output $publish --artifacts-path $artifacts
if ($LASTEXITCODE -ne 0) {
    throw "Kompilacja zakończyła się kodem $LASTEXITCODE."
}
Copy-Item -LiteralPath (Join-Path $publish 'VivobookFan.exe') -Destination (Join-Path $PSScriptRoot $OutputName) -Force
