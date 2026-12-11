# Spoke-Generalmajor

Disk Generalmajor and its tools for [Roda](https://github.com/Erlbon/Roda): the disks and partitions of a PC, in one program. Like every Roda Spoke, it has a repository and a licence of its own: Apache 2.0.

`Generalmajor.exe` is one self-contained file for 64-bit Windows 10 or 11; the PC needs no .NET.

**It can erase disks.** It opens without administrator rights and can then only look. *Restart as administrator* turns the changing buttons on. Anything that could lose data asks you to type the disk or drive first, and the partition table is saved before it is changed.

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

## Other programs it uses

These are not included. Put each in a folder of its own under `tools` beside `Generalmajor.exe`; without it, the buttons that need it are grey and say so.

| Folder | For |
|---|---|
| `tools\testdisk` | TestDisk-I: Ianitor's own build of TestDisk (`testdisk_win.exe`); Salvage: PhotoRec |
| `tools\recuperabit` | Salvage: RecuperaBit, with Python |

## Build

```powershell
dotnet build Spoke-Generalmajor.slnx -c Release
dotnet test Spoke-Generalmajor.slnx -c Release
dotnet publish src\Generalmajor.App\Generalmajor.App.csproj -c Release -o publish
```

The tests use pretend disks and ordinary files; they never open a disk. `Generalmajor.exe --fake tests\Generalmajor.Tests\data\disks.json` opens the window on pretend disks, and `--render <file.png>` with it draws the window without showing it.

## The window's look

The look is Ianitor's, measure for measure, and is kept as it is there. The colours follow the theme picked in Roda.
