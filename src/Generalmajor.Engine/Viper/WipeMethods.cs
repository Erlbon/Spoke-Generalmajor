namespace Generalmajor.Engine;

/// <summary>What a disk can be wiped with, best first.</summary>
/// <param name="Firmware">The drive's own erases.</param>
/// <param name="Blocked">Those it has but refuses now, with the reason.</param>
/// <param name="Default">Empty: an SSD with no erase of its own. The card explains, and offers to overwrite it anyway.</param>
/// <param name="Note">"usb", "all-blocked", "no-firmware" or nothing.</param>
public sealed record WipeMethods(IReadOnlyList<string> Firmware, IReadOnlyDictionary<string, string> Blocked, IReadOnlyList<string> Overwrite, string Default, string Note)
{
    private static readonly Dictionary<string, string> names = new()
    {
        ["nvme-sanitize-crypto"] = "Drive's own erase: NVMe Sanitize (crypto)",
        ["nvme-sanitize-block"] = "Drive's own erase: NVMe Sanitize (block erase)",
        ["nvme-format-crypto"] = "Drive's own erase: NVMe Format (crypto erase)",
        ["nvme-format-erase"] = "Drive's own erase: NVMe Format (user data erase)",
        ["nvme-reinit"] = "Drive's own erase: crypto erase through Windows",
        ["ata-sanitize-crypto"] = "Drive's own erase: SATA Sanitize (crypto scramble)",
        ["ata-sanitize-block"] = "Drive's own erase: SATA Sanitize (block erase)",
        ["ata-secure-enhanced"] = "Drive's own erase: SATA Secure Erase, enhanced",
        ["ata-secure"] = "Drive's own erase: SATA Secure Erase",
        ["random"] = "Overwrite: 1 pass of random data",
        ["random-ssd"] = "Overwrite: 1 pass of random data (does not reach an SSD's spare cells)",
        ["dod3"] = "Overwrite: 3 passes, DoD 5220.22-M (for paperwork that names it; not safer than 1 pass)",
    };

    public static string Name(string id) => names.GetValueOrDefault(id, id);

    public static bool IsFirmware(string id) => id.StartsWith("nvme-", StringComparison.Ordinal) || id.StartsWith("ata-", StringComparison.Ordinal);

    public bool Allows(string id) => Firmware.Concat(Overwrite).Contains(id) && !Blocked.ContainsKey(id);

    public static WipeMethods For(WipeDisk d)
    {
        List<string> fw = [];
        Dictionary<string, string> blocked = [];
        if (d.Nvme is { } n)
        {
            if (n.SanitizeCrypto) fw.Add("nvme-sanitize-crypto");
            if (n.SanitizeBlock) fw.Add("nvme-sanitize-block");
            if (n is { FormatSupported: true, FormatCrypto: true, Flbas: >= 0 }) fw.Add("nvme-format-crypto");
            if (n is { FormatSupported: true, Flbas: >= 0 }) fw.Add("nvme-format-erase");
            if (n is { FormatSupported: true, FormatCrypto: true }) fw.Add("nvme-reinit");
        }
        if (d.Ata is { } a)
        {
            if (a is { SanitizeSupported: true, SanitizeCrypto: true }) fw.Add("ata-sanitize-crypto");
            if (a is { SanitizeSupported: true, SanitizeBlock: true }) fw.Add("ata-sanitize-block");
            if (a.SecuritySupported)
            {
                var why = a.SecurityFrozen ? "frozen" : a.SecurityLocked ? "locked" : a.SecurityEnabled ? "password" : a.SecurityCountExpired ? "expired" : "";
                foreach (var id in a.EnhancedEraseSupported ? new[] { "ata-secure-enhanced", "ata-secure" } : ["ata-secure"])
                {
                    fw.Add(id);
                    if (why.Length > 0) blocked[id] = why;
                }
            }
        }
        if (d.FakeMethods.Count > 0)
        {
            fw = [.. d.FakeMethods];
            foreach (var (id, why) in d.FakeBlocked) blocked[id] = why;
        }
        // An SSD gets its best own erase that is not blocked; a hard disk gets the overwrite, which shows its progress and is checked.
        var usable = fw.FirstOrDefault(id => !blocked.ContainsKey(id)) ?? "";
        var note = d.Disk.BusType == "USB" && fw.Count == 0 ? "usb" : !d.IsFlash || usable.Length > 0 ? "" : fw.Count > 0 ? "all-blocked" : "no-firmware";
        return new(fw, blocked, d.IsFlash ? ["random-ssd"] : ["random", "dod3"], d.IsFlash ? usable : "random", note);
    }
}
