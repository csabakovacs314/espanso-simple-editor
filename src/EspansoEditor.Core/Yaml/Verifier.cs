using EspansoEditor.Core.Model;

namespace EspansoEditor.Core.Yaml;

/// <summary>
/// Reads the new file text back and checks it says exactly what the editor intended:
/// every untouched snippet unchanged, every edited snippet as shown on screen, nothing else changed.
/// </summary>
public static class Verifier
{
    /// <param name="reemitted">Untouched snippets the rewrite had to rewrite anyway; checked by meaning instead of byte form.</param>
    public static string? Verify(MatchFile original, string newText, IReadOnlySet<Snippet>? reemitted = null) =>
        Verify(original, newText, reemitted, out _);

    /// <param name="back">The new text as read back, so a save can take over positions without reading it again.</param>
    internal static string? Verify(MatchFile original, string newText, IReadOnlySet<Snippet>? reemitted, out MatchFile back)
    {
        back = MatchFileParser.ParseText(original.FullPath, original.RelativePath, newText, original.IsPackage, detectJira: false);
        if (back.LoadError != null) return $"The new version of {original.RelativePath} could not be read back ({back.LoadError}).";
        if (back.ReadOnlyReason != null && !original.IsPackage) return $"The new version of {original.RelativePath} has an unexpected layout ({back.ReadOnlyReason}).";
        if (back.RootCanonicalWithoutMatches != original.RootCanonicalWithoutMatches)
            return $"Settings outside the snippets in {original.RelativePath} would change. Nothing was saved.";

        // Each snippet read back may answer for one snippet only. Lookups are by key (canonical form and group for
        // untouched snippets, meaning for edited ones), first unused match in file order, so a big file stays fast.
        var actual = back.Snippets;
        var used = new bool[actual.Count];
        var byCanon = new Index(actual.Count);
        var bySig = new Index(actual.Count);
        for (var i = 0; i < actual.Count; i++)
        {
            byCanon.Add(actual[i].OriginalCanonical + "\u001d" + actual[i].Group, i);
            bySig.Add(actual[i].OriginalSignature ?? actual[i].SemanticSignature(), i);
        }

        var removed = new HashSet<Snippet>(original.Removed);
        var left = actual.Count;
        foreach (var s in original.Snippets)
        {
            var untouched = s.Span != null && ReferenceEquals(s.OriginFile, original) && !removed.Contains(s) && !s.IsDirty
                            && !(reemitted?.Contains(s) ?? false);
            int index;
            if (untouched)
            {
                index = byCanon.Take(s.OriginalCanonical + "\u001d" + s.Group, used);
                if (index < 0) return $"\"{s.DisplayName}\" would change although it was not edited. Nothing was saved.";
            }
            else
            {
                index = bySig.Take(s.SemanticSignature(), used);
                if (index < 0) return $"\"{s.DisplayName}\" would not be saved exactly as shown. Nothing was saved.";
            }
            left--;
        }
        if (left > 0) return $"{original.RelativePath} would gain {left} unexpected snippet(s). Nothing was saved.";
        return null;
    }

    /// <summary>Key to positions in file order; hands out the first position not used yet.</summary>
    internal sealed class Index(int capacity)
    {
        private readonly Dictionary<string, Queue<int>> _map = new(capacity);

        public void Add(string key, int i)
        {
            if (!_map.TryGetValue(key, out var q)) _map[key] = q = new Queue<int>();
            q.Enqueue(i);
        }

        public int Take(string key, bool[] used)
        {
            if (!_map.TryGetValue(key, out var q)) return -1;
            while (q.Count > 0)
            {
                var i = q.Dequeue();
                if (used[i]) continue;
                used[i] = true;
                return i;
            }
            return -1;
        }
    }
}
