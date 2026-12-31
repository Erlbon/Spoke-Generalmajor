using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Generalmajor.Engine;

namespace Generalmajor.App;

/// <summary>
/// Disk Generalmajor's About page: an entry in a dictionary, then quiet lines, as every Spoke has it (Spoke-Sincere's
/// docs\SPOKE-TEMPLATE.md).
/// </summary>
internal sealed class AboutPage : DockPanel
{
    private readonly TextBlock status = Make.Label("", dim: true).At(4, 0, 0, 0);

    public AboutPage()
    {
        var madeBy = new MadeBy(() => Open(Feedback.Erlbon));
        SetDock(madeBy, Dock.Bottom);
        Children.Add(madeBy);
        var list = new StackPanel { Margin = new(24, 14, 24, 8) };
        Children.Add(Make.Scroll(list));

        list.Children.Add(new AboutEntry("gen·er·al·ma·jor", "noun, from Latin generalis and maior",
            "a general who commands a division of an army.",
            "a program that looks after the disks of a PC: their partitions, room, health, copies and lost files. It changes a disk only after you have confirmed it, and it does not go online.").At(0, 0, 0, 14));

        var send = new LookButton("Send feedback...", "send", () => Open(Feedback.Link(Feedback.About(Pc.IsAdmin, Path.Combine(AppContext.BaseDirectory, "tools")))))
        {
            ToolTip = "Opens a public page on GitHub, with the version, Windows and the programs beside it filled in.\nNothing is sent until you send it there.",
        };
        status.VerticalAlignment = VerticalAlignment.Center;
        list.Children.Add(Make.Flow(send, status).At(0, 0, 0, 20));

        list.Children.Add(new LinkText($"Version {Feedback.Version}, built {Feedback.BuildDate}   ·   Apache License 2.0   ·   [Generalmajor on GitHub]   ·   [Roda]", Open,
            ("Generalmajor on GitHub", Feedback.Project), ("Roda", Feedback.Roda)).At(0, 0, 0, 8));
        list.Children.Add(new LinkText("Ported from [Ianitor]. Built with [TestDisk and PhotoRec], [RecuperaBit], [Python], [qemu-img], [zstd], [xz], [libewf], [WinDirStat] and [.NET 10], which come with it.", Open,
            ("Ianitor", Feedback.Ianitor),
            ("TestDisk and PhotoRec", "https://www.cgsecurity.org/"),
            ("RecuperaBit", "https://github.com/Lazza/RecuperaBit"),
            ("Python", "https://www.python.org/"),
            ("qemu-img", "https://www.qemu.org/"),
            ("zstd", "https://github.com/facebook/zstd"),
            ("xz", "https://tukaani.org/xz/"),
            ("libewf", "https://github.com/libyal/libewf"),
            ("WinDirStat", "https://windirstat.net/"),
            (".NET 10", "https://dotnet.microsoft.com/")).At(0, 0, 0, 18));
    }

    private void Open(string page)
    {
        if (ToolWindow.OffScreen) return;
        try
        {
            Process.Start(new ProcessStartInfo(page) { UseShellExecute = true })?.Dispose();
            status.Text = "";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            (status.Text, status.Foreground) = ("No web browser opened. The page is " + (page.Length > 60 ? Feedback.Project : page), Theme.Bad);
        }
    }
}
