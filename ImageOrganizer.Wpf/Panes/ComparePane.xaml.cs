using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ImageOrganizer.Core;
using ImageOrganizer.Wpf.Ui;
using Microsoft.Win32;

namespace ImageOrganizer.Wpf.Panes;

/// <summary>
/// The Compare pane: which files another folder has too, only one of the two has, or can't be told, and the buttons to
/// remove those that are in both from here. Nothing in the other folder is changed.
/// </summary>
public partial class ComparePane : UserControl
{
    /// <summary>Null until <see cref="Attach"/> is done: the controls raise events while they are being made and filled.</summary>
    private IWorkspace? _workspace;
    private FilesFilterChoice? _filter;
    private PanelHost? _panel;
    private FolderComparison? _found;

    /// <summary>Whether the last comparison was limited by the criteria on the Files pane.</summary>
    private bool _limited;
    private DataGridColumn? _otherColumn, _noteColumn;

    public ComparePane() => InitializeComponent();

    /// <summary>The window. Only code that runs after <see cref="Attach"/> may use it.</summary>
    private IWorkspace Workspace => _workspace ?? throw new InvalidOperationException("The pane isn't attached to a window.");
    private Settings Settings => Workspace.Settings;

    /// <summary>Connects the pane to its window and fills it from the settings.</summary>
    public void Attach(IWorkspace workspace)
    {
        var settings = workspace.Settings;
        RowsGrid.Columns.Add(_noteColumn = new DataGridTextColumn { Header = "Why not", Binding = new Binding(nameof(FileRow.Note)), Width = 260 });
        FileGrid.AddColumns(RowsGrid);
        // After the name and size: where the copy is matters more than the rest.
        RowsGrid.Columns.Insert(3, _otherColumn = new DataGridTextColumn { Header = "Copy in the other folder", Binding = new Binding(nameof(FileRow.Other)), Width = 380 });
        (settings.CompareContents ? ContentsMode : KeysMode).IsChecked = true;
        NameBox.IsChecked = settings.CompareKeys.HasFlag(CompareBy.Name);
        SizeBox.IsChecked = settings.CompareKeys.HasFlag(CompareBy.Size);
        DateBox.IsChecked = settings.CompareKeys.HasFlag(CompareBy.Date);
        OtherBox.Text = settings.CompareFolder ?? "";
        _workspace = workspace;
        _filter = new FilesFilterChoice(this, UseFilterBox, workspace, settings.CompareUseFilter, on => settings.CompareUseFilter = on,
            listed: () => _found is not null, Compare);
        _panel = new PanelHost(workspace, settings.ComparePanel, new PanelParts
        {
            Pane = this,
            Docked = DockedPanel,
            Splitter = Splitter,
            Column = PanelColumn,
            Toggle = PanelToggle,
            Listed = () => Listed,
            Current = () => (RowsGrid.SelectedItem as FileRow, RowsGrid.SelectedItems.Count),
            Select = SelectRow,
            OpenViewer = OpenViewer,
            OnlyWithPane = true,
        });
        ShowMode();
        ShowView();
    }

    /// <summary>Call when the main window is about to close, before saving the settings.</summary>
    public void PrepareToClose()
    {
        _panel?.PrepareToClose();
        Settings.CompareFolder = OtherText.Length > 0 ? OtherText : null;
        KeepMode();
    }

    /// <summary>Lists the scanned folders in both boxes; what was chosen stays.</summary>
    public void ShowRoots(IReadOnlyList<RootInfo> roots)
    {
        var chosen = (HereBox.SelectedItem as RootInfo)?.Id;
        HereBox.Items.Clear();
        HereBox.Items.Add(new RootInfo(0, "All folders", null, 0, 0));
        foreach (var root in roots)
            HereBox.Items.Add(root);
        HereBox.SelectedItem = HereBox.Items.Cast<RootInfo>().FirstOrDefault(r => r.Id == chosen) ?? HereBox.Items[0];

        var other = OtherBox.Text;
        OtherBox.Items.Clear();
        foreach (var root in roots)
            OtherBox.Items.Add(root.Path);
        OtherBox.Text = other;
    }

