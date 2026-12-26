# Spoke-Generalmajor

Disk Generalmajor shows and changes the disks and partitions of a Windows PC. Its tools copy a disk, wipe a disk, test a
USB stick, and get lost files and partitions back. It works alone, and it is also a Spoke of
[Roda](https://github.com/Erlbon/Roda).

## Download

Get the newest version from the [releases page](https://github.com/Erlbon/Spoke-Generalmajor/releases/latest):

| File | What it is |
|---|---|
| `GeneralmajorSetup-<version>.exe` | The setup. It installs the program for you alone and needs no administrator rights |
| `Spoke-Generalmajor-<version>-win-x64.zip` | The program without a setup. Unpack the whole zip into a folder |
| `Spoke-Generalmajor-<version>-win-x64-net10.zip` | A smaller zip for Roda, which has .NET 10 for it |

The Spoke manager in Roda can also install it.

The files have no digital signature, so Windows can show a warning when you start them. `SHA256SUMS` on the same page has
the checksum of each file.

## What it can do

| Window | What it does |
|---|---|
| **Disk Generalmajor** | Shows every disk and partition, and their health. Makes, formats, resizes, deletes and checks partitions |
| **Disk space** | Shows what fills a drive, as a map |
| **Effigi** | Copies a disk to another disk or to an image file. Converts image files |
| **Viper** | Wipes a whole disk, so that nobody can read the old files |
| **Litmus** | Tests if a USB stick or SD card is as big as it says |
| **TestDisk-I** | Finds lost partitions and writes them back |
| **Salvage** | Gets files back from a formatted disk |

The main window opens the other windows with the disk that you chose.

## What you need

- Windows 10 or 11, 64-bit. You do not need to install .NET.
- Administrator rights to change a disk. Without them, you can only look.
- For some tools, IanitorPE: the rescue stick that you make with [Ianitor](https://erlbon.github.io/ianitor/).

Only Disk Generalmajor itself changes real disks from your normal Windows. The other tools work on less there:

| Tool | In your normal Windows |
|---|---|
| **Viper** | Wipes only virtual disks |
| **Effigi** | Reads real disks. Writes only to image files and virtual disks |
| **Litmus** | Tests only virtual disks |
| **TestDisk-I** | Reads and changes only image files |
| **Salvage** | Scans only image files |

On the rescue stick, these tools work on real disks.

## Before you change a disk

> [!WARNING]
> Copy the files you need to another disk before you change anything. This program can erase whole disks. A format, a
> wipe, and a copy onto a disk cannot be undone. No erased file goes to the Recycle Bin.

- **Read the question before you type.** It names the disk or partition and says what is lost.
- **Compare the model and the size with the disk you mean.** Windows can give a disk another number after a restart.
- **Unplug the disks that you do not want to change.**
- **Keep the copy of the partition table.** The program saves it before it changes the table. It can bring back a deleted
  partition, but not formatted or overwritten files.

## First steps

1. Start **Disk Generalmajor** from the Start menu. From the zip, start `Generalmajor.exe`.
2. Click a disk or a partition on the page **Disks** to see its details. This changes nothing.
3. Open the page **Disk health** to see if a disk is failing.
4. To make changes, press **Restart as administrator**.
5. Read the page below for the tool you want to use.

## More help

- [Disks and partitions](https://github.com/Erlbon/Spoke-Generalmajor/blob/main/docs/disks.md): format, resize, delete, repair, and put an old partition table back
- [Copy a disk with Effigi](https://github.com/Erlbon/Spoke-Generalmajor/blob/main/docs/effigi.md): disks, image files, and the kinds of image it knows
- [Wipe a disk with Viper](https://github.com/Erlbon/Spoke-Generalmajor/blob/main/docs/viper.md)
- [Test a USB stick or SD card with Litmus](https://github.com/Erlbon/Spoke-Generalmajor/blob/main/docs/litmus.md)
- [Get files and partitions back](https://github.com/Erlbon/Spoke-Generalmajor/blob/main/docs/recover.md) with TestDisk-I and Salvage
- [Disk space, your saved files, updates, and the other programs it uses](https://github.com/Erlbon/Spoke-Generalmajor/blob/main/docs/files-and-programs.md)
- [For developers](https://github.com/Erlbon/Spoke-Generalmajor/blob/main/docs/DEVELOPING.md): build, tests and releases

Questions, bugs and ideas: [open an issue](https://github.com/Erlbon/Spoke-Generalmajor/issues). For a security problem,
do not open an issue: read [how to report it](https://github.com/Erlbon/Spoke-Generalmajor/security/policy).

## Licence

Apache License 2.0, see [LICENSE](LICENSE). The other programs in the download have licences of their own, see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
