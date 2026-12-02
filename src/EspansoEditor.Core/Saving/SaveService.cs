using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using EspansoEditor.Core.Model;
using EspansoEditor.Core.Validation;
using EspansoEditor.Core.Yaml;

namespace EspansoEditor.Core.Saving;

public sealed class SaveOptions
{
    /// <summary>Folder that receives a timestamped copy of every file before it is overwritten.</summary>
    public required string BackupRoot { get; init; }

    /// <summary>How many backup folders to keep at least (see <see cref="SaveService"/> for the full rule).</summary>
    public int KeepBackups { get; init; } = 30;

    /// <summary>Backups younger than this are always kept, however many saves there were.</summary>
    public TimeSpan KeepBackupsFor { get; init; } = TimeSpan.FromDays(7);

    /// <summary>Write even if a file changed on disk since it was opened (it is still backed up first).</summary>
    public bool OverwriteChangedFiles { get; init; }

    // Test hooks: file operations that cannot be made to fail on demand on every system.
    internal Func<string, byte[]>? ReadFile { get; init; }
    internal Action<string, string>? MoveFile { get; init; }
    internal int[] MoveRetryDelaysMs { get; init; } = { 100, 200, 300, 400 };
}

public sealed class SaveResult
{
    public bool Success => Errors.Count == 0 && Conflicts.Count == 0;
    public List<Issue> BlockingIssues { get; } = new();
    public List<string> Errors { get; } = new();

    /// <summary>Files that changed on disk since they were opened. Nothing was written.</summary>
    public List<MatchFile> Conflicts { get; } = new();

    public List<MatchFile> SavedFiles { get; } = new();
    public int SavedSnippets { get; set; }
    public string? BackupFolder { get; set; }

    /// <summary>
    /// Some files were replaced and others were not (for example one was locked by OneDrive or antivirus).
    /// When false and <see cref="Success"/> is false, nothing on disk was changed.
    /// </summary>
    public bool PartlyWritten { get; internal set; }

    /// <summary>Files that were replaced on disk, also when the save as a whole failed part way.</summary>
    public List<MatchFile> WrittenFiles { get; } = new();
}

/// <summary>
/// The safe save: check, build each changed file, read it back and compare, refuse if a file changed on disk,
/// back up, then replace each file in one step. It never throws for a disk problem: the result says what happened,
/// and whether nothing or only part was written.
/// </summary>
public static class SaveService
{
    public static string DefaultBackupRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EspansoSimpleEditor", "backups");

    public static SaveResult Save(EspansoConfig cfg, SaveOptions options)
    {
        var result = new SaveResult();
        try
        {
            SaveCore(cfg, options, result);
        }
        catch (Exception ex)
        {
            // Anything unexpected: say honestly how far the save got.
            result.Errors.Add(result.WrittenFiles.Count == 0
                ? $"The save stopped before anything was written, so nothing was changed: {ex.Message}"
                : $"Only part of the save went through ({ex.Message}). Saved: {string.Join(", ", result.WrittenFiles.Select(f => f.RelativePath))}."
                  + (result.BackupFolder != null ? $" The backup is in {result.BackupFolder}." : ""));
            result.PartlyWritten = result.WrittenFiles.Count > 0;
        }
        return result;
    }

