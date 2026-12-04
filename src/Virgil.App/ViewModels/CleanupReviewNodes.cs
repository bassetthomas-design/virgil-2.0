using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Virgil.App.ViewModels;

public sealed class CleanupReviewNode : ObservableObject
{
    private static readonly CleanupReviewNode Placeholder = new();
    private readonly CleanupReviewViewModel? _review;
    private readonly IReadOnlyList<CleanupReviewLeaf> _leaves = [];
    private Func<IEnumerable<CleanupReviewNode>>? _loadChildren;
    private bool _isExpanded;

    private CleanupReviewNode() { }

    internal CleanupReviewNode(CleanupReviewViewModel review, string title,
        IReadOnlyList<CleanupReviewLeaf> leaves, Func<IEnumerable<CleanupReviewNode>>? loadChildren = null,
        string? reason = null, string? details = null)
    {
        _review = review;
        Title = title;
        _leaves = leaves;
        _loadChildren = loadChildren;
        Reason = reason;
        Details = details;
        FileCount = leaves.Sum(leaf => leaf.Count);
        Bytes = leaves.Sum(leaf => leaf.Bytes);
        CanCheck = leaves.Any(leaf => leaf.CanCheck);
        if (loadChildren is not null) Children.Add(Placeholder);
    }

    public string? Title { get; }
    public string? Reason { get; }
    public string? Details { get; }
    public long Bytes { get; }
    public int FileCount { get; }
    public bool CanCheck { get; }
    public string Metrics => $"{CleanupViewModel.FormatBytes(Bytes)} · {FileCount} fichier(s)";
    public ObservableCollection<CleanupReviewNode> Children { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!SetProperty(ref _isExpanded, value) || !value || _loadChildren is null) return;
            LoadChildren();
        }
    }

    internal void LoadChildren()
    {
        if (_loadChildren is not { } load) return;
        _loadChildren = null;
        Children.Clear();
        foreach (var child in load()) Children.Add(child);
    }

    public bool? IsChecked
    {
        get
        {
            if (!CanCheck) return false;
            var checkedCount = 0;
            var selectableCount = 0;
            foreach (var leaf in _leaves)
            {
                if (!leaf.CanCheck) continue;
                selectableCount++;
                if (!_review!.IsExcluded(leaf.Key)) checkedCount++;
            }
            return checkedCount == 0 ? false : checkedCount == selectableCount ? true : null;
        }
        // WPF passe de coché à indéterminé au clic sur une case tri-état.
        // L'état indéterminé reste calculé exclusivement à partir des descendants.
        set
        {
            if (CanCheck) _review!.ChangeSelection(_leaves, value == true);
        }
    }

    internal void NotifySelection()
    {
        OnPropertyChanged(nameof(IsChecked));
        foreach (var child in Children)
            if (child != Placeholder) child.NotifySelection();
    }
}

internal sealed record CleanupReviewLeaf(string Key, int Count, long Bytes, bool CanCheck);
