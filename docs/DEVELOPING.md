# Spoke-Generalmajor for developers

Back to the [README](../README.md).

Like every Roda Spoke, it has a repository and a licence of its own: Apache 2.0. `Generalmajor.exe` is one self-contained
file for 64-bit Windows 10 or 11; the PC needs no .NET. The one that Roda gets uses the .NET that its Spokes share.

## The windows and `--tool`

| Window | `--tool` |
|---|---|
| Disk Generalmajor | (none) |
| Disk space | `diskspace` |
| Litmus | `fakecheck` |
| TestDisk-I | `testdisk` |
| Salvage | `unformat` |
| Effigi | `effigi` |
| Viper | `footgun` |

## What it refuses

As in Ianitor, where each tool comes from, the tools do less outside the rescue stick (IanitorPE):

- Viper wipes only virtual disks.
- Effigi copies only onto virtual disks or into image files.
- Litmus tests only virtual disks.
- TestDisk-I writes only to image files.
- Salvage scans only image files.

Anything that could lose data on a disk asks for the disk or drive to be typed first. The partition table is saved before
it is changed. Two things ask with a plain question: Litmus's size probe, which puts back what it writes over, and
TestDisk-I's changes to an image file that the user opened.

## Images in Effigi

- `.vhdx` from a physical disk, as administrator, is written directly as a dynamic VHDX through Windows VirtDisk. It
  supports 512-byte and 4Kn disks and needs no raw working copy.
- Other kinds that are not `.vhd` or `.img` go by way of a raw working file. `.img.zst` is streamed directly when space is
  tight.
- With **Afterwards, read the copy back and compare it**, each piece is compared with what was read from the disk.
- Ex01 is experimental: its author, libewf, calls writing it work in progress.
- Clonezilla is experimental: the folders follow its published format, but no real Clonezilla has made or restored one for
  Effigi yet.

## Build

```powershell
git submodule update --init
dotnet build Spoke-Generalmajor.slnx -c Release
dotnet test Spoke-Generalmajor.slnx -c Release
dotnet publish src\Generalmajor.App\Generalmajor.App.csproj -c Release -o publish
```

`dotnet publish` puts the other programs in `tools`. The first publish downloads them (about 40 MB); `-p:NoBundle=true`
leaves them out. `bundle\Bundle.targets` names where each comes from and its fingerprint: a file with another fingerprint
stops the build. One of Ianitor's is not here, as it is published nowhere: `img_to_vhdx` (Macrium images).
What each folder is for is in [Other programs it uses](files-and-programs.md#other-programs-it-uses).

## Tests

The tests use pretend disks and ordinary files; they never open a disk.

The tests named `With_the_programs_...` run the real qemu-img, zstd, xz, the programs of libewf, and Salvage's Python
worker. They take them from `publish\tools`, or from the folder in the environment variable `GENERALMAJOR_TOOLS`. Without
the programs, they fail if that variable is set, as it is in a release. Otherwise they pass without testing anything.

`Generalmajor.exe --fake tests\Generalmajor.Tests\data\disks.json` opens the window on pretend disks. With
`--render <file.png>` too, it draws the window without showing it.

> [!WARNING]
> Give the test below an empty folder and run it as administrator only on a test PC. It makes, formats and wipes virtual
> disks. It refuses any disk that it did not make itself.

`tests\Generalmajor.VirtualDiskTest` is run by hand, with that folder as its argument. It tries every change on virtual
disks in the folder. It shows nothing: what it found is in `log.txt` there.

## Releases

`pack.ps1` makes the files of a release in the folder `release`:

- the zip
- a smaller zip, whose name ends in `-net10`, which runs on the .NET that Roda's Spokes share
- the setup (with [NSIS](https://nsis.sourceforge.io))
- `Spoke-Generalmajor-<version>-tools-source.zip`, the source of the two programs built for Generalmajor: TestDisk and
  libewf
- `SHA256SUMS`

To make a release:

1. Set the version in `Directory.Build.props`.
2. Write the release notes in `RELEASE-NOTES.md`, and name the version there.
3. Open a pull request. GitHub tests, packs and starts the program on Windows.
4. Merge it. GitHub does the same again and then publishes the release. If a test fails, it publishes nothing.

`pack.ps1` takes the source zip from release v0.1.0, so that release must stay. When `bundle\testdisk.zip` or
`bundle\ewf.zip` is built anew, `pack.ps1` stops until it names an archive with the new source.

`README.md` is in the zip and the setup, but `docs` is not. So `README.md` links to these pages by their full address.

## The window's look

WPF windows with Roda's look: buttons, fields, borders, scroll bar and typefaces come from the submodule `Roda-Look`. What the pages
say and ask is Ianitor's. The colours follow the theme picked in Roda; without Roda they follow Windows' light or dark.
