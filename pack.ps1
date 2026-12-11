# Builds the files of a release into .\release: the setup, the zip, and SHA256SUMS, which Roda's Spoke manager checks
# (2623B). The setup needs NSIS (https://nsis.sourceforge.io); without it, only the zip is made, except on GitHub.
# The programs in tools come with the publish (bundle\Bundle.targets); the first one downloads them.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
$name = "Spoke-Generalmajor-$version-win-x64"
if (Test-Path release) { Remove-Item release -Recurse -Force }
$dir = "$PSScriptRoot\release\$name"
dotnet publish src\Generalmajor.App\Generalmajor.App.csproj -c Release -o $dir -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw 'Building Generalmajor failed.' }
Get-ChildItem $dir -Filter *.pdb -Recurse | Remove-Item
Copy-Item README.md $dir
foreach ($need in 'Generalmajor.exe', 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'tools\licenses\SOURCE.txt', 'tools\testdisk', 'tools\ewf', 'tools\qemu', 'tools\python', 'tools\recuperabit', 'tools\WinDirStat', 'tools\pack') {
    if (-not (Test-Path "$dir\$need")) { throw "$need is not in the release." }
}
Compress-Archive $dir "release\$name.zip"

$makensis = @($env:MAKENSIS, (Get-Command makensis -ErrorAction SilentlyContinue).Source, "${env:ProgramFiles(x86)}\NSIS\makensis.exe") |
    Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if ($makensis) {
    $four = (@($version.Split('.')) + '0', '0')[0..3] -join '.'
    & $makensis /V2 /INPUTCHARSET UTF8 "/DVERSION=$version" "/DVERSION4=$four" "/DSRCDIR=$dir" "/DOUTFILE=$PSScriptRoot\release\GeneralmajorSetup-$version.exe" installer\Spoke-Generalmajor.nsi
    if ($LASTEXITCODE -ne 0) { throw 'Making the setup failed.' }
}
elseif ($env:GITHUB_ACTIONS) { throw 'NSIS is not here, so the setup cannot be made.' }
else { Write-Warning 'NSIS is not here, so no setup was made.' }
Remove-Item $dir -Recurse

# The form sha256sum writes: hash, two spaces, name, and a plain line feed.
$sums = Get-ChildItem release -File | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)`n" }
[IO.File]::WriteAllText("$PSScriptRoot\release\SHA256SUMS", -join $sums)
Get-ChildItem release
