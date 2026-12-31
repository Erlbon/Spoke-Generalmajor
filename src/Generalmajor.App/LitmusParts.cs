using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>The rows of a running job: built once, then only the words and the bar change, so that nothing flashes.</summary>
internal sealed class LitmusLive
{
    private readonly Bar bar;
    private readonly Row main, time;
    private readonly Row? speed;

    public LitmusLive(Card card, bool filling)
    {
        bar = card.Add(new Bar());
        main = card.Add(new Row("clock", " "));
        speed = filling ? card.Add(new Row("speed", " ")) : null;
        time = card.Add(new Row("info", " ", Theme.TextDim, Theme.TextDim));
    }

    public void Show(LitmusStatus? s, DateTime start)
    {
        double part;
        var phase = s is { Phase.Length: > 0 } ? s.Phase : speed is not null ? "Starting the fill test" : "Starting the probe";
        var said = s?.Message ?? "";
        if (speed is not null)
        {
            var percent = Math.Clamp(s?.Percent ?? 0, 0, 100);
            part = phase.Contains("Writing") || phase.Contains("Reading") ? percent / 100.0 : -1;
            main.Said = phase + (said.Length > 0 ? ": " + said : "") + (part >= 0 ? $"  ({percent} %)" : "");
            speed.Said = $"Writes at {LitmusReport.Speed(s?.WriteMBs ?? 0)}, reads at {LitmusReport.Speed(s?.ReadMBs ?? 0)}";
        }
        else
        {
            part = s is { Of: > 0 } ? Math.Min(0.97, s.Done / (double)s.Of) : -1;
            main.Said = phase + (s is { Of: > 0 } ? $": place {s.Done} of about {s.Of}" : "") + (said.Length > 0 ? ". " + said : "");
        }
        var quiet = s is null ? 0 : (DateTime.Now - s.Updated).TotalSeconds;
        time.Said = "Running for " + LitmusReport.Duration((DateTime.Now - start).TotalSeconds)
            + (quiet > 60 ? $". No word from the check for {LitmusReport.Duration(quiet)}; if it stays like this, press Close twice to stop it." : "");
        bar.Show(part);
    }
}
