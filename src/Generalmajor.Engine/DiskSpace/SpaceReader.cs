using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Generalmajor.Engine;

/// <summary>
/// Reads what each folder of a drive takes up. It lists folders: no file is read, nothing is written. Two threads of
/// below-normal priority. Links to other folders (junctions, symbolic links, mounted drives) are not followed.
/// </summary>
public sealed partial class SpaceReader
{
    /// <summary>Less than this is not kept by name: smaller than one pixel of the map on any screen.</summary>
    public const long MinKeep = 1 << 20;

    private const uint ListFolder = 1, ShareAll = 7, OpenExisting = 3, BackupSemantics = 0x02000000, HardLinks = 0x400000;
    private const uint Folder = 0x10, Reparse = 0x400, Offline = 0x1000, RecallOnOpen = 0x40000, RecallOnRead = 0x400000, NameSurrogate = 0x20000000;
    private const int FileIdBothDirectory = 10, NotFound = 2, PathNotFound = 3, NoMoreFiles = 18;

    // FILE_ID_BOTH_DIR_INFO
    private const int EndOfFile = 40, Allocated = 48, Attributes = 56, NameLength = 60, ReparseTag = 64, FileId = 96, NameAt = 104;

    /// <summary>Only files of this size and more are remembered, so that one with several names is counted once.</summary>
    private const int LinkSize = 1 << 16;

    private const int BufferSize = 1 << 16;

    private readonly object gate = new();
    private readonly Stack<SpaceNode> todo = new();
    private readonly HashSet<long> seen = [];
    private readonly CancellationToken stop;
    private readonly long keep;
    private bool? hasLinks;
    private bool done;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, byte* buffer, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationByHandleW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformationByHandle(SafeFileHandle handle, nint name, uint nameSize, nint serial, nint longest, out uint flags, nint system, uint systemSize);

    [LibraryImport("kernel32.dll", EntryPoint = "GetCompressedFileSizeW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetCompressedFileSize(string name, out uint high);

    /// <param name="used">What is used on the drive, when it is known: from one part in 250,000 of it, files and folders are kept by name.</param>
    public SpaceReader(string root, SpaceNode? top = null, long used = 0, CancellationToken stop = default)
    {
        Root = new(root, true, top);
        (keep, this.stop) = (Math.Max(MinKeep, used / 250000), stop);
    }

    public SpaceNode Root { get; }

    /// <summary>The folders Windows would not let it list.</summary>
    public int Unread { get; private set; }

    /// <summary>Why nothing could be read.</summary>
    public string Error { get; private set; } = "";

    /// <summary>Ends when the last folder has been read, or soon after a stop: what was read until then is kept.</summary>
    public Task Run()
    {
        todo.Push(Root);
        return Task.WhenAll(Start(), Start());
    }

    private Task Start()
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() =>
        {
            try { Work(); ended.SetResult(); }
            catch (Exception e)
            {
                lock (gate) { done = true; Monitor.PulseAll(gate); }
                ended.SetException(e);
            }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Disk space" }.Start();
        return ended.Task;
    }

    private unsafe void Work()
    {
        lock (gate) hasLinks ??= CanHardLink(Root.Path);
        var buffer = (byte*)NativeMemory.AlignedAlloc(BufferSize, 8);
        try
        {
            var inside = new List<SpaceNode>();
            while (true)
            {
                SpaceNode n;
                lock (gate)
                {
                    while (todo.Count == 0 && !done) Monitor.Wait(gate);
                    if (done) return;
                    n = todo.Pop();
                }
                inside.Clear();
                // After a stop the folders still waiting count as empty, so that what was read adds up.
                var error = stop.IsCancellationRequested ? 0 : List(n, buffer, inside);
                lock (gate)
                {
                    // One that was deleted meanwhile is not missed.
                    if (n == Root ? error != 0 : error is not (0 or NotFound or PathNotFound)) Unread++;
                    if (n == Root && error != 0 && n.Files == 0 && inside.Count == 0) Error = new Win32Exception(error).Message;
                    n.Waiting = inside.Count;
                    foreach (var k in inside) todo.Push(k);
                    if (inside.Count == 0) Finish(n);
                    Monitor.PulseAll(gate);
                }
            }
        }
        finally { NativeMemory.AlignedFree(buffer); }
    }

    /// <summary>A folder with nothing left to read in it, and each one above that waited only for it.</summary>
    private void Finish(SpaceNode n)
    {
        while (true)
        {
            n.Sort();
            if (n == Root) { done = true; return; }
            var p = n.Parent!;
            p.Take(n, keep);
            if (--p.Waiting > 0) return;
            n = p;
        }
    }

    /// <summary>Windows' form of a path that may be longer than 260 letters.</summary>
    private static string Long(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;

    private static SafeFileHandle Open(string folder) => CreateFile(Long(folder), ListFolder, ShareAll, 0, OpenExisting, BackupSemantics, 0);

    private static bool CanHardLink(string root)
    {
        using var h = Open(root);
        return !h.IsInvalid && GetVolumeInformationByHandle(h, 0, 0, 0, 0, out var flags, 0, 0) && (flags & HardLinks) != 0;
    }

    /// <summary>Windows' error number, or 0.</summary>
    private unsafe int List(SpaceNode folder, byte* buffer, List<SpaceNode> inside)
    {
        var path = folder.Path;
        using var h = Open(path);
        if (h.IsInvalid) return Marshal.GetLastPInvokeError();
        while (GetFileInformationByHandleEx(h, FileIdBothDirectory, buffer, BufferSize))
        {
            if (stop.IsCancellationRequested) return 0;
            for (var e = buffer; ; e += *(uint*)e)
            {
                Take(folder, path, e, inside);
                if (*(uint*)e == 0) break;
            }
        }
        var error = Marshal.GetLastPInvokeError();
        return error == NoMoreFiles ? 0 : error;
    }

    private unsafe void Take(SpaceNode folder, string path, byte* e, List<SpaceNode> inside)
    {
        var letters = new ReadOnlySpan<char>(e + NameAt, *(int*)(e + NameLength) / 2);
        var has = *(uint*)(e + Attributes);
        if (letters is "." or ".." || (has & Reparse) != 0 && (*(uint*)(e + ReparseTag) & NameSurrogate) != 0) return;
        var name = letters.ToString();
        if ((has & Folder) != 0)
        {
            // A cloud folder that is not on this disk: listing it would fetch it.
            if ((has & RecallOnOpen) == 0) inside.Add(new(name, true, folder));
            return;
        }
        var (size, id) = (*(long*)(e + Allocated), *(long*)(e + FileId));
        if (hasLinks == true && size >= LinkSize && id is not (0 or -1))
            lock (seen) if (!seen.Add(id)) return;
        // Of a file in "Compact OS" form the list says 0; of one in the cloud that is the truth.
        if (size == 0 && *(long*)(e + EndOfFile) >= LinkSize && (has & (Offline | RecallOnOpen | RecallOnRead)) == 0)
        {
            var low = GetCompressedFileSize(Long(path.TrimEnd('\\') + '\\' + name), out var high);
            if (low != uint.MaxValue || Marshal.GetLastPInvokeError() == 0) size = (long)high << 32 | low;
        }
        folder.TakeFile(name, size, keep);
    }
}
