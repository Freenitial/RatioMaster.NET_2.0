using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RatioMaster.BitTorrent;
using RatioMaster.Localization;
using RatioMaster.Services;
using RatioMaster.ViewModels;

namespace RatioMaster.Views;

public partial class RatioTabView : UserControl
{
    // Below this width the two columns stack into one that scrolls: narrow desktop windows and phones.
    private const double NarrowThreshold = 640;

    // Below these widths a card has no room for its widest rows in some languages: first those of two lists or of the
    // proxy, then any two fields, then a field and its option.
    private const double CompactCard = 470, TightCard = 380, SlimCard = 320;

    private RatioTabViewModel? observedVm;
    private bool scrollPending;
    private bool sizeTipWasOpen;
    private bool isNarrow; // the XAML describes the wide layout
    private (bool Compact, bool Tight, bool Slim) density; // and its roomy cards

    public RatioTabView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        DragDrop.SetAllowDrop(this, true);
        LogBox.TextChanged += (_, _) => ScrollLogToEnd();
        foreach (Control control in new Control[] { SizeLabel, SizeBox })
            control.AddHandler(PointerPressedEvent, (_, _) => sizeTipWasOpen = ToolTip.GetIsOpen(control), RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) => Observe(Vm);
        AttachedToVisualTree += (_, _) => Observe(Vm);
        DetachedFromVisualTree += (_, _) =>
        {
            observedVm?.CancelManualUpdateCommand.Execute(null);
            Observe(null);
        };
    }

    private RatioTabViewModel? Vm => DataContext as RatioTabViewModel;

    private MainWindowViewModel? Window => this.FindAncestorOfType<MainView>()?.DataContext as MainWindowViewModel;

    private void Observe(RatioTabViewModel? tab)
    {
        if (observedVm is not null) observedVm.PropertyChanged -= OnViewModelChanged;
        observedVm = tab;
        if (observedVm is null) return;
        observedVm.PropertyChanged += OnViewModelChanged;
        UpdateSizeHint();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(RatioTabViewModel.TorrentSize) or nameof(RatioTabViewModel.SmallTorrentWarning):
                UpdateSizeHint();
                break;
            case nameof(RatioTabViewModel.ManualUpdatePending) when Vm?.ManualUpdatePending == true:
                CancelUpdateButton.Focus();
                break;
            case nameof(RatioTabViewModel.FollowLog):
                ScrollLogToEnd();
                break;
        }
    }

    // ── Size ──

    internal bool DismissSizeTip()
    {
        bool dismissed = false;
        foreach (Control control in new Control[] { SizeLabel, SizeBox })
        {
            dismissed |= ToolTip.GetIsOpen(control);
            ToolTip.SetIsOpen(control, false);
        }
        return dismissed;
    }

    /// <summary>A touch opens the tip or closes it. A slow one opens it by itself before the finger is lifted: only its state before the touch counts.</summary>
    private void OnSizeTipTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control control) ToolTip.SetIsOpen(control, !sizeTipWasOpen);
    }

    private void OnSizeBoxSizeChanged(object? sender, SizeChangedEventArgs e) => UpdateSizeHint();

    /// <summary>The hint stands inside the size box, when both texts fit.</summary>
    private void UpdateSizeHint()
    {
        const double Gap = 22;
        static double Width(string? text, FontFamily family, double fontSize) => new FormattedText(text ?? string.Empty,
            CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(family), fontSize, Brushes.White).Width;
        double needed = Width(Vm?.TorrentSize, SizeBox.FontFamily, SizeBox.FontSize) + Width(SizeHint.Text, SizeHint.FontFamily, SizeHint.FontSize)
            + SizeBox.Padding.Left + SizeBox.Padding.Right + SizeBox.BorderThickness.Left + SizeBox.BorderThickness.Right + Gap;
        SizeHint.IsVisible = Vm?.SmallTorrentWarning == true && SizeBox.Bounds.Width >= needed;
    }

    // ── Terminal ──

    /// <summary>Several lines arriving together scroll once, after the layout has measured them.</summary>
    private void ScrollLogToEnd()
    {
        if (scrollPending || Vm?.FollowLog == false) return;
        scrollPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            scrollPending = false;
            if (Vm?.FollowLog == false || LogBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } viewport) return;

            // The horizontal position stays: long lines do not wrap.
            viewport.Offset = viewport.Offset.WithY(Math.Max(0, viewport.Extent.Height - viewport.Viewport.Height));
        }, DispatcherPriority.Background);
    }

    // ── Layout ──

    // The user reached the stop rule or its value: the pulse hint moves on to Start.
    private void OnStopInteraction(object? sender, RoutedEventArgs e) => Vm?.NotifyStopInteraction();

    private void OnRootSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        ApplyResponsive(e.NewSize.Width);

        // In one column the window decides the height of the terminal, whatever the log contains.
        if (isNarrow) LogBorder.Height = Math.Clamp(e.NewSize.Height * 0.25 - 40, 118, 272);
    }

    private void ApplyResponsive(double width)
    {
        bool narrow = width is > 0 and < NarrowThreshold;
        double card = narrow ? width : width / 2;
        if (width > 0) ApplyDensity(compact: card < CompactCard, tight: card < TightCard, slim: card < SlimCard);
        if (isNarrow == narrow) return;
        isNarrow = narrow;
        VerticalAlignment stretch = narrow ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        RightPanel.VerticalAlignment = ActivityCard.VerticalAlignment = stretch;
        RightPanel.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto,Auto" : "Auto,Auto,*,Auto");
        ActivityGrid.RowDefinitions = new RowDefinitions(narrow ? "Auto,70,Auto,27" : "Auto,70,*,27");
        if (narrow)
        {
            WideRoot.Children.Clear();
            RightPanel.Children.Remove(ActionBar);
            NarrowStack.Children.AddRange([LeftPanel, RightPanel, ActionBar]);
        }
        else
        {
            NarrowStack.Children.Clear();
            RightPanel.Children.Add(ActionBar);
            WideRoot.Children.AddRange([LeftPanel, RightPanel]);
            LogBorder.Height = double.NaN;
        }
        ReflowActionBar(columns: narrow ? 2 : 4);
        WideScroll.IsVisible = !narrow;
        NarrowRoot.IsVisible = narrow;
    }

    /// <summary>
    /// In a compact card the version follows the client without a label, and the address of the proxy has its own row. In
    /// a tight one, such as those of a phone, every field of the client has its own row; in a slim one, the options too.
    /// </summary>
    private void ApplyDensity(bool compact, bool tight, bool slim)
    {
        if (density == (compact, tight, slim)) return;
        density = (compact, tight, slim);
        static void Place(Control control, int row, int column, int span = 1)
        {
            Grid.SetRow(control, row);
            Grid.SetColumn(control, column);
            Grid.SetColumnSpan(control, span);
        }

        FileGrid.RowDefinitions = new RowDefinitions(tight ? "Auto,Auto" : "Auto");
        Place(FilePath, 0, 0, tight ? 3 : 1);
        Place(BrowseButton, tight ? 1 : 0, tight ? 0 : 1);
        Place(FolderButton, tight ? 1 : 0, tight ? 1 : 2);

        SpeedGrid.RowDefinitions = new RowDefinitions(slim ? "Auto,Auto,Auto,Auto" : "Auto,Auto");
        Place(UploadRandom, slim ? 1 : 0, slim ? 1 : 2, slim ? 2 : 1);
        Place(DownloadLabel, slim ? 2 : 1, 0);
        Place(DownloadBox, slim ? 2 : 1, 1);
        Place(DownloadRandom, slim ? 3 : 1, slim ? 1 : 2, slim ? 2 : 1);

        OptionsGrid.ColumnDefinitions = new ColumnDefinitions(tight ? "Auto,*" : compact ? "Auto,3*,Auto,2*" : "Auto,*,Auto,*");
        if (compact && !tight) OptionsGrid.ColumnDefinitions[3].MinWidth = 82;
        OptionsGrid.RowDefinitions = new RowDefinitions(tight ? "Auto,Auto,Auto,Auto,Auto,Auto" : "Auto,Auto,Auto");
        VersionLabel.IsVisible = tight || !compact;
        Place(FinishedLabel, tight ? 1 : 0, tight ? 0 : 2);
        Place(FinishedBox, tight ? 1 : 0, tight ? 1 : 3);
        Place(ClientLabel, tight ? 2 : 1, 0);
        Place(ClientBox, tight ? 2 : 1, 1, compact && !tight ? 2 : 1);
        Place(VersionLabel, tight ? 3 : 1, tight ? 0 : 2);
        Place(VersionBox, tight ? 3 : 1, tight ? 1 : 3);
        Place(StopLabel, tight ? 4 : 2, 0);
        Place(StopBox, tight ? 4 : 2, 1, tight ? 1 : 2);
        Place(StopLimit, tight ? 5 : 2, tight ? 1 : 3);

        IdentityGrid.ColumnDefinitions = new ColumnDefinitions(tight ? "Auto,*" : "Auto,*,Auto,108");
        IdentityGrid.RowDefinitions = new RowDefinitions(tight ? "Auto,Auto,Auto,Auto" : "Auto,Auto");
        Place(PortLabel, tight ? 2 : 0, tight ? 0 : 2);
        Place(PortBox, tight ? 2 : 0, tight ? 1 : 3);
        Place(PeersLabel, tight ? 3 : 1, tight ? 0 : 2);
        Place(PeersBox, tight ? 3 : 1, tight ? 1 : 3);

        int address = compact ? 1 : 0, first = compact ? 0 : 2;
        ProxyGrid.ColumnDefinitions = new ColumnDefinitions(compact ? "Auto,*,Auto,64" : "Auto,118,Auto,*,Auto,64");
        ProxyGrid.RowDefinitions = new RowDefinitions(compact ? "Auto,Auto,Auto" : "Auto,Auto");
        Place(ProxyTypeBox, 0, 1, compact ? 3 : 1);
        Place(ProxyHostLabel, address, first);
        Place(ProxyHostBox, address, first + 1);
        Place(ProxyPortLabel, address, first + 2);
        Place(ProxyPortBox, address, first + 3);
        Place(ProxyLogin, address + 1, 0, compact ? 4 : 6);
    }

    /// <summary>The four action buttons stand on one row, or on two rows of two.</summary>
    private void ReflowActionBar(int columns)
    {
        ActionBar.ColumnDefinitions = new ColumnDefinitions(columns == 2 ? "*,*" : "*,*,*,*");
        ActionBar.RowDefinitions = new RowDefinitions(columns == 2 ? "44,44" : "44");
        for (int index = 0; index < ActionBar.Children.Count; index++)
        {
            Grid.SetRow(ActionBar.Children[index], index / columns);
            Grid.SetColumn(ActionBar.Children[index], index % columns);
        }
    }

    /// <summary>A label too long for its button gives way to its short form, in smaller letters if that is still too long.</summary>
    private void OnActionLabelSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is not TextBlock label || e.NewSize.Width <= 0) return;
        var (full, compact) = label.Name switch
        {
            "ManualUpdateLabel" => (Strings.ActionManualUpdate, Strings.ActionManualUpdateShort),
            "DefaultsLabel" => (Strings.ActionSetDefaults, Strings.ActionSetDefaultsShort),
            _ => (string.Empty, string.Empty),
        };
        if (full.Length == 0) return;

        label.ClearValue(TextBlock.FontSizeProperty);
        double Measure(string text) => Math.Ceiling(new FormattedText(text, CultureInfo.InvariantCulture, label.FlowDirection,
            new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch), label.FontSize, Brushes.White).Width);
        label.Text = Measure(full) <= e.NewSize.Width ? full : compact;
        double needed = Measure(label.Text);
        if (needed > e.NewSize.Width) label.FontSize *= e.NewSize.Width / needed;
    }

    // ── Torrents ──

    private async void OnBrowseClick(object? sender, RoutedEventArgs e) => await BrowseAsync();

    private async void OnAddFolderClick(object? sender, RoutedEventArgs e) => await AddFolderAsync();

    /// <summary>One picked file replaces the torrent of this tab; several open new tabs, the first in this one when it is empty.</summary>
    internal Task BrowseAsync() => PickAsync(async (storage, target, start) =>
    {
        IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.PickTorrentsTitle,
            AllowMultiple = true,
            SuggestedStartLocation = start,
            FileTypeFilter =
            [
                new FilePickerFileType(Strings.TorrentFiles) { Patterns = ["*.torrent"] },
                new FilePickerFileType(Strings.AllFiles) { Patterns = ["*"] },
            ],
        });
        if (files.Count == 1) await OpenSingleAsync(target, files[0]);
        else if (files.Count > 1) Window?.RequestAddTorrents(await ReadSourcesAsync(files), target);
    });

    /// <summary>Adds every .torrent of a folder, through the platform picker (Android storage included).</summary>
    internal Task AddFolderAsync() => PickAsync(async (storage, target, start) =>
    {
        IReadOnlyList<IStorageFolder> folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Strings.PickFolderTitle,
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        if (folders.Count == 0 || Window is not { } window) return;
        if (folders[0].TryGetLocalPath() is { Length: > 0 } local)
        {
            await window.AddPathsAsync([local], target);
            return;
        }
        List<IStorageFile> files = [];
        await foreach (IStorageItem item in folders[0].GetItemsAsync())
            if (item is IStorageFile file && file.Name.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)) files.Add(file);
        if (files.Count == 0) NotificationHub.Show(Strings.BatchTitle, Strings.FolderEmpty);
        else window.RequestAddTorrents(await ReadSourcesAsync(files.OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)), target);
    });

    /// <summary>Runs a picker for this tab, opened where its last torrent was. Cancelling one is not an error; anything else is shown.</summary>
    private async Task PickAsync(Func<IStorageProvider, RatioTabViewModel, IStorageFolder?, Task> pick)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage || Vm is not { } target) return;
        try
        {
            IStorageFolder? start = string.IsNullOrEmpty(target.LastDirectory) ? null : await storage.TryGetFolderFromPathAsync(target.LastDirectory);
            await pick(storage, target, start);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { NotificationHub.Show(Strings.ActionFailedTitle, error.Message, error: true); }
    }

    /// <summary>Picked files as sources; one that cannot be read becomes an empty source, counted as invalid in the summary.</summary>
    private static async Task<List<TorrentSource>> ReadSourcesAsync(IEnumerable<IStorageFile> files)
    {
        List<TorrentSource> sources = [];
        foreach (IStorageFile file in files)
        {
            if (file.TryGetLocalPath() is { Length: > 0 } path)
            {
                sources.Add(new TorrentSource(file.Name, path));
                continue;
            }
            byte[]? data;
            try { data = await ReadAsync(file); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { data = null; }
            sources.Add(new TorrentSource(file.Name, Data: data ?? []));
        }
        return sources;
    }

    private static async Task OpenSingleAsync(RatioTabViewModel target, IStorageFile file)
    {
        if (file.TryGetLocalPath() is { Length: > 0 } path)
        {
            target.SetTorrentPath(path);
            return;
        }

        // Android gives a document without a path. Reading it can fail: a cloud document that is not there, a grant taken back.
        byte[]? data;
        try { data = await ReadAsync(file); }
        catch (Exception)
        {
            target.ShowStatus(() => Strings.FileUnreadable);
            return;
        }
        if (data is null) target.ShowStatus(() => Strings.FileTooLarge);
        else target.SetTorrentContent(data, file.Name);
    }

    /// <summary>The content of a picked document, or null when it is too large to be a torrent: any file can be picked.</summary>
    private static async Task<byte[]?> ReadAsync(IStorageFile file)
    {
        using Stream stream = await file.OpenReadAsync();
        return await stream.ReadToEndAsync(TorrentBencodeReader.MaxMetainfoBytes);
    }

    // ── Log ──

    private async void OnCopyLogClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(vm.VisibleLogText); }
        catch (Exception ex) { NotificationHub.Show(Strings.CopyFailedTitle, ex.Message, error: true); }
    }

    private async void OnSaveLogClick(object? sender, RoutedEventArgs e) => await PickAsync(async (storage, tab, _) =>
    {
        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.SaveLogTitle,
            SuggestedFileName = "ratiomaster-log.txt",
            DefaultExtension = "txt",
            FileTypeChoices = [new FilePickerFileType(Strings.TextFile) { Patterns = ["*.txt"] }],
        });
        if (file is null) return;
        try
        {
            // Closed before success is announced: the last bytes are written then.
            using (Stream stream = await file.OpenWriteAsync())
            {
                if (stream.CanSeek) stream.SetLength(0);
                await using StreamWriter writer = new(stream);
                await writer.WriteAsync(tab.VisibleLogText);
            }
            string name = file.Name;
            tab.ShowStatus(() => Strings.LogSaved(name));
        }
        catch (Exception error)
        {
            string reason = error.Message;
            tab.ShowStatus(() => Strings.LogSaveFailed(reason));
        }
    });

    // ── Drag and drop ──

    private static string[] DroppedPaths(DragEventArgs e) =>
        e.DataTransfer?.TryGetFiles()?.Select(item => item.TryGetLocalPath()).OfType<string>().ToArray() ?? [];

    private static bool IsTorrentFile(string path) => path.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(path);

    /// <summary>The cursor tells what a drop would do. Raised at every move: the name is tested before the disk.</summary>
    private void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = Vm is not null && DroppedPaths(e).Any(path => IsTorrentFile(path) || Directory.Exists(path)) ? DragDropEffects.Copy : DragDropEffects.None;

    /// <summary>One torrent dropped on a stopped tab replaces its torrent; anything else opens new tabs.</summary>
    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (Vm is not { } target) return;
        string[] paths = DroppedPaths(e);
        if (paths is [var path] && target.InputsEnabled && IsTorrentFile(path)) target.SetTorrentPath(path);
        else _ = Window?.AddPathsAsync(paths, target);
    }
}

