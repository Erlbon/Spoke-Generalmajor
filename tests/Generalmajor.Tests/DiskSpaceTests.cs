using System.Diagnostics;
using Generalmajor.Engine;

namespace Generalmajor.Tests;

/// <summary>Disk space. What is read is a small folder these tests make, or a saved list: never a drive.</summary>
public sealed class DiskSpaceTests : IDisposable
{
    private const long MB = 1 << 20, GB = 1 << 30;
    private readonly string dir = Directory.CreateTempSubdirectory("generalmajor-space").FullName;

    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    private static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "data", "diskspace", name + ".json");

    private static SpaceNode Read(string name) => GduList.Read(Data(name));

    private static SpaceNode Kid(SpaceNode n, params string[] path) => path.Aggregate(n, (at, p) => at.Kids.Single(k => k.Name == p));

    private static string Names(IEnumerable<SpaceNode> all) => string.Join(',', all.Select(n => n.Name));

    // ---- the folders, from a saved list

    [Fact]
    public void BiggestFirstAllTheWayDown()
    {
        var c = Read("gdu6");
        Assert.Equal(12353806154, c.Size);
        Assert.Equal("Users,pagefile.sys,Windows", Names(c.Kids));
        Assert.Equal("film {1}.mp4,clip.mkv", Names(Kid(c, "Users", "anna", "Videos").Kids));
    }

    [Fact]
    public void WhatIsTooSmallGoesIntoItsFoldersLump()
    {
        var users = Kid(Read("gdu6"), "Users");
        var videos = Kid(users, "anna", "Videos");
        Assert.Equal((500000, 1), (videos.Lump, videos.LumpFiles));
        Assert.Equal("anna,bob", Names(users.Kids));
        Assert.Equal((8192, 1), (users.Lump, users.LumpFiles));
        Assert.Equal("film {1}.mp4,clip.mkv,Small files (1)", Names(videos.Items()));
    }

    [Fact]
    public void TheSameWithoutFolderTotals()
    {
        var (a, b) = (Read("gdu6"), Read("ncdu"));
        Assert.Equal((a.Size, a.Files), (b.Size, b.Files));
        Assert.Equal(Names(a.Kids), Names(b.Kids));
        Assert.Equal(Kid(a, "Users").Lump, Kid(b, "Users").Lump);
    }

    [Fact]
    public void ALumpInTheListIsTheFolders()
    {
        var docs = Kid(Read("lean"), "Docs");
        Assert.Equal((900000, 40, 5 * MB + 900000), (docs.Lump, docs.LumpFiles, docs.Size));
    }

    [Fact]
    public void Paths()
    {
        var top = SpaceNode.ThisPc();
        var c = GduList.Read(Data("gdu6"), top);
        top.AddDrive(c);
        top.AddDrive(GduList.Read(Data("lean"), top));
        Assert.Equal((@"C:\", "C:", @"C:\Users\anna\Videos"), (c.Path, c.ShowName, Kid(c, "Users", "anna", "Videos").Path));
        Assert.Equal(12353806154 + 2 * GB + 5 * MB + 900000, top.Size);
        Assert.Equal("Users", top.At(@"c:\users\")!.Name);
        Assert.Equal("anna", top.At(@"C:\Users\anna\not kept")!.Name);
        Assert.Equal("Docs", top.At(@"D:\Docs")!.Name);
        Assert.Null(top.At(@"E:\"));
    }

    // ---- the lists

    [Fact]
    public void FileTypes()
    {
        var t = Read("gdu6").FileTypes();
        Assert.Equal(("Videos (.mp4 .mkv)", 5 * GB), (t[0].Text, t[0].Size));
        Assert.Contains(t, x => x.Text == "Pictures (.jpg)");
        var data = Kid(Read("chain"), "Data").FileTypes().Select(x => x.Text).ToList();
        Assert.Contains("Other (.qqq)", data);
        Assert.Contains("Code (.pdb)", data);
    }

    [Theory]
    [InlineData("m.safetensors", "AI models")]
    [InlineData("a.PDB", "Code")]
    [InlineData("page.html", "Web")]
    [InlineData("README", "No extension")]
    [InlineData(".gitignore", "No extension")]
    [InlineData("odd.qqq", "Other")]
    public void Kinds(string file, string kind) => Assert.Equal(kind, SpaceKinds.Of(SpaceKinds.Extension(file)));

    [Fact]
    public void BiggestShowsAChildFolderByItsOwn()
    {
        var b = Kid(Read("gdu6"), "Users").Biggest();
        Assert.Equal((@"anna\Videos", @"bob\big.iso"), (b[0].Text, b[1].Text));
    }

    [Fact]
    public void FindSeesNamedOnesOnly()
    {
        var e = Read("chain");
        Assert.Equal("Steam,steamapps", Names(e.Find("STEAM").OrderBy(n => n.Name)));
        Assert.Equal(("Games", "page.html"), (e.Find("a")[0].Name, e.Find("a")[^1].Name));
        Assert.Empty(Read("gdu6").Find("tiny"));
        Assert.Empty(e.Find(""));
        Assert.Equal("film {1}.mp4,clip.mkv", Names(Read("gdu6").FilesOf("Videos")));
    }

    [Fact]
    public void TheBlocksOnTheWayToAHitAreMarked()
    {
        var e = Read("chain");
        var marked = SpaceNode.WithFolders(e.Find("steamapps"));
        Assert.Contains(Kid(e, "Games"), marked);
        Assert.DoesNotContain(Kid(e, "Data"), marked);
    }

    [Fact]
    public void AChainOfSingleFoldersIsOneBlock()
    {
        var e = Read("chain");
        var (games, data, users) = (Kid(e, "Games"), Kid(e, "Data"), Kid(Read("gdu6"), "Users"));
        Assert.Equal(("steamapps", @"Games \ Steam \ steamapps"), (games.ChainEnd.Name, games.ChainName));
        Assert.Same(data, data.ChainEnd);
        Assert.Same(users, users.ChainEnd);
        Assert.Equal(("Programs", "Disk images"), (games.MainKind, data.MainKind));
        Assert.Equal(SpaceNode.Small, users.Items().Single(n => n.IsLump).MainKind);
    }

    [Fact]
    public void SavedLists()
    {
        var users = Kid(Read("gdu6"), "Users");
        var text = SpaceList.Text(users);
        Assert.Matches(@"(?m)^    5\.0 GB   83\.3%  C:\\Users\\anna\\Videos\\\r$", text);
        Assert.True(text.IndexOf(@"anna\Videos\", StringComparison.Ordinal) < text.IndexOf("big.iso", StringComparison.Ordinal));
        Assert.Contains("... and 6 more", SpaceList.Text(users, 3));
        var csv = SpaceList.Csv(users).Split("\r\n");
        Assert.Equal("size_bytes;share_percent;path;kind", csv[0]);
        Assert.Equal(@"5374472010;83.35;""C:\Users\anna\"";Folder", csv[1]);
        Assert.Contains(csv, l => l.EndsWith(@";""C:\Users\bob\big.iso"";Disk images", StringComparison.Ordinal));

        var (t, c) = (Path.Combine(dir, "a.txt"), Path.Combine(dir, "a.CSV"));
        SpaceList.Save(users, t);
        SpaceList.Save(users, c);
        Assert.StartsWith("Ianitor - Disk space: C:\\Users, 6.0 GB, 9 files", File.ReadAllText(t));
        Assert.Equal(0xEF, File.ReadAllBytes(c)[0]);
        Assert.StartsWith("disk-space-C-Users-20", SpaceList.FileName(users));
        Assert.StartsWith("disk-space-this-pc-20", SpaceList.FileName(SpaceNode.ThisPc()));
    }

    // ---- moving about

    [Fact]
    public void UpGoesPastAChainAndBackGoesBack()
    {
        var top = SpaceNode.ThisPc();
        var e = GduList.Read(Data("chain"), top);
        top.AddDrive(e);
        var w = new SpaceWalk(top);
        w.Go(w.Home, false);
        Assert.Same(e, w.Now);
        Assert.Null(w.Up);
        Assert.False(w.CanBack);
        w.Go(Kid(e, "Games"));
        Assert.Equal(@"E:\,Games,Steam,steamapps", Names(w.Trail));
        Assert.Same(e, w.Up);
        w.Go(w.Up!);
        w.Go(Kid(e, "Data", "old.iso"));
        Assert.Same(e, w.Now);
        w.Back();
        Assert.Equal("steamapps", w.Now.Name);
        w.Back();
        Assert.Same(e, w.Now);
        Assert.False(w.CanBack);
    }

    [Fact]
    public void SeveralDrivesAreUnderThisPc()
    {
        var top = SpaceNode.ThisPc();
        foreach (var f in new[] { "gdu6", "lean" }) top.AddDrive(GduList.Read(Data(f), top));
        var w = new SpaceWalk(top);
        Assert.Same(top, w.Home);
        w.Go(top.Kids[1]);
        Assert.Equal(@"This PC,D:\", Names(w.Trail));
        Assert.Same(top, w.Up);
    }

    // ---- the map

    [Fact]
    public void EachBlockIsInsideAndAsBigAsItsShare()
    {
        long[] sizes = [6, 6, 4, 3, 2, 2, 1];
        var all = Treemap.Layout(sizes, 10, 20, 600, 400);
        Assert.Equal(sizes.Length, all.Length);
        for (var i = 0; i < all.Length; i++)
        {
            var r = all[i];
            Assert.True(r.X > 9.9 && r.Y > 19.9 && r.Right < 610.1 && r.Bottom < 420.1);
            Assert.Equal(sizes[i] / 24.0, r.Width * r.Height / 240000.0, 3);
            for (var j = 0; j < i; j++)
            {
                var both = System.Drawing.RectangleF.Intersect(r, all[j]);
                Assert.True(both.Width < 0.1 || both.Height < 0.1);
            }
        }
    }

    [Fact]
    public void OddMaps()
    {
        Assert.Equal((100, 50), (Treemap.Layout([5], 0, 0, 100, 50)[0].Width, Treemap.Layout([5], 0, 0, 100, 50)[0].Height));
        Assert.Equal(2, Treemap.Layout([300L * GB, 100L * GB], 0, 0, 100, 100).Length);
        Assert.All(Treemap.Layout([5, 4], 0, 0, 100, 0), r => Assert.Equal(0, r.Width * r.Height));
        Assert.Empty(Treemap.Layout([], 0, 0, 100, 100));
    }

    // ---- which drives, and what is said of them

    [Fact]
    public void TheDrivesAskedFor()
    {
        Assert.Equal([@"C:\", @"D:\"], SpaceDrives.Roots(@"c:, D:\,C:"));
        Assert.Equal([@"D:\My Files"], SpaceDrives.Roots(@"D:\My Files\"));
    }

    [Fact]
    public void WhatCouldNotBeRead()
    {
        Assert.Equal("", SpaceDrives.Missed(@"C:\", "", 0, 9 * GB, true));
        Assert.Equal("Part of C: could not be read (1 folder).", SpaceDrives.Missed(@"C:\", "", 1, 0, true));
        Assert.Equal("Part of C: could not be read (1,200 folders): 9.0 GB of what is used is not shown. An administrator can read more.", SpaceDrives.Missed(@"C:\", "", 1200, 9 * GB, false));
        Assert.Equal("E: could not be read (Access is denied). Open in WinDirStat reads it another way.", SpaceDrives.Missed(@"E:\", "Access is denied.", 1, 0, true));
    }

    [Fact]
    public void PathsForOtherPrograms()
    {
        var c = Read("gdu6");
        Assert.Equal((@"C:\", "\"C:\\Users\\anna\""), (SpacePrograms.Argument(c), SpacePrograms.Argument(Kid(c, "Users", "anna"))));
    }

    // ---- reading a folder

    private string Put(string name, long size)
    {
        var f = Path.Combine(dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllBytes(f, new byte[size]);
        return f;
    }

    private static void Link(string kind, string link, string to)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink {kind} \"{link}\" \"{to}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    private async Task<SpaceReader> Scan(CancellationToken stop = default)
    {
        var r = new SpaceReader(dir, stop: stop);
        await r.Run().WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
        return r;
    }

    [Fact]
    public async Task AFolderIsRead()
    {
        Put(@"film.mp4", 3 * MB);
        Put(@"a\b\song.mp3", 2 * MB);
        Put(@"a\b\tiny.bin", 65536);
        Put(@"a\small\x.txt", 131072);
        Directory.CreateDirectory(Path.Combine(dir, "empty"));
        var r = await Scan();
        Assert.Equal(("", 0), (r.Error, r.Unread));
        Assert.Equal((5 * MB + 196608, 4), (r.Root.Size, r.Root.Files));
        Assert.Equal("film.mp4,a", Names(r.Root.Kids));
        var a = Kid(r.Root, "a");
        Assert.Equal("b", Names(a.Kids));
        Assert.Equal((131072, 1), (a.Lump, a.LumpFiles));
        Assert.Equal("song.mp3", Names(Kid(a, "b").Kids));
        Assert.Equal(["Videos (.mp4)", "Music (.mp3)", "Documents (.txt)", "Programs (.bin)"], r.Root.FileTypes().Select(t => t.Text));
        Assert.Equal(Path.Combine(dir, @"a\b"), Kid(a, "b").Path);
    }

    [Fact]
    public async Task AJunctionIsNotFollowedAndAHardLinkIsCountedOnce()
    {
        var f = Put(@"real\film.mp4", 2 * MB);
        Link("/J", Path.Combine(dir, "junction"), Path.Combine(dir, "real"));
        Link("/J", Path.Combine(dir, @"real\loop"), dir);
        Link("/H", Path.Combine(dir, "again.mp4"), f);
        var r = await Scan();
        foreach (var j in new[] { @"real\loop", "junction" }) Directory.Delete(Path.Combine(dir, j));
        Assert.Equal((2 * MB, 1), (r.Root.Size, r.Root.Files));
        Assert.Equal(0, r.Unread);
    }

    [Fact]
    public async Task ManyFoldersAndLongPaths()
    {
        for (var i = 0; i < 300; i++) Put($@"many\{i % 20}\{i}\f.bin", 65536);
        var deep = string.Join('\\', Enumerable.Repeat(new string('d', 40), 10));
        Directory.CreateDirectory(@"\\?\" + Path.Combine(dir, deep));
        File.WriteAllBytes(@"\\?\" + Path.Combine(dir, deep, "deep.bin"), new byte[MB]);
        var r = await Scan();
        Assert.Equal((300 * 65536 + MB, 301), (r.Root.Size, r.Root.Files));
        Assert.Equal("deep.bin", r.Root.Kids.Single(k => k.Name[0] == 'd').ChainEnd.Kids.Single().Name);
        Directory.Delete(@"\\?\" + dir, true);
    }

    [Fact]
    public async Task AStopKeepsWhatWasReadAndEnds()
    {
        for (var i = 0; i < 50; i++) Put($@"{i}\f.bin", 65536);
        var stopped = await Scan(new(true));
        Assert.Equal((0, 0, ""), (stopped.Root.Files, stopped.Unread, stopped.Error));
    }

    [Fact]
    public async Task AFolderThatIsNotThere()
    {
        var r = new SpaceReader(Path.Combine(dir, "no"));
        await r.Run().WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.NotEqual("", r.Error);
        Assert.Equal(0, r.Root.Size);
    }
}
