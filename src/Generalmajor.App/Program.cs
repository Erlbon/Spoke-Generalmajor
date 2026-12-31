using System.Globalization;
using System.IO;
using System.Windows;
using Generalmajor.Engine;
using Roda.Common;

namespace Generalmajor.App;

/// <summary>What the program was started with.</summary>
internal sealed class Launch(string[] args)
{
    /// <summary>The word after a switch, or "".</summary>
    public string Value(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : "";

    public bool Has(string name) => args.Contains(name);

    /// <summary>Which window: disk-general, diskspace, fakecheck, testdisk, unformat, effigi or footgun.</summary>
    public string Tool => Value("--tool") is { Length: > 0 } t ? t : "disk-general";

    public int Disk => int.TryParse(Value("--disk"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;

    /// <summary>The key of the disk the sender meant: another disk under that number is not chosen.</summary>
    public string Key => Value("--key");

    public string From => Value("--from");

    /// <summary>Disk space: "C:,D:".</summary>
    public string Drive => Value("--drive");

    public string Tab => Value("--tab");

    /// <summary>Test disks from this file: no real disk is read or changed.</summary>
    public string Fake => Value("--fake");

    /// <summary>Draws the window to this picture, off the screen, and ends.</summary>
    public string Render => Value("--render");

    /// <summary>With --render: "disk:partition" chosen first (partition 0: the whole disk).</summary>
    public string Select => Value("--select");

    /// <summary>With --render: the button to press first; its question is drawn to "-ask.png" and answered with no.</summary>
    public string Press => Value("--press");

    /// <summary>With --render: which of the tool's own pages or states to draw.</summary>
    public string State => Value("--state");

    public IStorage Storage => field ??= Fake.Length > 0 ? new FakeStorage(Fake) : new WindowsStorage();
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var launch = new Launch(args);
        ToolWindow.OffScreen = launch.Render.Length > 0;
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        Theme.Give(app.Resources);
        foreach (var file in new[] { "Roda-Look/Window", "Roda-Look/ScrollBar", "Fields" })
            app.Resources.MergedDictionaries.Add(new() { Source = new($"/Generalmajor;component/{file}.xaml", UriKind.Relative) });
        if (!ToolWindow.OffScreen)
        {
            Pc.OwnFolder = RodaSettings.ProgramFolder("Generalmajor", Pc.OwnFolder);
            RodaLanguage.Start(app.Resources);
        }
        ToolWindow? window = null;
        app.DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = true;
            if (ToolWindow.OffScreen)
            {
                File.WriteAllText(launch.Render + ".error.txt", e.Exception.ToString());
                app.Shutdown(1);
            }
            else window?.ShowError(e.Exception);
        };
        try { window = Tools.Make(launch); }
        catch (Exception e) when (ToolWindow.OffScreen) { File.WriteAllText(launch.Render + ".error.txt", e.ToString()); return 1; }
        if (!ToolWindow.OffScreen)
        {
            RodaErrors.Catch(app, "Generalmajor", RodaLanguage.Norwegian);   // for what the window's own red bar cannot show
            WindowPlace.Remember(window, "Generalmajor", window.GetType().Name);
        }
        app.SessionEnding += (_, e) => e.Cancel = !window.WindowsEnds();
        if (ToolWindow.OffScreen) window.ContentRendered += async (_, _) => { await Draw(window, launch); window.Close(); };
        return app.Run(window);
    }

    private static async Task Draw(ToolWindow window, Launch launch)
    {
        // A pretend disk only: no picture may run anything on a real one.
        Ask.Picture = d => d.SavePicture(Path.ChangeExtension(launch.Render, null) + "-ask.png");
        await Task.Delay(300);
        if (window is GeneralWindow g && launch.Select.Length > 0)
        {
            if (launch.Select.Split(':') is [var d, var p]) g.Disks.Choose(int.Parse(d, CultureInfo.InvariantCulture), p == "0" ? null : int.Parse(p, CultureInfo.InvariantCulture));
            await Task.Delay(200);
            if (launch is { Press.Length: > 0, Storage.IsTest: true })
            {
                g.Disks.ActionButtons.First(b => b.Text == launch.Press).Press();
                await Task.Delay(300);
            }
        }
        if (window is IPictures own) await own.Prepare(launch);
        window.SavePicture(launch.Render);
    }
}

/// <summary>A tool that can show sample states in pictures of its window. It never touches a disk for it.</summary>
internal interface IPictures
{
    Task Prepare(Launch launch);
}

/// <summary>The windows, by name.</summary>
internal static class Tools
{
    public static ToolWindow Make(Launch launch) => launch.Tool switch
    {
        "diskspace" => new DiskSpaceWindow(launch),
        "fakecheck" => new LitmusWindow(launch),
        "testdisk" => new TestDiskWindow(launch),
        "unformat" => new SalvageWindow(launch),
        "effigi" => new EffigiWindow(launch),
        "footgun" => new ViperWindow(launch),
        _ => new GeneralWindow(launch),
    };
}
