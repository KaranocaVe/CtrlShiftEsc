param(
    [Parameter(Mandatory=$true)][string]$Version,
    [Parameter(Mandatory=$true)][string]$Rid,
    [Parameter(Mandatory=$true)][string]$PublishDir,
    [Parameter(Mandatory=$true)][string]$OutDir
)

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$ZipName = "CtrlShiftEsc-$Version-$Rid-portable.zip"
$ZipPath = Join-Path $OutDir $ZipName
if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }

$StageDir = Join-Path ([System.IO.Path]::GetTempPath()) ("CtrlShiftEsc-stage-" + [System.Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $StageDir | Out-Null
try {
    Copy-Item -Path (Join-Path $PublishDir "*") -Destination $StageDir -Recurse -Force
    Get-ChildItem -Path $StageDir -Filter "*.pdb" -Recurse -File | Remove-Item -Force
    Compress-Archive -Path (Join-Path $StageDir "*") -DestinationPath $ZipPath -CompressionLevel Optimal
}
finally {
    if (Test-Path $StageDir) {
        Remove-Item -Path $StageDir -Recurse -Force
    }
}

Write-Host "Built Windows portable archive: $ZipPath"
Get-Item $ZipPath | Format-Table Name, Length
