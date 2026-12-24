# Get files and partitions back

Back to the [README](../README.md).

> [!WARNING]
> Stop using the disk now. Do not save, install or format anything on it. Each new file can overwrite an old one, and an
> overwritten file cannot come back.

| What happened | Use |
|---|---|
| You deleted a partition, and you have the saved partition table | [Put the old table back](disks.md#put-an-old-partition-table-back) |
| A partition is gone, or the disk looks empty | TestDisk-I |
| You formatted the disk | Salvage |
| The disk makes noises, is slow, or has read errors | First [copy every byte with Effigi](effigi.md). Then work on the copy |

In your normal Windows, both tools work only on image files. To work on a real disk, start the PC from the IanitorPE
rescue stick. Or make a raw `.img` file with **Copy every byte** in Effigi, and open that file.

## TestDisk-I: find lost partitions

To open it, choose the disk in Disk Generalmajor and press **Find lost partitions...**.

1. Choose the disk, or press **Open an image file...**.
2. Press **Search**. If it finds too little, press **Search deeper**. Searching only reads.
3. Press **Show files** to see if a partition is the right one.
4. Copy the files you need with **Copy the ticked to...**. Choose a folder on another disk.

You can stop here if you have your files. Writing the partitions back is a separate step.

### Write the partitions back

> [!WARNING]
> Copy your files off first, and compare the lists "Now on the disk" and "After writing". Partitions that are only in the
> first list disappear from the disk's table. **Put the old table back** undoes this, as long as you keep the saved table.

1. Tick each partition that you want on the disk, also the ones that are there now.
2. Press **Write the ticked partitions to the disk**.
3. For a disk, type the disk number. For an image file, there is nothing to type.
4. Press **Write**.

TestDisk-I saves the table that is on the disk now before it writes. It then reads the disk again to check the result.

### Mend a partition that does not open

> [!WARNING]
> Copy the files you need first, or work on a copy of the disk. A mend writes on the damaged partition. TestDisk-I saves
> the old parts to a folder first, but it has no button that puts them back.

| Button | What it does |
|---|---|
| **Mend the boot sector** | Copies the good backup of the partition's first sector over the bad one |
| **Rebuild the boot sector...** | Makes a new first sector when both are bad |
| **Mend the MFT** | Mends the list of files of an NTFS partition |

**Open the full TestDisk** starts the original program.

> [!WARNING]
> Use the full TestDisk only if you know it. It can change the disk without the checks and saved copies of this program.

## Salvage: files from a formatted disk

Salvage only reads the formatted disk. It rebuilds the folders and names from what the format left. It works for disks that
were NTFS before the format.

To open it, choose the disk in Disk Generalmajor and press **Recover formatted disk...**.

1. Choose the formatted disk, or press **Scan an image file...**.
2. Press **Scan the disk**. It can take hours. You can stop and go on later.
3. Tick the files and folders that you want.
4. Press **Change...** to choose where they go. Salvage refuses the formatted disk.
5. Press **Restore**. The files go into a new folder.

Open some of the files afterwards. A file that was partly overwritten has its name, but not its content.

If files are missing, press **Try PhotoRec for the rest**. PhotoRec finds photos, documents and other known kinds, also on
disks that were not NTFS. The files lose their names and folders.

> [!WARNING]
> Do not press **Scan again** or **Start again** if you want to keep the saved scan. The program asks first. If
> you press **Delete and scan**, it deletes that scan and reads the disk from the beginning. Restored files stay.