/// <summary>Measures the settings column first so the activity column receives a finite, matching height.</summary>
public sealed class WideColumnsPanel : Panel
{
    private const double ColumnSpacing = 10;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count != 2) return default;

        double columnWidth = Math.Max(0, (availableSize.Width - ColumnSpacing) / 2);
        Control left = Children[0];
        Control right = Children[1];
        left.Measure(new Size(columnWidth, double.PositiveInfinity));
        right.Measure(new Size(columnWidth, left.DesiredSize.Height));
        double desiredWidth = double.IsFinite(availableSize.Width)
            ? availableSize.Width
            : left.DesiredSize.Width + ColumnSpacing + right.DesiredSize.Width;
        return new Size(desiredWidth, left.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 2)
        {
            double columnWidth = Math.Max(0, (finalSize.Width - ColumnSpacing) / 2);
            Children[0].Arrange(new Rect(0, 0, columnWidth, finalSize.Height));
            Children[1].Arrange(new Rect(columnWidth + ColumnSpacing, 0, columnWidth, finalSize.Height));
        }

        return finalSize;
    }
}

/// <summary>Two groups of controls on one row, the second one at its end; on two rows when they do not fit side by side.</summary>
public sealed class OneOrTwoRowsPanel : Panel
{
    private const double Gap = 6;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count != 2) return default;
        Control first = Children[0], second = Children[1];
        second.Measure(Size.Infinity);
        first.Measure(Size.Infinity);
        double together = first.DesiredSize.Width + Gap + second.DesiredSize.Width;
        if (together <= availableSize.Width) return new Size(together, Math.Max(first.DesiredSize.Height, second.DesiredSize.Height));
        first.Measure(availableSize);
        second.Measure(availableSize);
        return new Size(Math.Max(first.DesiredSize.Width, second.DesiredSize.Width), first.DesiredSize.Height + second.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count != 2) return finalSize;
        Control first = Children[0], second = Children[1];
        if (first.DesiredSize.Width + Gap + second.DesiredSize.Width <= finalSize.Width)
        {
            first.Arrange(new Rect(0, 0, first.DesiredSize.Width, finalSize.Height));
            second.Arrange(new Rect(finalSize.Width - second.DesiredSize.Width, 0, second.DesiredSize.Width, finalSize.Height));
        }
        else
        {
            first.Arrange(new Rect(0, 0, finalSize.Width, first.DesiredSize.Height));
            second.Arrange(new Rect(0, first.DesiredSize.Height, finalSize.Width, second.DesiredSize.Height));
        }
        return finalSize;
    }
}
