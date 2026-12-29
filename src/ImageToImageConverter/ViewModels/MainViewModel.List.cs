using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ImageToImageConverter.Core.Planning;
using ImageToImageConverter.Localization;

namespace ImageToImageConverter.ViewModels;

public sealed partial class MainViewModel
{
    // ------------------------------------------------------------------ Elenco file

    public ObservableCollection<ItemViewModel> Items { get; private set; }

    [ObservableProperty]
    private ICollectionView _itemsView;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private ListFilter _filter = ListFilter.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private ItemViewModel? _selectedItem;

    public bool HasItems => Items.Count > 0;

    public bool HasSelection => SelectedItem != null;

    partial void OnSearchTextChanged(string value) => ItemsView.Refresh();

    partial void OnFilterChanged(ListFilter value) => ItemsView.Refresh();

    partial void OnSelectedItemChanged(ItemViewModel? value) => _ = LoadPreviewAsync(value);

    private ICollectionView CreateView(ObservableCollection<ItemViewModel> source)
    {
        var view = CollectionViewSource.GetDefaultView(source);
        view.Filter = o => o is ItemViewModel vm && vm.MatchesSearch(SearchText) && MatchesFilter(vm);
        return view;
    }

    private bool MatchesFilter(ItemViewModel vm) => Filter switch
    {
        ListFilter.Checked => vm.IsChecked,
        ListFilter.ToConvert => vm.State is ItemState.Ready or ItemState.Mismatch,
        ListFilter.Problems => vm.State is ItemState.Unreadable or ItemState.Mismatch,
        ListFilter.Converted => vm.Outcome == OutcomeKind.Converted,
        ListFilter.Failed => vm.Outcome == OutcomeKind.Failed,
        _ => true,
    };

    private void SortItemsByPath()
    {
        var sorted = Items.OrderBy(i => i.FullPath, StringComparer.OrdinalIgnoreCase).ToList();
        var selected = SelectedItem;
        Items = new ObservableCollection<ItemViewModel>(sorted);
        OnPropertyChanged(nameof(Items));
        ItemsView = CreateView(Items);
        SelectedItem = selected;
    }

    private void OnItemCheckedChanged()
    {
        if (!IsBusy)
        {
            UpdateSummary();
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void Clear()
    {
        Items.Clear();
        _knownPaths.Clear();
        SelectedItem = null;
        ClearBanner();
        SetStatus(() => Loc.Get("Status_Cleared"));
        UpdateSummary();
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void RemoveItems(IList? selection)
    {
        var toRemove = (selection?.OfType<ItemViewModel>() ?? (SelectedItem != null ? [SelectedItem] : [])).ToList();
        if (toRemove.Count == 0)
        {
            return;
        }

        // Remember each row and where it was, so Undo can put it back without a new analysis.
        var batch = toRemove
            .Select(vm => (Item: vm, Index: Items.IndexOf(vm)))
            .Where(r => r.Index >= 0)
            .OrderBy(r => r.Index)
            .ToList();
        foreach (var vm in toRemove)
        {
            Items.Remove(vm);
            _knownPaths.Remove(vm.FullPath);
        }
        ReevaluateAll();

        // Consecutive removals add up: one Undo restores all of them.
        var earlier = CanUndoRemove ? _removedBatches.ToList() : [];
        earlier.Add(batch);
        int count = earlier.Sum(b => b.Count);
        ShowBanner(() => Loc.Format("Banner_Removed", count), BannerKind.Info);
        _removedBatches.AddRange(earlier);
        CanUndoRemove = true;
    }

    private bool CanUndo() => CanUndoRemove && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void UndoRemove()
    {
        // Undo the latest removal first: each batch's indices refer to the list as it was then.
        for (int b = _removedBatches.Count - 1; b >= 0; b--)
        {
            foreach (var (vm, index) in _removedBatches[b])
            {
                Items.Insert(Math.Min(index, Items.Count), vm);
                _knownPaths.Add(vm.FullPath);
            }
        }
        ClearBanner();
        ReevaluateAll();
    }

    [RelayCommand]
    private void CheckToConvert()
    {
        foreach (var vm in ItemsView.Cast<ItemViewModel>())
        {
            vm.IsChecked = vm.CanConvert && vm.State is ItemState.Ready or ItemState.Mismatch;
        }
        UpdateSummary();
    }

    [RelayCommand]
    private void CheckAll()
    {
        foreach (var vm in ItemsView.Cast<ItemViewModel>())
        {
            vm.IsChecked = vm.CanConvert;
        }
        UpdateSummary();
    }

    [RelayCommand]
    private void CheckNone()
    {
        foreach (var vm in ItemsView.Cast<ItemViewModel>())
        {
            vm.IsChecked = false;
        }
        UpdateSummary();
    }

    [RelayCommand]
    private void OpenItem(ItemViewModel? vm)
    {
        vm ??= SelectedItem;
        if (vm != null)
        {
            _dialogs.OpenWithShell(vm.FullPath);
        }
    }

    [RelayCommand]
    private void ShowItemInExplorer(ItemViewModel? vm)
    {
        vm ??= SelectedItem;
        if (vm != null)
        {
            _dialogs.ShowInExplorer(vm.OutputPath != null && File.Exists(vm.OutputPath) ? vm.OutputPath : vm.FullPath);
        }
    }

    [RelayCommand]
    private void BrowseOutputFolder()
    {
        var picked = _dialogs.PickFolders(Loc.Get("Dialog_PickOutput"), OutputFolder ?? _settings.LastSourceFolder, multiselect: false);
        if (picked.Length > 0)
        {
            OutputFolder = picked[0];
            UseOutputFolder = true;
        }
    }

    [RelayCommand]
    private void InsertToken(string token) => NamePattern = (NamePattern ?? string.Empty) + token;

    [RelayCommand]
    private void ResetNamePattern() => NamePattern = OutputPlanner.DefaultPattern;
}
