namespace Generalmajor.Engine;

/// <summary>Where the window is in the folders, and where it has been.</summary>
public sealed class SpaceWalk
{
    private readonly List<SpaceNode> been = [];
    private readonly SpaceNode top;

    public SpaceWalk(SpaceNode top) => (this.top, Now) = (top, top);

    public SpaceNode Now { get; private set; }

    /// <summary>Where Up stops: the one drive, or This PC when there are several.</summary>
    public SpaceNode Home => top.Kids is [var only] ? only : top;

    public bool CanBack => been.Count > 0;

    /// <summary>From home to here.</summary>
    public IReadOnlyList<SpaceNode> Trail
    {
        get
        {
            var all = new List<SpaceNode>();
            for (var n = Now; n is not null; n = n.Parent)
            {
                all.Insert(0, n);
                if (n == Home) break;
            }
            return all;
        }
    }

    /// <summary>The folder above, past the folders of a chain, which would only lead back here.</summary>
    public SpaceNode? Up
    {
        get
        {
            if (Now == Home) return null;
            var p = Now.Parent;
            while (p is not null && p != Home && p.ChainEnd == Now) p = p.Parent;
            return p is null || p.ChainEnd == Now ? null : p;
        }
    }

    /// <summary>Into a folder; through a chain to its last one.</summary>
    public void Go(SpaceNode to, bool remember = true)
    {
        if (!to.IsFolder || to.ChainEnd is var end && end == Now) return;
        if (remember) been.Add(Now);
        if (been.Count > 200) been.RemoveAt(0);
        Now = end;
    }

    public void Back()
    {
        if (been.Count == 0) return;
        var to = been[^1];
        been.RemoveAt(been.Count - 1);
        Go(to, false);
    }
}
