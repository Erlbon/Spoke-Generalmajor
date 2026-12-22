**If you use 0.1.0, please update.** It has faults that can overwrite the wrong disk. This version fixes the ones found in a full review of the program, and Effigi reads and makes more kinds of image.

## Fixed: writing to the wrong place

These mostly concern disks that report no usable serial number, as many USB sticks, card readers and adapters do.

- **Effigi, Go on:** when Windows had given the disks other numbers since the copy was stopped, it could copy onto the original disk. It now checks that both disks are the ones you picked, and otherwise writes nothing.
- **Effigi, another disk of the same kind:** a stopped copy could go on on a different To disk of the same model and size, and be called done with part of it missing. It now starts from the beginning there.
- **Litmus:** the blocks saved by an interrupted probe could be put back on another drive. It now matches the drive more strictly, warns when it cannot be sure, and asks you to type a code first.
- **Disk Generalmajor:** the backup of the partition table could be saved on the very disk being changed. It now asks for a folder on another disk.
- **TestDisk-I:** after a search that was stopped early, it could write a table other than the one it showed. It now writes only after a search that has finished.

## New in Effigi

- **More kinds of image.** Made and read: .aff4 and .img.lz4. Read only: split raw images (.001, .002, ...), .ova, .simg and .img.bz2.
- **.vhdx straight from a disk**, as administrator, without a raw working copy first. It can be stopped and gone on with.
- **Failing disks:** the readable parts around a bad spot are looked for first, in larger pieces, before it is tried sector by sector.
- **Hidden space** on SATA and NVMe drives is looked for and reported, where the drive answers.

## Good to know

- A stopped copy from 0.1.0 starts from the beginning when either disk has no usable serial number. So does one where Windows gives such a disk a new ID, for example on another port.
- Blocks that Litmus 0.1.0 saved for a drive without a usable serial number are no longer offered. Their file stays where it is.
- A copy of a disk's used space into a .vhd, .img or .vhdx is not read back and compared afterwards. The notes of 0.1.0 said every image was.
- An .img.lz4 holds no checksum. Effigi compares it right after making it, but damage that comes later can go unnoticed.
- The fixes were tried on virtual disks, not yet on real ones.

Not in this release: Macrium images (.mrimgx), as the program that reads them is published nowhere.

The programs it starts come with it, each with its licence. The source of the two built for it, TestDisk and libewf, is in `Spoke-Generalmajor-0.1.1-tools-source.zip`.

Download and run `GeneralmajorSetup`, or unpack the zip and run `Generalmajor.exe`. It needs 64-bit Windows 10 or 11. The files are not signed yet, so Windows may warn the first time you start them.