    /// <summary>Empties the lists, whose files are from another database.</summary>
    public void Clear()
    {
        _found = null;
        StatusText.Text = "";
        ShowView();
    }

    /// <summary>Takes files that are gone out of the lists.</summary>
    public void RemoveFiles(HashSet<long> ids)
    {
        if (_found is null)
            return;
        foreach (var list in new[] { _found.InBoth, _found.OnlyHere, _found.NotCompared, _found.OnlyThere })
            list.RemoveAll(f => ids.Contains(f.Id));
        ShowView();
        ShowSummary();
    }

    /// <summary>Shows the new paths of files that were moved or renamed.</summary>
    public void FollowMoves(IReadOnlyCollection<FileRow> moved)
    {
        if (_found is null)
            return;
        FileOps.FollowMoves(_found.InBoth.Concat(_found.OnlyHere).Concat(_found.NotCompared).Concat(_found.OnlyThere), moved);
        ShowView();
    }

    private string OtherText => OtherBox.Text.Trim().Trim('"');

    /// <summary>What is ticked, used when the contents aren't compared.</summary>
    private CompareBy Keys => (NameBox.IsChecked == true ? CompareBy.Name : 0) | (SizeBox.IsChecked == true ? CompareBy.Size : 0) |
                              (DateBox.IsChecked == true ? CompareBy.Date : 0);
    private CompareBy By => ContentsMode.IsChecked == true ? CompareBy.Contents : Keys;

    private void OnModeChanged(object sender, RoutedEventArgs e)
    {
        if (_workspace is not null)
            ShowMode();
    }

    private void ShowMode() => NameBox.IsEnabled = SizeBox.IsEnabled = DateBox.IsEnabled = KeysMode.IsChecked == true;

    private void KeepMode()
    {
        Settings.CompareContents = ContentsMode.IsChecked == true;
        Settings.CompareKeys = Keys;
    }

    /// <summary>"name, size and file date", for what the files were compared by.</summary>
    private static string Describe(CompareBy by)
    {
        var parts = new List<string>();
        if (by.HasFlag(CompareBy.Name)) parts.Add("name");
        if (by.HasFlag(CompareBy.Size)) parts.Add("size");
        if (by.HasFlag(CompareBy.Date)) parts.Add("file date");
        return parts.Count < 2 ? string.Concat(parts) : $"{string.Join(", ", parts.SkipLast(1))} and {parts[^1]}";
    }

    private List<FileRow> Listed => _found is null ? []
        : HereView.IsChecked == true ? _found.OnlyHere
        : ThereView.IsChecked == true ? _found.OnlyThere
        : UnknownView.IsChecked == true ? _found.NotCompared
        : _found.InBoth;

    private void OnViewChanged(object sender, RoutedEventArgs e)
    {
        if (_workspace is not null)
            ShowView();
    }

    /// <summary>Shows the list that is chosen, how many files each has, and only the buttons that fit it.</summary>
    private void ShowView()
    {
        static string Count(List<FileRow>? files) => files is null ? "" : $" ({files.Count:N0})";
        BothView.Content = "In both" + Count(_found?.InBoth);
        HereView.Content = "Only here" + Count(_found?.OnlyHere);
        ThereView.Content = "Only in the other folder" + Count(_found?.OnlyThere);
        UnknownView.Content = "Not compared" + Count(_found?.NotCompared);

        var there = ThereView.IsChecked == true;
        CopyButton.IsEnabled = MoveButton.IsEnabled = DeleteButton.IsEnabled = !there;
        ShowCopyButton.IsEnabled = BothView.IsChecked == true;
        _otherColumn!.Visibility = BothView.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        _noteColumn!.Visibility = UnknownView.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        // A list of its own for the grid, which doesn't notice when files are taken out of the one it has.
        RowsGrid.ItemsSource = _found is null ? null : Listed.ToList();
        _panel?.ShowFiles(fit: true);
        PreviewSelected();
    }

