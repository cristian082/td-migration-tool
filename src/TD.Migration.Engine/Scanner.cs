using System.IO.Enumeration;
using TD.Migration.Core;

namespace TD.Migration.Engine;

/// <summary>
/// Analisi preliminare: percorre gli elementi selezionati e costruisce l'elenco dei file (manifest).
/// Non segue junction né collegamenti simbolici, salta i file solo-cloud e registra il motivo di ogni esclusione.
/// </summary>
public sealed class Scanner
{
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;

    public IReadOnlyList<string> GlobalExcludes { get; init; } = [];

    public ScanResult Scan(IEnumerable<MigrationItem> items, ComputerInfo computer, IEnumerable<UserProfileInfo> users,
        IProgress<ProgressInfo>? progress = null, CancellationToken ct = default)
    {
        var result = new ScanResult { Computer = computer };
        result.Users = users.Select(u => new UserProfileInfo
        {
            UserName = u.UserName, Sid = u.Sid, ProfilePath = u.ProfilePath, IsCurrentUser = u.IsCurrentUser, LastUseUtc = u.LastUseUtc,
        }).ToList();
        var selected = items.Where(i => i.Selected).ToList();
        result.Items = selected;
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in selected)
        {
            if (!ids.Add(it.Id)) throw new MigrationException($"Identificativo di elemento duplicato: {it.Id}");
            PathSafety.ValidateRelative(it.Id);
        }

        var tracker = new ProgressTracker(OperationPhase.Analysis, 0, 0, progress);
        foreach (var item in selected)
        {
            ct.ThrowIfCancellationRequested();
            item.FileCount = 0; item.TotalBytes = 0;
            item.Exists = Directory.Exists(item.SourcePath);
            if (!item.Exists) continue;
            // Le sottocartelle che appartengono a un altro elemento selezionato vengono lasciate a quell'elemento.
            var nested = selected.Where(o => o != item && Directory.Exists(o.SourcePath)
                    && PathSafety.IsSameOrInside(o.SourcePath, item.SourcePath)
                    && !PathSafety.IsSameOrInside(item.SourcePath, o.SourcePath))
                .Select(o => Path.TrimEndingDirectorySeparator(Path.GetFullPath(o.SourcePath))).ToList();
            ScanItem(item, nested, result, tracker, ct);
        }
        for (int i = 0; i < result.Files.Count; i++) result.Files[i].Index = i;
        tracker.Report(true);
        return result;
    }

    private void ScanItem(MigrationItem item, List<string> nested, ScanResult result, ProgressTracker tracker, CancellationToken ct)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(item.SourcePath));
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0, ReturnSpecialDirectories = false,
        };
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = stack.Pop();
            List<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options).ToList(); }
            catch (UnauthorizedAccessException e) { Skip(result, item, dir, SkipReason.AccessDenied, e.Message); continue; }
            catch (DirectoryNotFoundException e) { Skip(result, item, dir, SkipReason.NotFound, e.Message); continue; }
            catch (IOException e) { Skip(result, item, dir, SkipReason.Error, e.Message); continue; }

            foreach (var entry in entries)
            {
                var rel = Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');
                if (IsExcluded(entry.Name, rel, item)) continue;

                FileAttributes attrs;
                try { attrs = entry.Attributes; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Skip(result, item, entry.FullName, SkipReason.Error, e.Message); continue; }

                if (entry is DirectoryInfo d)
                {
                    if (attrs.HasFlag(FileAttributes.ReparsePoint) && SafeLinkTarget(d) is { } target)
                    {
                        Skip(result, item, d.FullName, SkipReason.ReparsePoint, $"Collegamento non seguito → {target}");
                        continue;
                    }
                    var full = Path.TrimEndingDirectorySeparator(d.FullName);
                    if (nested.Any(n => n.Equals(full, PathSafety.PathComparison))) continue;
                    if (depth < item.MaxDepth) stack.Push((d.FullName, depth + 1));
                    continue;
                }

                var f = (FileInfo)entry;
                if (item.IncludeFilePatterns.Count > 0 && !item.IncludeFilePatterns.Any(p => Match(p, f.Name))) continue;
                if ((attrs & (RecallOnDataAccess | RecallOnOpen | FileAttributes.Offline)) != 0)
                {
                    Skip(result, item, f.FullName, SkipReason.CloudOnly, "File disponibile solo nel cloud (segnaposto OneDrive o simile).");
                    continue;
                }
                if (attrs.HasFlag(FileAttributes.ReparsePoint) && SafeLinkTarget(f) is { } ft)
                {
                    Skip(result, item, f.FullName, SkipReason.ReparsePoint, $"Collegamento simbolico non copiato → {ft}");
                    continue;
                }
                try { PathSafety.ValidateRelative(rel); }
                catch (InvalidDataException e) { Skip(result, item, f.FullName, SkipReason.Error, e.Message); continue; }

                long size; DateTime mtime, ctime;
                try { size = f.Length; mtime = f.LastWriteTimeUtc; ctime = f.CreationTimeUtc; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Skip(result, item, f.FullName, SkipReason.Error, e.Message); continue; }

                result.Files.Add(new FileRecord
                {
                    ItemId = item.Id, RelativePath = rel, Size = size, LastWriteUtc = mtime, CreationUtc = ctime,
                    Attributes = attrs & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.Archive),
                });
                item.FileCount++;
                item.TotalBytes += size;
                tracker.AddBytes(size);
                tracker.FileDone(f.FullName);
            }
        }
    }

    private bool IsExcluded(string name, string rel, MigrationItem item)
    {
        foreach (var p in GlobalExcludes) if (MatchPattern(p, name, rel)) return true;
        foreach (var p in item.ExcludePatterns) if (MatchPattern(p, name, rel)) return true;
        return false;
    }

    private static bool MatchPattern(string pattern, string name, string rel) =>
        pattern.Contains('/') ? Match(pattern, rel) : Match(pattern, name);

    internal static bool Match(string pattern, string text) =>
        FileSystemName.MatchesSimpleExpression(pattern, text, ignoreCase: true);

    private static string? SafeLinkTarget(FileSystemInfo info)
    {
        try { return info.LinkTarget; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "(sconosciuto)"; }
    }

    private static void Skip(ScanResult r, MigrationItem item, string path, SkipReason reason, string detail) =>
        r.Skipped.Add(new SkippedEntry { Path = path, Reason = reason, Detail = detail, ItemId = item.Id });
}
