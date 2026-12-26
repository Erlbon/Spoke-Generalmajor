# Builds the files of a release into .\release: the setup, the zip, a small zip without .NET for Roda, which gives its Spokes
# one .NET 10 to share, and SHA256SUMS, which Roda's Spoke manager checks (2623B). The source of the GPL tools built for it goes beside them. The setup needs NSIS (https://nsis.sourceforge.io); without it, only the zip is made, except on GitHub.
# The programs in tools come with the publish (bundle\Bundle.targets); the first one downloads them.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
$name = "Spoke-Generalmajor-$version-win-x64"
if (Test-Path release) { Remove-Item release -Recurse -Force }
$dir = "$PSScriptRoot\release\$name"

# The source is the archive of v0.1.0, for as long as these are the programs built from it. Others need their own source published first.
foreach ($built in @('testdisk.zip', 'D9BA0907EFC9E47A8B6F00F355DA7E0FA34B44A94C4D74F02552F44422E3205B'), @('ewf.zip', '204B8B4A28B3CE201469ACF906277996B6F4749EE1E4B354B55D7DD22C0F5950')) {
    if ((Get-FileHash "bundle\$($built[0])").Hash -ne $built[1]) { throw "$($built[0]) was built anew: the source archive in pack.ps1 is not its source." }
}
$source = "$PSScriptRoot\bundle\obj\tools-source-4c3881c02aaa.zip"
if (-not (Test-Path $source)) {
    New-Item -ItemType Directory -Force (Split-Path $source) | Out-Null
    Invoke-WebRequest 'https://github.com/Erlbon/Spoke-Generalmajor/releases/download/v0.1.0/Spoke-Generalmajor-0.1.0-tools-source.zip' -OutFile $source -UseBasicParsing
}
if ((Get-FileHash $source).Hash -ne '4C3881C02AAA6EDF62D39C1EF281CF2446EBD897F91220DED3E672BE6E79BC7F') { throw "$source is not the source archive it should be. Delete it and try again." }

foreach ($withDotNet in $true, $false) {
    $to = if ($withDotNet) { $dir } else { "$dir-net10" }
    dotnet publish src\Generalmajor.App\Generalmajor.App.csproj -c Release --self-contained $withDotNet.ToString().ToLowerInvariant() -o $to -p:DebugType=none
    if ($LASTEXITCODE -ne 0) { throw 'Building Generalmajor failed.' }
    Get-ChildItem $to -Filter *.pdb -Recurse | Remove-Item
    Copy-Item README.md $to
    foreach ($need in 'Generalmajor.exe', 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'tools\licenses\SOURCE.txt', 'tools\testdisk', 'tools\ewf', 'tools\qemu', 'tools\python', 'tools\recuperabit', 'tools\WinDirStat', 'tools\pack') {
        if (-not (Test-Path "$to\$need")) { throw "$need is not in the release." }
    }
    Compress-Archive $to "$to.zip"
}
Copy-Item $source "release\Spoke-Generalmajor-$version-tools-source.zip"

$makensis = @($env:MAKENSIS, (Get-Command makensis -ErrorAction SilentlyContinue).Source, "${env:ProgramFiles(x86)}\NSIS\makensis.exe") |
    Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if ($makensis) {
    $four = (@($version.Split('.')) + '0', '0')[0..3] -join '.'
    & $makensis /V2 /INPUTCHARSET UTF8 "/DVERSION=$version" "/DVERSION4=$four" "/DSRCDIR=$dir" "/DOUTFILE=$PSScriptRoot\release\GeneralmajorSetup-$version.exe" installer\Spoke-Generalmajor.nsi
    if ($LASTEXITCODE -ne 0) { throw 'Making the setup failed.' }
}
elseif ($env:GITHUB_ACTIONS) { throw 'NSIS is not here, so the setup cannot be made.' }
else { Write-Warning 'NSIS is not here, so no setup was made.' }
Remove-Item $dir, "$dir-net10" -Recurse

# The form sha256sum writes: hash, two spaces, name, and a plain line feed.
$sums = Get-ChildItem release -File | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)`n" }
[IO.File]::WriteAllText("$PSScriptRoot\release\SHA256SUMS", -join $sums)
Get-ChildItem release
