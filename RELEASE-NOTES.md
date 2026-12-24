More questions before something is lost, and more checks of what was written.

## Before something is lost

- **Salvage** asks before a new scan deletes the saved one.
- **TestDisk-I:** you type the number of the disk before each write to a disk, and for **Set active**. **Set active** also saves the partition table first.
- **Check** and **Repair disk** stop if the drive letter now belongs to another drive.
- **Table backup:** an old GPT is no longer taken for the table of an MBR disk.
- The questions and warnings have clearer words.

## Checks

- **Effigi** can read a copy of the used space (`.vhd`, `.img` or `.vhdx`) back and compare it. Turn on the tick **Afterwards, read the copy back and compare it**.
- New `.img.lz4` files have a checksum.
- **Salvage** names a restored file as damaged when parts of it could not be read.
- **TestDisk-I** reads the disk again after a time-out or a crash, to tell you what was written.
- **Litmus** and **PhotoRec** tell you when something fails.

## Other fixes

- **Format** works on drives that Windows cannot lock. Programs with open files on that drive lose them, and the question says so.
- **Salvage** shows the partitions of disks with sectors of 4096 bytes.
- **Viper** also tells a drive that cannot be read to erase itself. It says why a countdown stopped.
- The main window stays usable while it reads the disks.
- The user guide is new, in short pages.

The programs it starts come with it, each with its licence. The source of the two built for it, TestDisk and libewf, is in `Spoke-Generalmajor-0.1.2-tools-source.zip`.

Download and run `GeneralmajorSetup`, or unpack the zip and run `Generalmajor.exe`. It needs 64-bit Windows 10 or 11. The files are not signed yet, so Windows may warn the first time you start them.
