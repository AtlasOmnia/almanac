# Builds the app and its installer. Needs the .NET 8 SDK and Inno Setup 6.
param([string]$Iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot; $publish = "$root\publish"
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish "$root\src\Almanac.App" -c Release -p:Platform=x64 -r win-x64 --self-contained -o $publish -p:DebugType=none -p:DebugSymbols=false --nologo -v q
if ($LASTEXITCODE) { exit $LASTEXITCODE }
# The app includes .NET and the Windows App SDK, so their license texts ship with it.
$licenses = New-Item -ItemType Directory "$publish\licenses" -Force
$dotnet = Split-Path (Get-Command dotnet).Source
Copy-Item "$dotnet\LICENSE.txt" "$licenses\dotnet-LICENSE.txt"
Copy-Item "$dotnet\ThirdPartyNotices.txt" "$licenses\dotnet-ThirdPartyNotices.txt"
$packages = ((dotnet nuget locals global-packages --list) -replace '^global-packages:\s*', '').Trim()
$used = (Get-Content "$root\src\Almanac.App\obj\project.assets.json" -Raw | ConvertFrom-Json).libraries.PSObject.Properties
foreach ($library in $used | Where-Object { $_.Value.type -eq 'package' }) {
    $folder = Join-Path $packages ($library.Value.path -replace '/', '\')
    Get-ChildItem $folder -File | Where-Object Name -Match '^(license|notice|thirdpartynotices|third-party)' | ForEach-Object {
        Copy-Item $_.FullName "$licenses\$($library.Name -replace '/', '-')-$($_.Name)"
    }
}
& $Iscc /Qp "$PSScriptRoot\Almanac.iss"
exit $LASTEXITCODE
