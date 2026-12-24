# Test a USB stick or SD card with Litmus

Back to the [README](../README.md).

Some USB sticks and SD cards say that they are larger than they are. Files that do not fit are lost without an error.
Litmus finds the real size.

To open it, choose the drive in Disk Generalmajor and press **Fake drive check...**. In your normal Windows, Litmus tests
only virtual disks. To test a real stick or card, start the PC from the IanitorPE rescue stick.

Litmus does not test internal disks. You can put an SSD in a USB box to test it.

## Probe the size

The probe takes seconds. It writes about 50 small test blocks across the drive, and then puts back what was there.

> [!WARNING]
> Copy the files you need from the drive first, and do not unplug it during the probe. If the probe is interrupted, files on
> the drive can be damaged until the saved blocks are put back. A drive that lies about its size can also fail at any time.

1. Choose the drive.
2. Press **Probe the size (seconds)** and read the text.
3. Press **Start the probe**.

If the probe was interrupted, do not use the drive. Open Litmus again, choose the same drive, and press **Put the saved
blocks back**. The saved blocks are in the [log folder](files-and-programs.md#where-your-saved-files-are): do not
delete them.

## Fill and read back

This test is slower but tests every free byte, and measures the real speed. It fills the free space with test files, reads
them back, and removes them. It does not change your own files. It works only after the probe found that the size is real, and
only on a drive with a letter.

1. Press **Fill and read back (hours)**.
2. Leave the drive plugged in until the test ends. **Stop** also removes the test files.

If Litmus cannot remove all the test files, it names them. Delete those yourself.

## Make a fake drive usable

Litmus can make one partition of the real size, so that the drive no longer loses new files.

> [!WARNING]
> Copy the files you need from the drive first. This erases everything on it, and it cannot be undone.

1. Press **Make it usable at the real size**.
2. Compare the drive's number, model and size.
3. Type the code that the window shows, and press **Erase and make usable**.

> [!WARNING]
> Do not format the drive to its full size later. It then claims the wrong size again, and new files can be lost.

## The report

**Save report as...** saves the result as a text file. You can send it to the shop with your complaint.
