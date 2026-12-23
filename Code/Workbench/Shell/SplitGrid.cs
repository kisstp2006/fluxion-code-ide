// SPDX-License-Identifier: MIT OR Apache-2.0
using Fluxion.Code.Workbench.Configuration;

namespace Fluxion.Code.Workbench.Shell;

/// <summary>Where something goes beside something else.</summary>
public enum GridEdge { Left, Right, Above, Below }

/// <summary>Room divided into rows and columns of any depth. There is always something in it.</summary>
public sealed class SplitGrid<T> where T : class
{
    public SplitGrid(T first) => Root = new Node { Item = first };

    private SplitGrid(Node root) => Root = root;

    /// <summary>An item, or a row or column of others.</summary>
    public sealed class Node
    {
        public T? Item { get; internal set; }
        /// <summary>Whether its parts are below each other, and not beside.</summary>
        public bool IsColumn { get; internal set; }
        public List<Node> Parts { get; internal init; } = [];
        /// <summary>How much of the row or column it is in is its own, of one.</summary>
        public float Share { get; internal set; } = 1;

        /// <summary>Moves the edge after a part. Its neighbour gives the room or takes it, and the others stay.</summary>
        /// <param name="share">What the part is to have.</param>
        public void Move(int part, float share, float least)
        {
            var both = Parts[part].Share + Parts[part + 1].Share;
            Parts[part].Share = both < least * 2 ? both / 2 : Math.Clamp(share, least, both - least);
            Parts[part + 1].Share = both - Parts[part].Share;
        }
    }

    public Node Root { get; private set; }

    /// <summary>All there is, from the left to the right and from above down.</summary>
    public IEnumerable<T> Items => In(Root);

    private static IEnumerable<T> In(Node node) => node.Item is { } item ? [item] : node.Parts.SelectMany(In);

    /// <summary>Puts something new beside something, which gives it half of its room.</summary>
    public void Split(T at, GridEdge edge, T added)
    {
        var (place, row) = Find(Root, null, at) ?? throw new ArgumentException("It is not in the grid.", nameof(at));
        var isColumn = edge is GridEdge.Above or GridEdge.Below;
        var share = place.Share / 2;
        if (row?.IsColumn != isColumn)
        {
            // The place itself becomes the row, with what was in it as the first part.
            var old = new Node { Item = place.Item };
            (place.Item, place.IsColumn, share) = (null, isColumn, 0.5f);
            place.Parts.Add(old);
            (place, row) = (old, place);
        }

        place.Share = share;
        row!.Parts.Insert(row.Parts.IndexOf(place) + (edge is GridEdge.Right or GridEdge.Below ? 1 : 0), new Node { Item = added, Share = share });
    }

    /// <summary>Takes something out, and gives its room to those beside it. The last one stays.</summary>
    /// <returns>Whether it went.</returns>
    public bool Remove(T item)
    {
        if (Find(Root, null, item) is not { } found || found.Row is not { } row) return false;
        row.Parts.Remove(found.Place);
        Root = Tidy(Root) ?? Root;
        return true;
    }

    /// <summary>Gives each part of a row or column as much as the others.</summary>
    public void Even() => Even(Root);

    private static void Even(Node node)
    {
        foreach (var part in node.Parts)
        {
            part.Share = 1f / node.Parts.Count;
            Even(part);
        }
    }

    public SavedSplit Keep(Func<T, SavedSide> keep) => Keep(Root, keep);

    private static SavedSplit Keep(Node node, Func<T, SavedSide> keep) => new()
    {
        Share = node.Share, IsColumn = node.IsColumn, Side = node.Item is { } item ? keep(item) : null, Parts = node.Item is null ? [.. node.Parts.Select(part => Keep(part, keep))] : null,
    };

    /// <summary>What was kept, or null where there is nothing in it.</summary>
    public static SplitGrid<T>? Of(SavedSplit kept, Func<SavedSide, T> make) => Tidy(Read(kept, make)) is { } root ? new SplitGrid<T>(root) : null;

    private static Node Read(SavedSplit kept, Func<SavedSide, T> make) => kept.Side is { } side
        ? new Node { Item = make(side), Share = kept.Share }
        : new Node { IsColumn = kept.IsColumn, Share = kept.Share, Parts = [.. (kept.Parts ?? []).Select(part => Read(part, make))] };

    /// <summary>Has no row with fewer than two parts, no row in a row, and shares that come to one.</summary>
    private static Node? Tidy(Node node)
    {
        if (node.Item is not null) return node;
        for (var index = node.Parts.Count - 1; index >= 0; index--)
        {
            var part = Tidy(node.Parts[index]);
            node.Parts.RemoveAt(index);
            if (part is null) continue;
            if (!(part.Share > 0 && float.IsFinite(part.Share))) part.Share = 0;
            if (part.Item is not null || part.IsColumn != node.IsColumn) node.Parts.Insert(index, part);
            else node.Parts.InsertRange(index, part.Parts.Select(inner =>
            {
                inner.Share *= part.Share;
                return inner;
            }));
        }

        if (node.Parts.Count < 2)
        {
            if (node.Parts.Count == 0) return null;
            node.Parts[0].Share = node.Share;
            return node.Parts[0];
        }

        var sum = node.Parts.Sum(static part => part.Share);
        foreach (var part in node.Parts) part.Share = sum > 0 && !node.Parts.Exists(static other => other.Share == 0) ? part.Share / sum : 1f / node.Parts.Count;
        return node;
    }

    private static (Node Place, Node? Row)? Find(Node node, Node? row, T item)
    {
        if (node.Item == item) return (node, row);
        foreach (var part in node.Parts)
            if (Find(part, node, item) is { } found) return found;
        return null;
    }
}
