The first release of Generalmajor: Ianitor's disk tools as a program of their own, for Roda.

- **Disk Generalmajor:** every disk and partition. Letters, format, resize, new, delete, check, and disk health.
- **Disk space:** what fills a drive, as a map.
- **Litmus:** is this USB stick or SD card as big as it says.
- **TestDisk-I:** finds lost partitions, with Ianitor's own build of TestDisk.
- **Salvage:** gets files back from a formatted disk.
- **Effigi:** copies a disk to a new one, or to an image file: .vhd, .vhdx, .img, .qcow2, .vmdk, .vdi, .hdd, .img.zst, E01 and Clonezilla folders. Every image is read back and checked.
- **Viper:** wipes a disk.

It opens without administrator rights and can then only look. *Restart as administrator* turns the changing buttons on, and anything that could lose data asks you to type the disk or drive first.

The programs it starts come with it, each with its licence. The source of the two built for it, TestDisk and libewf, is in `Spoke-Generalmajor-0.1.0-tools-source.zip`. Not in this release: Macrium images (.mrimgx), as the program that reads them is published nowhere.

Download and run `GeneralmajorSetup`, or unpack the zip and run `Generalmajor.exe`. It needs 64-bit Windows 10 or 11. The files are not signed yet, so Windows may warn the first time you start them.
