using System.IO;
using Generalmajor.Engine;

namespace Generalmajor.App;

// The sample states of the original's own pictures. Nothing is run.
internal sealed partial class EffigiWindow
{
    async Task IPictures.Prepare(Launch launch)
    {
        Sample(launch);
        if (!launch.Has("--foot")) return;
        // The lower half of a page that is taller than the window.
        Settle();
        page.Root.ScrollToEnd();
        await Task.Delay(100);
    }

    private void Sample(Launch launch)
    {
        var state = launch.State.Length > 0 ? launch.State : "pick";
        if (state.EndsWith("-everybyte", StringComparison.Ordinal))
        {
            everyByte = true;
            UpdateResume();
        }
        if (state is "pick-image-to" or "confirm-image" or "done-image" or "pick-convert" or "confirm-convert" or "converting" or "done-convert")
        {
            if (state.Contains("convert"))
            {
                (fromImage, old) = (true, images.FirstOrDefault(i => i is { Why: "", Format: "img" }) is { } i ? EffigiImages.Source(i.Path).Disk : null);
            }
            (toImage, toVol) = (true, null);
            toVol = volumes.FirstOrDefault(v => VolumeWhy(v).Length == 0);
            SetChoices(-1);
            if (launch.Value("--format") is { Length: > 0 } format) SetFormat(format);
        }
        else if (state == "pick-image-from")
        {
            (fromImage, old) = (true, images.FirstOrDefault(i => i.Why.Length == 0) is { } i ? EffigiImages.Source(i.Path).Disk : null);
            SetChoices(int.TryParse(launch.Value("--to"), out var n) ? n : -1);
        }
        if (old is not { } o || to is null) { ShowAll(); return; }

        var sample = o.Parts.Where(p => p.Kind != "msr").Select(p => new EffigiRun(p.Offset, p.Offset + Math.Max(EffigiPlan.MiB, (long)(p.Size * (p.IsNtfs ? 0.45 : 1))))).ToList();
        var total = EffigiRun.Sum(sample);
        var folder = Path.Combine(Root, "20261203-1712-WD10EZEX123456-S6PNNX0T401234");
        EffigiStep Ok(string step, string message) => new(step, true, message);
        switch (state)
        {
            case "resume": resume = new(folder, DateTime.Now.AddHours(-3), 43, (long)(total * 0.43), 65536, false, false); break;
            case "confirm" or "confirm-everybyte":
                AskConfirm();
                typed = code[..3];
                break;
            case "confirm-image" or "confirm-convert": step = "confirm"; break;
            case "countdown": (count, step) = (7, "countdown"); break;
            case "copying" or "copying-everybyte":
                (domain, copied) = (sample, sample.Select(r => r with { End = r.Start + (long)(r.Length * 0.6) }).ToList());
                unread = sample.Select(r => new EffigiRun(r.Start + (long)(r.Length * 0.6), r.Start + (long)(r.Length * 0.6) + Math.Max(65536, (long)(r.Length * 0.01)))).ToList();
                (step, jobStart, lastWord) = ("copying", DateTime.Now.AddSeconds(-2471), DateTime.Now);
                status = new("Copying", "Partition 3 (Data, NTFS)", new(total, (long)(total * 0.57), 1310720));
                break;
            case "converting":
                (step, jobStart, lastWord) = ("copying", DateTime.Now.AddSeconds(-95), DateTime.Now);
                status = new("Converting", "img to vhd", new(o.Size, (long)(o.Size * 0.42), 0));
                break;
            case "quiet":
                (domain, copied, step) = (sample, [sample[0] with { End = sample[0].Start + (long)(sample[0].Length * 0.3) }], "quiet");
                status = new(Message: "The From disk stopped answering. Let it cool, then press Go on: the copy goes on from where it stopped.", Folder: folder);
                break;
            case "done":
                (domain, copied, step, to) = (sample, sample, "done", to with { Table = o.Table });
                status = new(Message: Words.Size(total) + " copied. 64 KB could not be read: press Files hit by unreadable parts to see which files are damaged.", Folder: folder, Steps:
                    [Ok("New disk ID", "done"), Ok("Recovery partition moved to the end of the disk", "done"), Ok("Partition table check", "no problems found"), Ok("Disk switched on", "done"), Ok("Windows partition made bigger", "237.9 GB to 930.3 GB"), Ok("Start files written", "done"), Ok("Damaged files", "2 files (list in unreadable-files.txt)")]);
                break;
            case "done-image":
                (domain, copied, step) = (sample, sample, "done");
                status = new(Message: Words.Size(total) + " copied.", Folder: folder, Steps:
                    [Ok("Partition table check", "no problems found"), Ok("Image file", "a copy of the used space of the From disk, not read back and compared (disk IDs not changed)"), Ok("Damaged files", "Every byte that was to be copied was read.")]);
                break;
            case "done-convert":
                step = "done";
                status = new(Message: "Converted into vhd and compared: the result holds the same disk as the source. The source file is kept.", Folder: Path.Combine(Root, "20261204-1530-convert-proxmox-vm101"), Steps:
                    [Ok("Converted", "into vhd (VHD: old Hyper-V, Azure); the file takes 256 MB"), Ok("Compared", "the result holds the same disk as the source, byte for byte"), Ok("Source file", "kept, not changed")]);
                break;
            case "done-everybyte":
                var half = o.Size / 2;
                (domain, copied, unread, step) = ([new(0, o.Size)], [new(0, half), new(half + 65536, o.Size)], [new(half, half + 65536)], "done");
                status = new(Message: Words.Size(o.Size - 65536) + " copied. 64 KB could not be read: press Files hit by unreadable parts to see which files are damaged.", Folder: folder, Steps:
                    [Ok("Unreadable spots filled", "64 KB in 1 spot filled with zeros on the To disk"), Ok("Hashes of the copy", "SHA-256 and MD5 of the whole copy (in the report)"), Ok("Copy kept exactly", "every byte as it was read from the From disk; nothing was changed on the copy afterwards"),
                     Ok("Disk kept hidden from Windows", "it stays offline, so Windows does not write to it; TestDisk reads it as it is"), Ok("Unread areas", "64 KB in 1 area (list in unreadable-areas.txt)"), Ok("Damaged files", "1 file (list in unreadable-files.txt)")]);
                break;
            case "failed": (step, status) = ("failed", new(Message: "Disk 2 changed since it was picked (was a disk plugged in or out?). Nothing was done.")); break;
        }
        ShowAll();
    }
}
