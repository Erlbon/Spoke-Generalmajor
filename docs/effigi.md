# Copy a disk with Effigi

Back to the [README](../README.md).

Effigi copies a disk (the From disk) to another disk or to an image file (the To side). It also converts one kind of image
file to another. It only reads the From disk. During the copy, it sets that disk read-only, and afterwards sets it back.

To open it, choose a disk in Disk Generalmajor and press **Copy to a new disk...**. To read a disk, Effigi needs
administrator rights.

In your normal Windows, Effigi copies only to an image file or to a virtual disk. To copy to a real disk, start the PC
from the IanitorPE rescue stick.

## Two kinds of copy

| | Copy of the used space (the normal way) | **Copy every byte** |
|---|---|---|
| Reads | Only the parts that hold files | The whole disk, also the empty space |
| Use it for | A new disk for your PC | TestDisk-I, or evidence |
| Partitions | Can grow to fill a larger disk | Stay as they are |
| The disk's identity | The copy gets a new one | The copy keeps the old one |
| Afterwards | The To disk is ready to use | The To disk stays offline, so that nothing writes to it |

## Copy to a disk

> [!WARNING]
> Compare the To disk's model, size and serial number before you go on. Everything on the To disk is erased and
> overwritten. This cannot be undone, also not when you stop a copy that has begun.

1. Choose the From disk.
2. Choose the To disk. It must be at least as large as the From disk, with the same sector size.
3. Press **Next: check and confirm**.
4. Read the text and compare both disks.
5. Type the code that the window shows. It is the end of the To disk's serial number, or a code made for this copy.
6. Press **Copy**. For 10 seconds, you can still press **Stop** before anything is written.

A copy of the used space does not overwrite the rest of the To disk. Old files can stay there. If nobody must be able to read
them, wipe the disk with [Viper](viper.md) first.

If you stop a copy, what is copied stays. You cannot use the copy yet, and the old files on the To disk are lost. Choose
the same two disks again to go on. **Start fresh** begins again from the start.

If a spot on the From disk cannot be read, Effigi fills it with zeros in the copy. It names the files that this damages.

## Copy to an image file

An image file holds a whole disk in one file. Choose a file as the To side, then follow the same steps. There is no code
to type, because no disk is erased. Effigi does not overwrite an image file: if the name is in use, choose another one.

> [!WARNING]
> Keep image files in a safe place. An image holds every file on the disk, and Effigi does not lock it with a password. An
> image of every byte also holds parts of deleted files.

## Convert an image file

Choose an image file as the From side and another kind as the To side. The source file does not change. If you stop a
convert, Effigi deletes the half file.

## Is the copy good?

| What you made | How it is checked |
|---|---|
| An image that is converted or packed | Always: Effigi reads it back and compares it |
| A copy of the used space to `.vhd`, `.img` or `.vhdx` | Only with **Afterwards, read the copy back and compare it** |
| A copy of every byte | Only with **Afterwards, compare the copy with the From disk (reads the From disk a second time)** |

Turn on the tick when you want to erase the From disk later. Version 0.1.1 does not have the tick for a copy of the used
space.

> [!WARNING]
> Keep the From disk until you have opened files from the copy, or started the PC from it. If the copy is bad and the From
> disk is erased, there is no way back.

## The kinds of image

| | Kinds |
|---|---|
| Reads | `.vhd`, `.img` (and `.raw`, `.dd`, `.bin`, `.iso`), split raw (`.001`, `.002`, ...), `.vhdx`, `.qcow2`, `.vmdk`, `.vdi`, `.hdd`, `.dmg`, `.ova`, `.simg`, `.qed`, `.qcow`, bochs, cloop, `.img.gz`, `.img.xz`, `.img.zst`, `.img.lz4`, `.img.bz2`, `.E01`, `.Ex01`, `.aff4`, Clonezilla folders |
| Makes | `.vhd`, `.img`, `.vhdx`, `.qcow2`, `.vmdk`, `.vdi`, `.hdd`, `.img.zst`, `.img.lz4`, `.E01`, `.Ex01`, `.aff4`, Clonezilla folders |

- **`.vhdx` and `.vhd`**: Windows can open these itself, in Disk Management.
- **`.vhdx` from a disk**: Effigi writes it directly, through Windows. This works for disks with sectors of 512 bytes and
  of 4096 bytes.
- **Most other kinds**: Effigi first makes a raw working file, so you need more free space. For `.img.zst`, it can work
  without that file when there is little space.
- **`.aff4`**: stores SHA-256 and SHA-512 checksums, and what you typed about the case.
- **`.E01`**: stores an MD5 checksum and what you typed about the case. A text report beside it has the SHA-256 checksum.

> [!NOTE]
> Do not use `.Ex01` or a Clonezilla folder as your only copy: both are experimental. The makers of libewf, which writes
> `.Ex01`, call that part unfinished. No real Clonezilla has yet opened or made a folder for Effigi.

Effigi cannot read Macrium images.