    // ---------------------------------------------------------------- comparing

    private void OnCompare(object sender, RoutedEventArgs e) => _ = Compare();

    private async Task Compare()
    {
        var folder = OtherText;
        if (folder.Length == 0)
        {
            StatusText.Text = "Choose the other folder first.";
            return;
        }
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
        {
            StatusText.Text = "The other folder isn't there. Is its drive connected?";
            return;
        }
        var by = By;
        if (by == CompareBy.None)
        {
            StatusText.Text = "Tick at least one thing the files must share.";
            return;
        }
        var filter = _filter!.Use();
        _limited = !filter.IsEmpty;
        if (HereBox.SelectedItem is RootInfo { Id: > 0 } root)
            filter = filter with { RootId = root.Id };
        var database = Workspace.Database;
        var cloud = Workspace.ReadCloudFiles;
        var parallelism = Workspace.Parallelism > 0 ? Workspace.Parallelism : 4;
        var progress = new Progress<OperationProgress>(p =>
        {
            if (!Workspace.IsBusy)
                return; // one that was still on its way
            if (p.Total == 0)
                Workspace.ShowProgress(null, "Listing the other folder...", p.Current);
            else
                Workspace.ShowProgress(100.0 * p.Done / p.Total, $"Reading {p.Done:N0} of {p.Total:N0} files of the same size...", p.Current);
        });
        FolderComparison? found = null;
        if (!await Workspace.RunBusy("Comparing...", async token => found = await Task.Run(() =>
                FolderCompare.Compare(database, folder, by, filter, cloud, parallelism, progress, token), token)))
            return;
        Settings.CompareFolder = folder;
        KeepMode();
        _found = found!;
        Workspace.Status("");
        BothView.IsChecked = true;
        ShowView();
        ShowSummary();
    }

    private void ShowSummary()
    {
        var found = _found!;
        var here = found.InBoth.Count + found.OnlyHere.Count + found.NotCompared.Count;
        var text = here == 0
            ? "No files to compare here: the other folder has to be another one than the folder whose files are compared."
            : $"{found.InBoth.Count:N0} of {here:N0} files are also in the other folder" +
              (found.By == CompareBy.Contents ? "" : $", going by {Describe(found.By)}") + $" · {Format.Bytes(found.InBoth.Sum(f => f.Size))}";
        if (found.UnreadThere > 0)
            text += $" · {found.UnreadThere:N0} files there couldn't be read";
        if (found.UnreadFolders > 0)
            text += $" · {found.UnreadFolders:N0} folders there couldn't be opened";
        StatusText.Text = (_limited ? "Among the files matching the Files filters: " : "") + text;
        StatusText.ToolTip = StatusText.Text;
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Folder to compare with" };
        if (Directory.Exists(OtherText))
            dialog.InitialDirectory = OtherText;
        if (dialog.ShowDialog(Workspace.Window) == true)
            OtherBox.Text = dialog.FolderName;
    }

