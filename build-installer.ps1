#Requires -Version 5.1
<#
  Builds the custom NothingBuds installer and uninstaller:
    1. publishes the app (framework-dependent, needs the .NET 9 Desktop Runtime)
    2. builds the setup program WITHOUT the app inside: that is the small uninstaller
    3. zips the app into Setup\payload.zip and packs the uninstaller next to it
    4. builds the setup program again WITH both inside: that is the installer
  Output: installer\NothingBuds-Setup-<version>.exe and installer\NothingBuds-Uninstall-<version>.exe
  Usage:  powershell -ExecutionPolicy Bypass -File build-installer.ps1 [-Version 1.2.1]
#>
param([string]$Version = "1.2.1")
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
New-Item -ItemType Directory -Force installer | Out-Null

Write-Host "Publishing NothingBuds $Version..."
dotnet publish NothingBuds.csproj -c Release --no-self-contained -o publish -p:Version=$Version | Out-Host
if ($LASTEXITCODE) { throw "app publish failed" }
Remove-Item publish\*.pdb -ErrorAction SilentlyContinue

Write-Host "Building the uninstaller..."
Remove-Item Setup\payload.zip, Setup\uninstaller.exe -ErrorAction SilentlyContinue
dotnet publish Setup\NothingBudsSetup.csproj -c Release -o Setup\out-uninstall -p:Version=$Version | Out-Host
if ($LASTEXITCODE) { throw "uninstaller build failed" }
Copy-Item Setup\out-uninstall\NothingBuds-Setup.exe Setup\uninstaller.exe -Force
$un = "installer\NothingBuds-Uninstall-$Version.exe"
Copy-Item Setup\uninstaller.exe $un -Force

Write-Host "Packing the app..."
Compress-Archive -Path publish\* -DestinationPath Setup\payload.zip -CompressionLevel Optimal

Write-Host "Building the installer..."
dotnet publish Setup\NothingBudsSetup.csproj -c Release -o Setup\out -p:Version=$Version | Out-Host
if ($LASTEXITCODE) { throw "installer build failed" }
$setup = "installer\NothingBuds-Setup-$Version.exe"
Copy-Item Setup\out\NothingBuds-Setup.exe $setup -Force

foreach ($f in $setup, $un) { Write-Host ("Done: {0} ({1} MB)" -f $f, [math]::Round((Get-Item $f).Length / 1MB, 1)) }
