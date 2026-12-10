using System.Security.Cryptography;

namespace Generalmajor.Engine;

/// <summary>The user's word for one wipe of one disk: the code typed, and the whole countdown gone by. Nothing can be opened for writing without it, and it is good for one wipe only.</summary>
public sealed class WipeConsent
{
    public const int Seconds = 10;

    // No letters or digits that can be mixed up: 0/O, 1/I/L, 5/S, 8/B.
    private const string Letters = "ACDEFGHJKMNPQRTUVWXY234679";

    private readonly WipeDisk disk;
    private readonly TimeProvider clock;
    private bool typed;
    private long? started;

    public WipeConsent(WipeDisk disk) : this(disk, TimeProvider.System) { }

    internal WipeConsent(WipeDisk disk, TimeProvider clock)
    {
        (this.disk, this.clock) = (disk, clock);
        FromSerial = Words.SerialOk(disk.Disk.Serial);
        Code = FromSerial ? new string(disk.Disk.Serial.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant()[^6..] : RandomNumberGenerator.GetString(Letters, 5);
    }

    /// <summary>The last six characters of the serial, or a made-up code when the disk has no real one.</summary>
    public string Code { get; }

    public bool FromSerial { get; }

    public bool Counting => started is not null;

    /// <summary>Seconds until the wipe starts.</summary>
    public int Left => started is { } s ? Math.Max(0, (int)Math.Ceiling(Seconds - clock.GetElapsedTime(s).TotalSeconds)) : Seconds;

    /// <summary>True when the text is the code.</summary>
    public bool Type(string text) => typed = text.Trim() == Code;

    public bool StartCountdown()
    {
        if (!typed) return false;
        started = clock.GetTimestamp();
        return true;
    }

    /// <summary>STOP, or Cancel: the code must be typed again.</summary>
    public void Stop() => (typed, started) = (false, null);

    /// <summary>Uses the consent up. False: it was not given, or not for this disk.</summary>
    internal bool Take(WipeDisk wiped)
    {
        var given = typed && started is { } s && clock.GetElapsedTime(s).TotalSeconds >= Seconds && ReferenceEquals(wiped, disk);
        Stop();
        return given;
    }
}
