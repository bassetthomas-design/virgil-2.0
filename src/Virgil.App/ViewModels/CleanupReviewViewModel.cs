using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using Virgil.Contracts;
using Virgil.Core.Cleanup;

namespace Virgil.App.ViewModels;

public sealed class CleanupReviewViewModel : ObservableObject
{
    private readonly HashSet<string> _excluded = new(StringComparer.OrdinalIgnoreCase);
    private readonly CleanupZonePreview[] _previews;
    private readonly CleanupReviewLeaf[] _leaves;

    public CleanupReviewViewModel(IEnumerable<CleanupCategoryItem> categories) : this(categories, null) { }

    internal CleanupReviewViewModel(IEnumerable<CleanupCategoryItem> categories, IReadOnlyList<CleanupZonePreview>? order)
    {
        var roots = new List<CleanupReviewNode>();
        var previews = new List<CleanupZonePreview>();
        var allLeaves = new List<CleanupReviewLeaf>();
        var snapshot = order?.ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var category in categories)
        {
            var zones = new List<CleanupReviewNode>();
            var categoryLeaves = new List<CleanupReviewLeaf>();
            foreach (var row in category.Rows.Where(row => snapshot?.Contains(row.Preview) ?? (row.CanSelect && row.IsSelected)))
            {
                var preview = row.Preview;
                previews.Add(preview);
                var leaves = preview.Definition.Id == CleanupZoneId.RecycleBin
                    ? [new CleanupReviewLeaf(RecycleKey, preview.EligibleFileCount, preview.EligibleBytes, true)]
                    : SystemCleanupZones.Handles(preview.Definition.Id)
                        ? [new CleanupReviewLeaf("\0Système:" + preview.Definition.Id, preview.EligibleFileCount, preview.EligibleBytes, true)]
                        : preview.Candidates.Select(candidate => new CleanupReviewLeaf(
                        candidate.FullPath, 1, candidate.SizeBytes, candidate.IsEligible)).ToArray();
                categoryLeaves.AddRange(leaves);
                zones.Add(new CleanupReviewNode(this, row.Title, leaves,
                    () => BuildFolders(preview, leaves), details: row.NatureAndRisk));
            }
            if (zones.Count == 0) continue;
            allLeaves.AddRange(categoryLeaves);
            var node = new CleanupReviewNode(this, category.Title, categoryLeaves, () => zones);
            node.LoadChildren();
            roots.Add(node);
        }

        Categories = roots;
        _previews = (order ?? previews).ToArray();
        _leaves = allLeaves.ToArray();
    }

    private const string RecycleKey = "\0Corbeille";
    public IReadOnlyList<CleanupReviewNode> Categories { get; }
    public bool HasSelection => _leaves.Any(leaf => leaf.CanCheck && !IsExcluded(leaf.Key));

    public string Summary
    {
        get
        {
            var chosen = _leaves.Where(leaf => leaf.CanCheck && !IsExcluded(leaf.Key)).ToArray();
            return $"{chosen.Sum(leaf => leaf.Count)} élément(s) · {CleanupViewModel.FormatBytes(chosen.Sum(leaf => leaf.Bytes))} · Suppression définitive, aucune restauration";
        }
    }

    internal bool IsExcluded(string key) => _excluded.Contains(key);

    internal void ChangeSelection(IEnumerable<CleanupReviewLeaf> leaves, bool selected)
    {
        foreach (var leaf in leaves.Where(leaf => leaf.CanCheck))
        {
            if (selected) _excluded.Remove(leaf.Key);
            else _excluded.Add(leaf.Key);
        }

        foreach (var category in Categories) category.NotifySelection();
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(Summary));
    }

    public IReadOnlyList<CleanupZonePreview> BuildSelection()
    {
        if (_excluded.Count == 0) return _previews;
        var selected = new List<CleanupZonePreview>();
        foreach (var preview in _previews)
        {
            if (preview.Definition.Id == CleanupZoneId.RecycleBin)
            {
                if (!IsExcluded(RecycleKey)) selected.Add(preview);
                continue;
            }

            if (SystemCleanupZones.Handles(preview.Definition.Id))
            {
                if (!IsExcluded("\0Système:" + preview.Definition.Id)) selected.Add(preview);
                continue;
            }

            var candidates = preview.Candidates.Where(candidate => candidate.IsEligible && !IsExcluded(candidate.FullPath)).ToArray();
            if (candidates.Length == 0) continue;
            var remnantZones = preview.Definition.RemnantZones;
            var definition = remnantZones.Count == 0 ? preview.Definition : preview.Definition with
            {
                RemnantZones = remnantZones.Where(remnant => candidates.Any(candidate =>
                    CleanupPathGuard.IsStrictlyUnderRoot(candidate.FullPath, remnant.RootPath))).ToArray()
            };
            selected.Add(preview with
            {
                Definition = definition,
                Candidates = candidates,
                EligibleFileCount = candidates.Length,
                EligibleBytes = candidates.Sum(candidate => candidate.SizeBytes)
            });
        }
        return selected;
    }

    private const int MaxFileNodesPerFolder = 500;

    private IEnumerable<CleanupReviewNode> BuildFolders(CleanupZonePreview preview, CleanupReviewLeaf[] leaves)
    {
        if (preview.Definition.Id == CleanupZoneId.RecycleBin)
        {
            yield return new CleanupReviewNode(this, "Vidage complet de la corbeille", leaves);
            yield break;
        }

        if (SystemCleanupZones.Handles(preview.Definition.Id))
        {
            yield return new CleanupReviewNode(this, "Nettoyage complet de la zone " + preview.Definition.DisplayName, leaves);
            yield break;
        }

        var folders = preview.Candidates.Zip(leaves).GroupBy(pair => Folder(preview.Definition, pair.First.FullPath));
        foreach (var folder in folders)
        {
            var files = folder.ToArray();
            yield return new CleanupReviewNode(this, folder.Key.Label, files.Select(file => file.Second).ToArray(),
                BuildFileNodes, details: Path.Combine(folder.Key.Root, folder.Key.Label));

            IEnumerable<CleanupReviewNode> BuildFileNodes()
            {
                foreach (var file in files.Take(MaxFileNodesPerFolder))
                    yield return new CleanupReviewNode(this, Path.GetFileName(file.First.FullPath), [file.Second],
                        reason: file.First.ExclusionReason, details: $"{file.First.LastWriteTimeUtc.ToLocalTime():g} · {file.First.FullPath}");

                if (files.Length > MaxFileNodesPerFolder)
                {
                    var remaining = files.Skip(MaxFileNodesPerFolder).Select(file => file.Second).ToArray();
                    yield return new CleanupReviewNode(this, $"… et {remaining.Length} autres fichiers", remaining,
                        details: "Regroupés pour garder la fenêtre fluide : ils se cochent et se décochent ensemble.");
                }
            }
        }
    }

    private static (string Root, string Label) Folder(CleanupZoneDefinition definition, string fullPath)
    {
        var root = definition.RemnantZones.FirstOrDefault(zone =>
            CleanupPathGuard.IsStrictlyUnderRoot(fullPath, zone.RootPath))?.RootPath ?? definition.RootPath;
        var directory = Path.GetDirectoryName(fullPath);
        var relative = string.IsNullOrEmpty(root) || directory is null ? "." : Path.GetRelativePath(root, directory);
        return (root, relative == "." ? "." : relative);
    }
}
