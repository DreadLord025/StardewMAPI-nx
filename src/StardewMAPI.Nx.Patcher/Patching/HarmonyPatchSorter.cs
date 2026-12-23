namespace StardewMAPI.Nx.Patcher;

/// <summary>
/// Port of Harmony 2.x <c>PatchSorter</c> (Lib.Harmony 2.3.3 <c>HarmonyLib/PatchSorter.cs</c>):
/// patches of one kind on one target are ordered by priority descending, then <c>before</c>/<c>after</c>
/// owner dependency graph, with cycles broken from the least important waiting patch.
/// </summary>
internal static class HarmonyPatchSorter
{
    private sealed class Node
    {
        public required (ResolvedPatch Resolved, PatchInjectionPlan Plan) Item { get; init; }

        public required int Index { get; init; }

        public required string Owner { get; init; }

        public HashSet<Node> Before { get; } = [];

        public HashSet<Node> After { get; } = [];
    }

    public static List<(ResolvedPatch Resolved, PatchInjectionPlan Plan)> Sort(
        IReadOnlyList<(ResolvedPatch Resolved, PatchInjectionPlan Plan)> plans,
        Func<ResolvedPatch, string> ownerSelector)
    {
        if (plans.Count <= 1)
        {
            return [.. plans];
        }

        // Registration index stand-in: deterministic (priority descending, then source assembly/type/method).
        var ordered = plans
            .OrderByDescending(p => p.Resolved.Info.Priority)
            .ThenBy(p => p.Resolved.Info.SourceAssembly, StringComparer.Ordinal)
            .ThenBy(p => p.Resolved.Info.SourceType, StringComparer.Ordinal)
            .ThenBy(p => p.Resolved.Info.SourceMethod, StringComparer.Ordinal)
            .ToList();
        var nodes = new List<Node>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            nodes.Add(new Node { Item = ordered[i], Index = i, Owner = ownerSelector(ordered[i].Resolved) });
        }

        foreach (var node in nodes)
        {
            var info = node.Item.Resolved.Info;
            foreach (var other in nodes)
            {
                if (ContainsOwner(info.Before, other.Owner))
                {
                    node.Before.Add(other);
                    other.After.Add(node);
                }

                if (ContainsOwner(info.After, other.Owner))
                {
                    node.After.Add(other);
                    other.Before.Add(node);
                }
            }
        }

        var handled = new HashSet<Node>();
        var result = new List<Node>(nodes.Count);
        var waiting = new List<Node>();
        var queue = new Queue<Node>(nodes);
        while (queue.Count != 0)
        {
            foreach (var item in queue)
            {
                if (item.After.All(handled.Contains))
                {
                    AddNode(item);
                    if (item.Before.Count != 0)
                    {
                        ProcessWaitingList();
                    }
                }
                else
                {
                    waiting.Add(item);
                }
            }

            CullDependency();
            queue = new Queue<Node>(waiting);
            waiting.Clear();
        }

        return result.Select(node => node.Item).ToList();

        void AddNode(Node node)
        {
            result.Add(node);
            handled.Add(node);
        }

        void ProcessWaitingList()
        {
            int count = waiting.Count;
            int index = 0;
            while (index < count)
            {
                var node = waiting[index];
                if (node.After.All(handled.Contains))
                {
                    waiting.Remove(node);
                    AddNode(node);
                    count--;
                    index = 0;
                }
                else
                {
                    index++;
                }
            }
        }

        void CullDependency()
        {
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                var node = waiting[i];
                Node? unresolved = null;
                foreach (var dependency in node.After)
                {
                    if (!handled.Contains(dependency))
                    {
                        unresolved = dependency;
                        break;
                    }
                }

                if (unresolved is not null)
                {
                    node.After.Remove(unresolved);
                    unresolved.Before.Remove(node);
                    return;
                }
            }
        }
    }

    private static bool ContainsOwner(IReadOnlyList<string> owners, string owner)
    {
        for (int i = 0; i < owners.Count; i++)
        {
            if (string.Equals(owners[i], owner, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
