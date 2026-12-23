# Spoke-Generalmajor

Disk Generalmajor and its tools for [Roda](https://github.com/Erlbon/Roda): the disks and partitions of a PC, in one program. Like every Roda Spoke, it has a repository and a licence of its own: Apache 2.0.

`Generalmajor.exe` is one self-contained file for 64-bit Windows 10 or 11; the PC needs no .NET. A release has a setup, `GeneralmajorSetup`, which installs it for you alone without administrator, and a zip; Roda's Spoke manager knows both.

**It can erase disks.** It opens without administrator rights and can then only look. *Restart as administrator* turns the changing buttons on. Anything that could lose data on a disk asks you to type the disk or drive first, and the partition table is saved before it is changed. Two things ask with a plain question: Litmus's size probe, which puts back what it writes over, and TestDisk-I's changes to an image file you opened.

| Window | What it does | `--tool` |
|---|---|---|
| Disk Generalmajor | Every disk and partition: letters, format, resize, new, delete, check, health | (none) |
| Disk space | What fills a drive, as a map | `diskspace` |
| Litmus | Is this USB stick or SD card as big as it says | `fakecheck` |
| TestDisk-I | Finds lost partitions | `testdisk` |
| Salvage | Gets files back from a formatted disk | `unformat` |
| Effigi | Copies a disk to a new one, or to an image file | `effigi` |
| Viper | Wipes a disk | `footgun` |

The main window opens the others with the disk you chose.

## What it refuses

As in Ianitor, where each tool comes from: outside the rescue stick (IanitorPE), Viper wipes and Effigi copies only onto virtual disks (or, for Effigi, into image files), Litmus tests only virtual disks, TestDisk-I writes only to image files, and Salvage scans only image files.

## Image files in Effigi

| | Kinds |
|---|---|
| Read | .vhd, .img (and .raw, .dd, .bin, .iso), split raw (.001, .002, …), .vhdx, .qcow2, .vmdk, .vdi, .hdd, .dmg, .ova, .simg, .qed, .qcow, bochs, cloop, .img.gz, .img.xz, .img.zst, .img.lz4, .img.bz2, .E01, .Ex01, .aff4, Clonezilla folders |
| Made | .vhd, .img, .vhdx, .qcow2, .vmdk, .vdi, .hdd, .img.zst, .img.lz4, .E01, .Ex01, .aff4, Clonezilla folders |

An image that is converted or packed is read back and compared before it is called done. A copy of a disk's used space that goes straight into a .vhd, .img or .vhdx is compared only when you tick *Afterwards, read the copy back and compare it*: each piece is then compared with what was read from the disk. A copy of every byte has a tick of its own, which reads the disk a second time. When running as administrator against a physical disk, .vhdx is written directly as a dynamic VHDX via Windows VirtDisk (supporting both 512-byte and 4Kn disks without a raw working copy); other kinds that are not .vhd or .img go by way of a raw working file (or stream directly for .img.zst when space is tight). An .aff4 stores SHA-256 and SHA-512 hashes plus case metadata inside the file itself. An .E01 stores an MD5 of the disk and what was typed about the case; a text report beside it adds its SHA-256. Ex01 is experimental: its author, libewf, calls writing it work in progress. Clonezilla is experimental: the folders follow its published format, but no real Clonezilla has made or restored one for Effigi yet.

## Other programs it uses

They are in the folder `tools` beside `Generalmajor.exe`, put there by `dotnet publish`, with their licences in `tools\licenses`. Keep the folder with the program: without one of them, the buttons that need it are grey and say so.

| Folder | For |
|---|---|
| `tools\testdisk` | TestDisk-I: Ianitor's own build of TestDisk, the only one it starts; Salvage: PhotoRec |
| `tools\recuperabit`, `tools\python` | Salvage: RecuperaBit, which is Python |
| `tools\qemu`, `tools\pack` | Effigi: qemu-img, zstd and xz |
| `tools\ewf` | Effigi: libewf's programs for E01 files |
| `tools\WinDirStat` | Disk space: *Open in WinDirStat* |

`bundle\Bundle.targets` names where each comes from and its fingerprint: a file with another one stops the build. One of Ianitor's is not here, as it is published nowhere: `img_to_vhdx` (Macrium images).

## Build

```powershell
dotnet build Spoke-Generalmajor.slnx -c Release
dotnet test Spoke-Generalmajor.slnx -c Release
dotnet publish src\Generalmajor.App\Generalmajor.App.csproj -c Release -o publish
```

The first publish downloads the programs for `tools` (about 40 MB); `-p:NoBundle=true` leaves them out.

`pack.ps1` makes a release's files in `release`: the zip, the setup (with [NSIS](https://nsis.sourceforge.io)), the source of the two programs built for Generalmajor, and `SHA256SUMS`. Pushing a tag such as `v0.1.0` has GitHub do the same and publish them, with `RELEASE-NOTES.md`. That source, of TestDisk and libewf, is `Spoke-Generalmajor-<version>-tools-source.zip`. `pack.ps1` takes it from release v0.1.0, so that release must stay; when `bundle\testdisk.zip` or `bundle\ewf.zip` is built anew, `pack.ps1` stops until it names an archive with the new source.

The tests use pretend disks and ordinary files; they never open a disk. Those named `With_the_programs_...` run the real qemu-img, zstd, xz, libewf's and Salvage's Python worker, from `publish\tools` or the folder in the environment variable `GENERALMAJOR_TOOLS`; without them they fail if that variable is set, as it is in a release, and otherwise pass without testing anything. `Generalmajor.exe --fake tests\Generalmajor.Tests\data\disks.json` opens the window on pretend disks, and `--render <file.png>` with it draws the window without showing it.

`tests\Generalmajor.VirtualDiskTest` is run by hand, as administrator, with an empty folder as its argument: it makes virtual disks there, tries every change on them, and refuses any other disk. It shows nothing; what it found is in `log.txt` in that folder.

## The window's look

The look is Ianitor's, measure for measure, and is kept as it is there. The colours follow the theme picked in Roda.
