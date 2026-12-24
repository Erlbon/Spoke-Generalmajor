# Disks and partitions

Back to the [README](../README.md).

The page **Disks** shows every disk and its partitions. Click one to see its details and its buttons. Without
administrator rights you can only look: press **Restart as administrator** to turn on the buttons that change a disk.

Changes here are made on your real disks, also in your normal Windows.

> [!NOTE]
> These pages describe the newest code. In version 0.1.1 some questions have other words, and **Set active** does not ask
> you to type the disk number.

## The questions

Before most changes, the program shows the disk and what is lost. You then type a number or a letter:

| You type | For |
|---|---|
| The disk number | **Initialise**, **New partition**, **Set active**, **Restore partition table...** |
| The drive letter | **Format...**, **Resize...**, **Delete...**, **Repair disk...** |
| The partition number, when it has no letter | **Format...**, **Resize...**, **Delete...** |

**Take offline** and **Remove letter** ask a plain question. These buttons act at once, without a question: **Bring
online**, **Set read-only**, **Clear read-only**, **Assign letter** and **Change letter**. None of these erases files.

## The copy of the partition table

The partition table is the list of the partitions on a disk. The program saves it before **Initialise**,
**New partition**, **Resize...**, **Delete...** and **Set active**. It does not save it before a format.

The copy goes to the rescue stick when one is plugged in. Otherwise, you choose a folder on another disk. If the copy
cannot be saved, the program asks before it goes on.

The copy holds only the list, not your files.

> [!WARNING]
> Do not press **Continue without backup** if you want a way back. Without the copy, this program cannot put the old table
> back.

## Format a partition

> [!WARNING]
> Copy the files you need to another disk first. A format erases every file on the partition and cannot be undone. The
> program makes no copy first. It also formats when programs have files open there: those programs lose unsaved work.

1. Close the programs that use the partition.
2. Choose the partition and press **Format...**.
3. Type the file system: NTFS for Windows, exFAT for a USB stick that other devices use, FAT32 for old devices.
4. Type a name for the partition, or leave it empty.
5. Read the question and compare the disk and the size.
6. Type the letter or number it asks for, and press **Format**.

It is a quick format. Parts of the old files stay on the disk until something overwrites them. Use
[Viper](viper.md) if nobody must be able to read them.

If you formatted the wrong partition, stop using that disk at once. [Salvage](recover.md) can find some of the files.

## Delete a partition

> [!WARNING]
> Copy the files you need to another disk first. You lose the partition and all its files. The only way back is the saved
> partition table, and it works only while nothing new is written to that space.

1. Choose the partition and press **Delete...**.
2. Read the question. A line that starts with **WARNING:** means that the PC can fail to start afterwards.
3. Type the letter or number it asks for, and confirm.

## Resize a partition

> [!WARNING]
> Copy the files you need to another disk first, and do not switch the PC off. A resize that fails can lose every file on
> the partition. The saved partition table does not bring files back.

1. Choose the partition and press **Resize...**. The program asks Windows for the smallest and largest size.
2. Type the new size.
3. Type the letter or number it asks for, and confirm.

## Make a new partition

> [!WARNING]
> Do not do this if you want files back from a deleted partition in the free space. The new partition is formatted, and
> that overwrites a part of the old files. This cannot be undone.

1. Choose the disk and press **New partition**.
2. Type the disk number and press **Create**.

The new partition fills the largest free space on the disk. It is NTFS and gets the next free letter.

## Initialise a disk

A new or wiped disk has no partition table. **Initialise GPT** or **Initialise MBR** gives it an empty one.

> [!WARNING]
> Do this only on a new or wiped disk. If the disk held files, they become much harder to get back. There is usually no
> old table to put back. To get files back, use [TestDisk-I or Salvage](recover.md) instead.

1. Choose the disk and press **Initialise GPT**. Use **Initialise MBR** only for an old PC or device that needs it.
2. Type the disk number and confirm.

## Set a partition active

This is only for MBR disks. A PC that starts in BIOS mode starts from the active partition.

> [!WARNING]
> Do not set a partition active if it holds no start files. The PC then does not start from this disk. To undo it, set the
> old partition active again, if necessary from the rescue stick.

1. Choose the partition and press **Set active**.
2. Type the disk number and confirm.

## Check and repair

**Check disk** looks for errors and changes nothing. **Repair disk...** also mends them, with the Windows program chkdsk.

> [!WARNING]
> Copy the files you need to another disk before a repair. A repair cannot be undone, and you cannot stop it. It can move
> damaged files into the folder `FOUND.000`, or cut them short. On a failing disk, copy the disk first with
> [Effigi](effigi.md).

1. Close the programs that use the drive.
2. Choose the partition and press **Repair disk...**.
3. Type the drive letter and confirm.
4. Leave the PC on until the repair is done. It goes on if you close the window.

**Open the log** shows what the check or repair found.

## Take a disk offline, or remove a letter

> [!WARNING]
> Close the programs that use the disk first. They lose access to it at once, and can lose unsaved work. No saved file is
> erased. **Bring online** or **Assign letter** gives the disk or the letter back.

**Take offline** hides the whole disk from Windows. **Remove letter** hides one partition from File Explorer.

**Set read-only** stops all writing to the disk until you press **Clear read-only**.

## Put an old partition table back

> [!WARNING]
> Do not do this if you made partitions since the copy was saved and want to keep them. They disappear from the table. It
> does not bring back formatted or overwritten files, and it does not undo a resize.

1. Choose the disk and press **Restore partition table...**.
2. Choose the copy by its date.
3. Compare the disk and the partitions in the question.
4. Type the disk number and confirm.

The program first saves the table that is on the disk now, so you can go back to it. During the change, the disk is
offline. Afterwards, the program reads the table again to check it.

If a disk has no serial number, the program asks for its size in GB. It then offers only the newest copy for the same
model and size. It cannot put a table back on a dynamic disk.

## Disk health and the report

The page **Disk health** shows what each disk says about itself. If a disk has read errors or says that it is failing,
copy it first. Do not repair it before that.

**Save report...** saves a text file with your disks and partitions. It holds serial numbers: read it before you send it
to someone. **Refresh** reads the disks again.
