$ErrorActionPreference = "Stop"

$root    = $PSScriptRoot
$project = Join-Path $root "XoPing\XoPing.csproj"
$out     = Join-Path $root "publish"
$zip     = Join-Path $root "xoping.zip"

Write-Host "Publishing..."
dotnet publish $project -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    --output $out

if (Test-Path $zip) { Remove-Item $zip }

Write-Host "Compressing -> xoping.zip"
Compress-Archive -Path (Get-ChildItem "$out\*" -Exclude "*.pdb") -DestinationPath $zip

Write-Host "Done: $zip  ($([math]::Round((Get-Item $zip).Length / 1KB)) KB)"
