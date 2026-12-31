# Disk space, saved files and other programs

Back to the [README](../README.md).

## Disk space

**Disk content...** opens the window **Disk space**, a map of the folders and files that fill a drive. It only reads: it
cannot delete anything.

- **Find** looks for folders and files by name.
- **Save list** saves the list as a text file, or as a CSV file for a spreadsheet.
- **Open in Explorer** opens the folder in File Explorer. If Dossier is installed, the button is **Open in Dossier**.
- **Open in WinDirStat** opens the folder in another program.

> [!WARNING]
> Take care in WinDirStat: it can delete files. It asks first. Read there if the files go to the Recycle Bin (the Trash on
> Linux and macOS) or are gone for good.

## Where your saved files are

On an installed PC, the files are in `Home\<your user name>\Generalmajor` in the Roda folder (usually `C:\Roda`). Without
Roda on the PC, they are in `%LOCALAPPDATA%\Spoke-Generalmajor`. Generalmajor moves the files from there when it finds Roda.


| Folder | What is in it |
|---|---|
| `logs` | The logs of checks and repairs, the certificates of Viper, and the blocks that Litmus saves during a probe |
| `reports` | The reports of Litmus |
| `copies` | The logs and progress of Effigi |
| `scans` | The saved scans of Salvage |

On the rescue stick, they are in the folder `ianitorpe` on the stick. Effigi and Salvage also use the stick in your normal
Windows when it is plugged in. The copies of partition tables go to the stick, or to the folder that you chose.

These files name your disks, with their serial numbers. Read a file before you send it to someone.

## Update and uninstall

> [!WARNING]
> Do not keep files of your own in the folder `tools` of the program. An update and the uninstall delete that whole folder,
> not to the Recycle Bin. There is no way back.

To update, run the new setup. To uninstall, remove **Generalmajor** in the list of installed apps in the Windows settings. Your saved files, logs and
reports stay on the PC. Delete the folder above yourself if you do not want them.

## Other programs it uses

These programs are in the folder `tools` beside `Generalmajor.exe`, with their licences in `tools\licenses`. Keep the folder
with the program. If one is missing, the buttons that need it are grey and say why.

| Folder | For |
|---|---|
| `tools\testdisk` | TestDisk-I: a build of TestDisk made for Ianitor, the only one it starts. Salvage: PhotoRec |
| `tools\recuperabit`, `tools\python` | Salvage: RecuperaBit, which is written in Python |
| `tools\qemu`, `tools\pack` | Effigi: qemu-img, zstd and xz |
| `tools\ewf` | Effigi: the programs of libewf, for E01 files |
| `tools\WinDirStat` | Disk space: **Open in WinDirStat** |
