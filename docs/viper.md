# Wipe a disk with Viper

Back to the [README](../README.md).

Viper erases a whole disk, so that nobody can read the old files. Use it before you sell a disk or give it away.

In your normal Windows, Viper wipes only virtual disks. To wipe a real disk, start the PC from the IanitorPE rescue stick.
Viper refuses the rescue stick, the disk with the running Windows, and a disk that another tool uses.

## Ways to wipe

Viper offers only the ways that the disk can do.

| Way | What it does |
|---|---|
| **Drive's own erase** | The drive erases itself. Best for an SSD. You cannot stop it |
| **Overwrite: 1 pass of random data** | Viper writes over every part of the disk. Enough for a hard disk |
| **Overwrite: 3 passes, DoD 5220.22-M** | For paperwork that names it. It is not safer than one pass |

> [!WARNING]
> Do not overwrite an SSD that held secrets if it can erase itself. An overwrite does not reach the spare parts of an SSD,
> so pieces of old files can stay there.

A disk can hide a part of itself. If Viper finds such a part, press **Unhide it first**, or that part is not wiped. Viper
does not wipe a part that is hidden with DCO, another method.

## Wipe

> [!WARNING]
> Copy the files you need to another disk, and compare the model, size and serial number. A wipe erases every file on the
> disk. It cannot be undone. There is no way back, also not when you stop it halfway.

1. Press **Wipe this disk...** beside the disk.
2. Choose the way to wipe.
3. To check the whole disk afterwards, turn on **Check every sector afterwards**. It doubles the time.
4. Type the code that the window shows, and press **Wipe this disk**.
5. For 10 seconds, you can still press **STOP** before anything is written.
6. Leave the PC on until Viper says that the wipe is done.

The wipe goes on if you close the window.

You can stop an overwrite. What is overwritten by then is lost, and the rest can still be read. The disk is then not
wiped: start again from the beginning.

> [!WARNING]
> Do not cut the power during a SATA Secure Erase. If the erase fails, the drive can stay locked with a password. Viper
> shows that password and writes it in the certificate: keep it, because you need it to unlock the drive.

## The certificate

Viper always checks a sample of the disk. It then writes a certificate: a text file with the disk, the way it was wiped
and the result. **Open the certificate** shows it.

The certificate is in the [log folder](files-and-programs.md#where-your-saved-files-are). On the rescue stick, copy it to
another place if you need to keep it.

## Use the disk again

> [!WARNING]
> Do this only before you put new files on the disk. **Make it usable** makes one new, empty partition over the whole disk
> and cannot be undone.

Press **Make it usable**. The disk gets one empty NTFS partition.