    private static void SaveCore(EspansoConfig cfg, SaveOptions options, SaveResult result)
    {
        var affected = cfg.Files.Where(f => f.HasChanges).ToList();
        if (affected.Count == 0) return;

        // 1. Check snippets that will be written (errors only: the warnings need the whole library and never block).
        var touched = affected.SelectMany(f => f.Snippets).Where(s => s.IsDirty || s.IsNew || s.IsMoved).ToHashSet();
        result.BlockingIssues.AddRange(touched.SelectMany(s => Validator.Errors(s)));
        if (result.BlockingIssues.Count > 0)
        {
            result.Errors.Add("Some snippets need fixing before they can be saved.");
            return;
        }

        // 2. Build and verify every file before writing any. First with the smallest possible edits (a whole-word
        //    switch is one line), then rewriting changed snippets, then, for rare layouts where a "|" block would not
        //    read back right, writing changed text as quoted strings.
        var plan = new List<(MatchFile File, RewriteResult Rewrite, MatchFile Back)>();
        var globals = cfg.GlobalVarNames;
        foreach (var f in affected)
        {
            string? problem = null;
            foreach (var (minimal, quoted) in new[] { (true, false), (false, false), (false, true) })
            {
                try
                {
                    var r = FileRewriter.RewriteWithInfo(f, globals, cfg.GroupDelimiter, forceQuoted: quoted, minimal: minimal);
                    problem = Verifier.Verify(f, r.Text, r.Reemitted, out var back);
                    if (problem == null)
                    {
                        plan.Add((f, r, back));
                        break;
                    }
                }
                catch (Exception ex)
                {
                    problem = $"{f.RelativePath}: {ex.Message}";
                }
            }
            if (problem != null) result.Errors.Add(problem);
        }
        if (result.Errors.Count > 0) return;

        // 3. Did anything change on disk meanwhile? A file that cannot be read now (locked, or a cloud file that is
        //    not downloaded) stops the save before anything is written.
        var read = options.ReadFile ?? System.IO.File.ReadAllBytes;
        var onDisk = new Dictionary<MatchFile, byte[]?>();
        foreach (var (f, _, _) in plan)
        {
            byte[]? bytes;
            try
            {
                bytes = System.IO.File.Exists(f.FullPath) ? read(f.FullPath) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.Errors.Add($"Could not read {f.RelativePath} to check it before saving ({ex.Message}). It may be locked by another program or not downloaded from the cloud. Nothing was written.");
                return;
            }
            onDisk[f] = bytes;
            if ((bytes == null ? "" : MatchFileParser.Hash(bytes)) != f.DiskHash) result.Conflicts.Add(f);
        }
        if (result.Conflicts.Count > 0 && !options.OverwriteChangedFiles) return;
        result.Conflicts.Clear();

        // 4. Back up what is on disk now (the very bytes just checked), flushed to disk.
        var backupDir = NewBackupFolder(options.BackupRoot);
        try
        {
            foreach (var (f, _, _) in plan)
            {
                if (onDisk[f] is not { } bytes) continue;
                var target = Path.Combine(backupDir, f.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                WriteDurably(target, bytes);
            }
            result.BackupFolder = backupDir;
        }
        catch (Exception ex)
        {
            result.Errors.Add($"Could not make the backup, so nothing was saved: {ex.Message}");
            return;
        }

        // 5. Write every new file next to its target first, flushed to disk, then swap them in. Files that gain
        //    snippets are swapped first, so an interrupted save can at worst leave a moved snippet in both files,
        //    never in neither.
        var ordered = plan.OrderBy(p => p.File.Snippets.Any(s => s.IsNew || s.IsMoved) ? 0 : 1).ToList();
        var staged = new List<(MatchFile File, RewriteResult Rewrite, MatchFile Back, string Target, string Tmp, byte[] Bytes)>();
        try
        {
            foreach (var (f, r, back) in ordered)
            {
                var target = ResolveTarget(f.FullPath);
                var bytes = Encode(r.RawText, f.HasBom);
                var tmp = target + ".ese-tmp";
                WriteDurably(tmp, bytes);
                staged.Add((f, r, back, target, tmp, bytes));
            }
        }
        catch (Exception ex)
        {
            foreach (var st in staged) TryDelete(st.Tmp);
            TryDelete(ordered.Count > staged.Count ? ResolveTarget(ordered[staged.Count].File.FullPath) + ".ese-tmp" : null);
            result.Errors.Add($"Could not write the new files, so nothing was changed: {ex.Message}");
            return;
        }

        var move = options.MoveFile ?? ((from, to) => System.IO.File.Move(from, to, overwrite: true));
        var swapped = 0;
        var all = cfg.AllSnippets.ToHashSet();
        try
        {
            foreach (var st in staged)
            {
                MoveWithRetry(move, st.Tmp, st.Target, options.MoveRetryDelaysMs);
                swapped++;
                result.WrittenFiles.Add(st.File);
                // 6. This file is on disk: take over its new positions right away, so after a partial save the
                //    next Ctrl+S sees this file as saved (not "changed on disk") and simply finishes the rest.
                var f = st.File;
                result.SavedSnippets += f.Snippets.Count(s => s.IsDirty || s.IsNew || s.IsMoved) + f.Removed.Count(r => !all.Contains(r));
                result.SavedFiles.Add(f);
                Adopt(f, st.Back, st.Rewrite.RawText, st.Bytes);
            }
        }
        catch (Exception ex)
        {
            foreach (var st in staged.Skip(swapped)) TryDelete(st.Tmp);
            if (swapped == 0)
            {
                result.Errors.Add($"Could not replace {staged[0].File.RelativePath}, so nothing was changed: {ex.Message}");
            }
            else
            {
                result.PartlyWritten = true;
                result.Errors.Add($"Only part of the save went through ({ex.Message}). Saved: {string.Join(", ", result.WrittenFiles.Select(f => f.RelativePath))}; "
                                  + $"not saved: {string.Join(", ", staged.Skip(swapped).Select(st => st.File.RelativePath))}. "
                                  + $"Press Ctrl+S again to save the rest; the backup is in {backupDir}.");
            }
            return;
        }

        Prune(options.BackupRoot, options.KeepBackups, options.KeepBackupsFor, backupDir, DateTime.UtcNow);
    }

    /// <summary>
    /// Replaces the target, retrying for a moment when the file is busy: OneDrive, antivirus and search indexers
    /// often hold a file for a fraction of a second right after it changed.
    /// </summary>
    private static void MoveWithRetry(Action<string, string> move, string from, string to, int[] delaysMs)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                move(from, to);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < delaysMs.Length)
            {
                Thread.Sleep(delaysMs[attempt]);
            }
        }
    }

    /// <summary>Writes a file and flushes it to the disk itself (not just the cache), so a power cut cannot leave it empty.</summary>
    internal static void WriteDurably(string path, byte[] bytes)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        fs.Write(bytes, 0, bytes.Length);
        fs.Flush(flushToDisk: true);
    }

    /// <summary>Writes through a symbolic link to the real file, so the link itself survives.</summary>
    private static string ResolveTarget(string path)
    {
        try
        {
            var target = new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true);
            return target?.FullName ?? path;
        }
        catch
        {
            return path;
        }
    }

    private static void TryDelete(string? path)
    {
        if (path == null) return;
        try { System.IO.File.Delete(path); } catch { /* best effort */ }
    }

    /// <summary>The bytes for text that already has its line endings, with the file's byte-order mark if it had one.</summary>
    internal static byte[] Encode(string rawText, bool bom)
    {
        var body = new UTF8Encoding(false).GetBytes(rawText);
        if (!bom) return body;
        var bytes = new byte[body.Length + 3];
        bytes[0] = 0xEF; bytes[1] = 0xBB; bytes[2] = 0xBF;
        body.CopyTo(bytes, 3);
        return bytes;
    }

    /// <summary>True when two paths name the same file (full paths compared, ignoring case on Windows).</summary>
    internal static bool SamePath(string a, string b)
    {
        string Full(string p)
        {
            var full = Path.GetFullPath(p);
            try
            {
                // Follow a symbolic link, so a link to the input counts as the input.
                if (new FileInfo(full).ResolveLinkTarget(returnFinalTarget: true) is { } t) full = t.FullName;
            }
            catch { /* not a link, or not reachable: compare as given */ }
            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        var cmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(Full(a), Full(b), cmp);
    }

    /// <summary>After a successful write, take over positions and names from the file as written.</summary>
    /// <param name="back">The written text as the verifier read it back.</param>
    private static void Adopt(MatchFile f, MatchFile back, string rawText, byte[] bytes)
    {
        var pool = new Verifier.Index(back.Snippets.Count);
        for (var i = 0; i < back.Snippets.Count; i++) pool.Add(back.Snippets[i].OriginalSignature ?? back.Snippets[i].SemanticSignature(), i);
        var used = new bool[back.Snippets.Count];
        foreach (var s in f.Snippets)
        {
            var i = pool.Take(s.SemanticSignature(), used);
            if (i < 0) continue;
            var a = back.Snippets[i];
            // A snippet moved in from a file that has not been rewritten yet: that file must still remove it from
            // its old place, so it keeps a copy with the old position.
            if (s.OriginFile is { } old && !ReferenceEquals(old, f) && old.Removed.IndexOf(s) is var at and >= 0)
                old.Removed[at] = s.CopyForRemoval();
            s.Span = a.Span;
            s.OriginFile = f;
            s.OriginGroup = s.Group;
            s.OriginalCanonical = a.OriginalCanonical;
            s.OriginalValueCanonical = a.OriginalValueCanonical;
            s.EndsWithBlockScalar = a.EndsWithBlockScalar;
            s.EndsWithKeepBlock = a.EndsWithKeepBlock;
            s.OriginalSignature = a.OriginalSignature;
            s.OriginalWord = a.OriginalWord;
            s.WordLayout = a.WordLayout;
            s.Comments.Clear();
            s.Comments.AddRange(a.Comments);
            if (!s.IsAdvanced)
            {
                s.Body = a.Body; // picks up the variable names that were written
                s.VarOrder = a.VarOrder;
                s.OriginalHtml = a.OriginalHtml;
                s.HtmlParagraphTag = a.HtmlParagraphTag;
                s.OriginalHtmlKey = a.OriginalHtmlKey;
            }
            s.IsDirty = false;
        }
        foreach (var r in f.Removed.ToList())
        {
            // Moved-away snippets now belong to their new file; deleted ones are gone.
            f.Removed.Remove(r);
        }
        f.Text = back.Text;
        f.RawText = rawText;
        f.Newline = MatchFileParser.MajorityNewline(rawText);
        f.DiskHash = MatchFileParser.Hash(bytes);
        f.HasMatchesKey = back.HasMatchesKey;
        f.MatchesKeyLineEnd = back.MatchesKeyLineEnd;
        f.ItemIndent = back.ItemIndent;
        f.BlankLineBetweenItems = back.BlankLineBetweenItems;
        f.RootCanonicalWithoutMatches = back.RootCanonicalWithoutMatches;
        f.MarkerDelimiter = back.MarkerDelimiter;
        f.Groups.Clear();
        f.Groups.AddRange(back.Groups);
        f.NewGroups.RemoveAll(g => f.Groups.Any(m => m.Name == g));
    }

    // ---------- backups ----------

    // Backup folders are named after the moment of the save in UTC, e.g. "20261202-143824-102Z" (a "-2" suffix if two
    // saves land in the same millisecond). Versions up to 0.1.8 used local time without the "Z"; those are still
    // recognised. Any other folder in the backup root is not ours and is never touched.
    private static readonly Regex StampRegex = new(@"^(?<t>\d{8}-\d{6}-\d{3})(?<z>Z)?(?:-\d+)?$", RegexOptions.CultureInvariant);
    private const string StampFormat = "yyyyMMdd-HHmmss-fff";

    private static string NewBackupFolder(string root)
    {
        var stamp = DateTime.UtcNow.ToString(StampFormat, CultureInfo.InvariantCulture) + "Z";
        var dir = Path.Combine(root, stamp);
        for (var n = 2; Directory.Exists(dir); n++) dir = Path.Combine(root, stamp + "-" + n);
        return dir;
    }

    /// <summary>The save time (UTC) a backup folder name stands for, or null when the folder is not one of ours.</summary>
    internal static DateTime? StampTime(string folderName)
    {
        var m = StampRegex.Match(folderName);
        if (!m.Success) return null;
        if (!DateTime.TryParseExact(m.Groups["t"].Value, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) return null;
        return m.Groups["z"].Success ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : DateTime.SpecifyKind(t, DateTimeKind.Local).ToUniversalTime();
    }

    /// <summary>
    /// Removes old backup folders. The rule: only folders named like our own backups are ever considered, and of
    /// those a folder is kept when ANY of these holds:
    ///   - it is the backup this save just made;
    ///   - it is one of the newest <paramref name="keep"/> backups (by the time in its name);
    ///   - it is younger than <paramref name="keepFor"/> (7 days by default), however many saves that is;
    ///   - it holds the oldest backup of some file, so the version from before the first edit is always kept.
    /// Everything else of ours is deleted. Pruning never fails a save.
    /// </summary>
    internal static void Prune(string root, int keep, TimeSpan keepFor, string? current, DateTime utcNow)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            var ours = new List<(string Path, DateTime Time)>();
            foreach (var d in Directory.GetDirectories(root))
            {
                if (StampTime(Path.GetFileName(d)) is { } t) ours.Add((d, t));
            }
            ours = ours.OrderByDescending(x => x.Time).ThenByDescending(x => Path.GetFileName(x.Path), StringComparer.Ordinal).ToList();

            var cmp = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var kept = new HashSet<string>(cmp);
            if (current != null) kept.Add(Path.GetFullPath(current));
            foreach (var (path, time) in ours.Take(Math.Max(keep, 1))) kept.Add(Path.GetFullPath(path));
            foreach (var (path, time) in ours.Where(x => utcNow - x.Time < keepFor)) kept.Add(Path.GetFullPath(path));

            // The oldest backup of each file.
            var oldest = new Dictionary<string, string>(cmp);
            foreach (var (path, _) in ours.AsEnumerable().Reverse())
            {
                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    oldest.TryAdd(Path.GetRelativePath(path, file), Path.GetFullPath(path));
            }
            foreach (var p in oldest.Values) kept.Add(p);

            foreach (var (path, _) in ours)
            {
                if (kept.Contains(Path.GetFullPath(path))) continue;
                try { Directory.Delete(path, recursive: true); } catch { /* try again next time */ }
            }
        }
        catch
        {
            // Pruning is housekeeping; never fail a save over it.
        }
    }
}
