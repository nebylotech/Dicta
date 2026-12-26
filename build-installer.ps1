param(
    [ValidateSet("x64", "arm64")][string]$Arch = "x64",
    [string]$Version = ""
)
# Builds dist\Dicta-Setup-<arch>.exe
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

if (-not $Version) {
    [xml]$proj = Get-Content Dicta.csproj
    $Version = ($proj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
}
Write-Host "Version $Version ($Arch)"

$pub = "installer\publish"
if (Test-Path $pub) { Remove-Item $pub -Recurse -Force }
dotnet publish -c Release -r "win-$Arch" --self-contained true "-p:Version=$Version" -o $pub
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

# Keep only native Whisper runtimes for the target architecture.
Get-ChildItem "$pub\runtimes" -Directory | ForEach-Object {
    if ($_.Name -eq "vulkan") {
        Get-ChildItem $_.FullName -Directory | Where-Object Name -ne "win-$Arch" | Remove-Item -Recurse -Force
    } elseif ($_.Name -ne "win-$Arch") {
        Remove-Item $_.FullName -Recurse -Force
    }
}
Get-ChildItem $pub -Filter *.pdb | Remove-Item -Force

$makensis = "C:\Program Files (x86)\NSIS\makensis.exe"
New-Item -ItemType Directory -Force dist | Out-Null
& $makensis /V2 "/DVERSION=$Version" "/DARCH=$Arch" installer\Dicta.nsi
if ($LASTEXITCODE -ne 0) { throw "makensis failed" }
"{0:N1} MB -> dist\Dicta-Setup-$Arch.exe" -f ((Get-Item "dist\Dicta-Setup-$Arch.exe").Length / 1MB)
