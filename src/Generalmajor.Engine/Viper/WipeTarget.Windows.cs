using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Generalmajor.Engine;

internal sealed partial class WipeTarget
{
    /// <summary>Every disk for the window: what it holds, why it is refused, and, for one that is not, what the drive says about itself.</summary>
    public static IReadOnlyList<WipeDisk> Look()
    {
        var world = new Windows();
        var (around, disks) = world.Look();
        return disks.Select(x =>
        {
            var d = x.Disk.BusType == "NVMe" && x.Disk.Media is "" or "Unspecified" ? x.Disk with { Media = "SSD" } : x.Disk;
            var w = new WipeDisk { Disk = d, PartsFailed = x.PartsFailed.Length > 0, Refuse = Refusals(d, x.PartsFailed, around), Windows = WindowsOn(d) };
            return w.Refuse.Count > 0 ? w : Asked(w, world, around.Live);
        }).ToList();
    }

    private static List<WindowsFound> WindowsOn(Disk d)
    {
        static bool Has(string file) { try { return File.Exists(file); } catch (IOException) { return false; } }
        return d.Letters.Where(l => l != "X" && (Has(l + @":\Windows\System32\config\SYSTEM") || Has(l + @":\Windows\System32\ntoskrnl.exe")))
            .Select(l => new WindowsFound(l, d.IsBoot || d.IsSystem ? "" : OfflineHive.ComputerName(l))).ToList();
    }

    /// <summary>The drive's own answers: questions only, and only to a disk that may be wiped.</summary>
    private static WipeDisk Asked(WipeDisk d, Windows world, bool live)
    {
        try
        {
            switch (d.Disk.BusType)
            {
                case "NVMe":
                    using (var h = world.Open(d.Number, false)) return d with { Nvme = NvmeDrive.Identify(world.Drive(h)) };
                // A SATA question needs a handle that can write. Most USB boxes refuse it.
                case "SATA" or "ATA" or "RAID" or "USB":
                    using (var h = OpenChecked(world, d.Number, live).Handle) return h is null ? d : d with { Ata = AtaDrive.Identify(world.Drive(h)) };
            }
        }
        catch (System.ComponentModel.Win32Exception) { }
        return d;
    }

    /// <summary>The PC's real disks. Private: nothing outside this file's class can reach a real disk through it.</summary>
    private sealed class Windows : IWipeWorld
    {
        public IStorage Storage { get; } = new WindowsStorage();

        public SafeFileHandle Open(int number, bool write) => write ? RawDisk.OpenWrite(RawDisk.Name(number)) : RawDisk.OpenRead(RawDisk.Name(number));

        public IDrive Drive(SafeFileHandle handle) => new RawDrive(handle);

        private const string Control = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control";

        private static bool Live()
        {
            try
            {
                using var mini = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\MiniNT");
                return IsLive(mini is not null, Registry.GetValue(Control, "SystemStartOptions", null) as string ?? "", Environment.SystemDirectory);
            }
            catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return false; }
        }

        public (Surroundings Around, IReadOnlyList<(Disk Disk, string PartsFailed)> Disks) Look()
        {
            var disks = Storage.Read();
            // The stick's disk is found twice: from its drive letter here, and from each disk's own letters.
            var letters = new List<(string Letter, int Disk)>();
            var listed = new Dictionary<int, int>();
            var failed = "";
            try
            {
                foreach (var p in Query("SELECT DiskNumber, DriveLetter FROM MSFT_Partition"))
                {
                    var n = Convert.ToInt32(p["DiskNumber"], null);
                    listed[n] = listed.GetValueOrDefault(n) + 1;
                    if (p["DriveLetter"] is { } c && Convert.ToInt32(c, null) is > 0 and var code) letters.Add((((char)code).ToString().ToUpperInvariant(), n));
                }
            }
            catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException) { failed = e.Message.Trim() is { Length: > 0 } m ? m : "unknown error"; }
            var counts = new Dictionary<int, int>();
            try { foreach (var d in Query("SELECT Number, NumberOfPartitions FROM MSFT_Disk")) counts[Convert.ToInt32(d["Number"], null)] = Convert.ToInt32(d["NumberOfPartitions"] ?? -1, null); }
            catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException) { }

            // A disk whose partitions cannot be read is refused: without its letters nobody can tell that it is not the stick. A blank disk has none to read.
            string Unread(Disk d) => PartsWhy(d, listed.GetValueOrDefault(d.Number), counts.TryGetValue(d.Number, out var c) ? c : -1, failed);

            var stick = Stick.Letters().ToHashSet();
            var source = Registry.GetValue(Control, "PEBootRamdiskSourceDrive", null) is string { Length: > 0 } v ? v[..1].ToUpperInvariant() : "";
            var own = Path.GetPathRoot(Environment.ProcessPath ?? AppContext.BaseDirectory) is { Length: >= 2 } r && r[1] == ':' ? r[..1].ToUpperInvariant() : "";
            var around = new Surroundings(Live())
            {
                StickLetters = stick, StickDisks = letters.Where(l => stick.Contains(l.Letter)).Select(l => l.Disk).ToHashSet(), SourceLetter = source,
                SourceDisks = letters.Where(l => l.Letter == source).Select(l => l.Disk).ToHashSet(), OwnLetter = own,
            };
            return (around, disks.Select(d => (d, Unread(d))).ToList());
        }

        private static List<ManagementBaseObject> Query(string query)
        {
            using var s = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\Microsoft\Windows\Storage"), new ObjectQuery(query));
            using var all = s.Get();
            return all.Cast<ManagementBaseObject>().ToList();
        }
    }

    /// <summary>Why a disk's partitions could not be read; '' when they were, or when it is blank.</summary>
    /// <param name="listed">How many Windows lists for it.</param>
    /// <param name="count">How many its disk record says it has; -1 when that is not known.</param>
    internal static string PartsWhy(Disk d, int listed, int count, string failed)
    {
        if (d.Partitions.Count == 0 && listed == 0 && (d.IsRaw || count == 0)) return "";
        if (failed.Length > 0) return failed;
        if (d.Partitions.Count < listed) return "Windows listed only some of them";
        return d.Partitions.Count == 0 ? "Windows listed none of them" : "";
    }
}