    private void OnOtherKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || OtherBox.IsDropDownOpen)
            return;
        e.Handled = true;
        _ = Compare();
    }

    private void OnPaneDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return; // text into the box
        e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : DragDropEffects.Copy;
        e.Handled = true;
    }

    /// <summary>The first thing dropped: a folder, or the folder a file is in.</summary>
    private void OnPaneDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths)
            return;
        e.Handled = true;
        OtherBox.Text = Directory.Exists(paths[0]) ? paths[0] : Path.GetDirectoryName(paths[0]) ?? "";
    }

    // ---------------------------------------------------------------- the files selected

    private List<FileRow> Selected => RowsGrid.SelectedItems.OfType<FileRow>().ToList();

    private void OnSelectAll(object sender, RoutedEventArgs e)
    {
        RowsGrid.SelectAll();
        RowsGrid.Focus(); // so the rows show as selected, and Ctrl-click can take some out again
    }

    private void OnDelete(object sender, RoutedEventArgs e) => _ = DeleteSelected();

    private async Task DeleteSelected()
    {
        if (_found is null || ThereView.IsChecked == true)
            return;
        var selected = Selected;
        if (selected.Count == 0)
        {
            StatusText.Text = "Select the files to delete first, for instance with \"Select all\".";
            return;
        }
        if (BothView.IsChecked != true)
        {
            if (!Workspace.Confirm("No copy of these files was found in the other folder. Delete them anyway?", MessageBoxImage.Warning))
                return;
        }
        else
        {
            List<FileRow> safe = [];
            if (!await Workspace.RunBusy("Checking that the copies are still there...", async token =>
                    safe = await Task.Run(() => FolderCompare.StillInBoth(selected), token)))
                return;
            Workspace.Status("");
            if (safe.Count < selected.Count)
            {
                var changed = $"{selected.Count - safe.Count:N0} of the files, or their copies in the other folder, are gone or changed since they were compared.";
                if (safe.Count == 0)
                {
                    StatusText.Text = changed + " Compare again.";
                    return;
                }
                if (!Workspace.Confirm($"{changed} They will be left alone.\n\nGo on with the other {safe.Count:N0}?"))
                    return;
            }
            if (_found.By != CompareBy.Contents &&
                !Workspace.Confirm($"The files were only compared by {Describe(_found.By)}, so a copy in the other folder may be different inside. " +
                                   "Compare by contents to be certain.\n\nDelete anyway?", MessageBoxImage.Warning))
                return;
            selected = safe;
        }
        await Workspace.DeleteFiles(selected);
    }

    private void OnCopy(object sender, RoutedEventArgs e) => Transfer(PlanMode.Copy);
    private void OnMove(object sender, RoutedEventArgs e) => Transfer(PlanMode.Move);

    private void Transfer(PlanMode mode)
    {
        if (Selected is { Count: > 0 } selected)
            _ = Workspace.TransferFiles(selected, mode);
        else
            StatusText.Text = "Select the files first, for instance with \"Select all\".";
    }

    private void OnShowInExplorer(object sender, RoutedEventArgs e)
    {
        if (RowsGrid.SelectedItem is FileRow row)
            Shell.ShowInExplorer(row.Path);
    }

    private void OnShowCopy(object sender, RoutedEventArgs e)
    {
        if (RowsGrid.SelectedItem is FileRow { Other: { } other })
            Shell.ShowInExplorer(other);
    }

    private void OnExportCsv(object sender, RoutedEventArgs e) =>
        Workspace.ExportCsv(Selected is { Count: > 0 } selected ? selected : Listed, "Compare");

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RowsGrid.SelectedItem is FileRow row)
            Shell.Open(row.Path);
    }

    /// <summary>On the preview event, since the grid takes some keys for itself on KeyDown.</summary>
    private void OnRowKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Delete:
                e.Handled = true;
                _ = DeleteSelected();
                break;
            case Key.F11:
                e.Handled = true;
                OpenViewer();
                break;
            case Key.Enter when RowsGrid.SelectedItem is FileRow row:
                e.Handled = true;
                Shell.Open(row.Path);
                break;
        }
    }

    // ---------------------------------------------------------------- the preview and map

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => PreviewSelected();

    private void PreviewSelected() => _panel?.Preview(RowsGrid.SelectedItem as FileRow, RowsGrid.SelectedItems.Count);

    private void SelectRow(FileRow row)
    {
        RowsGrid.SelectedItem = row;
        RowsGrid.ScrollIntoView(row);
    }

    /// <summary>Opens the photos listed full screen, or just the selected ones when there are several.</summary>
    private void OpenViewer()
    {
        var selected = Selected;
        var several = selected.Count > 1;
        var chosen = selected.ToHashSet();
        var photos = RowsGrid.Items.OfType<FileRow>().Where(r => r.Kind == FileKinds.Image && (!several || chosen.Contains(r))).ToList();
        PanelHost.OpenViewer(Workspace, photos, several ? null : selected.FirstOrDefault(),
            several ? row => _panel?.Preview(row, chosen.Count) : SelectRow);
    }
}
