using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using RatioMaster.Localization;
using RatioMaster.Services;
using RatioMaster.ViewModels;

namespace RatioMaster.Views;

/// <summary>
/// The whole app UI (tab strip + active tab + status bar). Hosted inside <see cref="MainWindow"/> on
/// desktop and set as the single MainView on Android — so both platforms share one view + one code path.
/// </summary>
public partial class MainView : UserControl
{
    // Android magnifies everything ×1.25 so the desktop-sized UI is comfortable on a phone. Applied as a
    // RenderTransform (NOT LayoutTransform) with a top-left origin, then ScaledContent is given an explicit
    // PRE-scale Width/Height (the safe-area box ÷ scale) so the scaled result lands exactly inside the safe
    // area — no clipping, no overflow. Desktop leaves ScaledContent untouched (plain stretch, no scale).
    private const double MobileScale = 1.25;

    private const int MaximumNotifications = 3;
    private WindowNotificationManager? notifications;
    private TopLevel? host;
    private readonly Queue<(string Title, string Message, bool Error)> waitingNotifications = new();
    private TaskCompletionSource<CloseDecision?>? closeDialog;
    private IInputElement? focusBeforeCloseDialog;
    private IInputElement? focusBeforeInfoOverlay;
    private bool infoOverlayActive;
    private MainWindowViewModel? observedMain;

    internal readonly record struct CloseDecision(CloseBehavior Behavior, bool Remember);

    public MainView()
    {
        InitializeComponent();

        TabScroll.ScrollChanged += (_, _) => UpdateTabArrows();
        TabScroll.SizeChanged += (_, _) => UpdateTabArrows();
        SizeChanged += (_, _) =>
        {
            UpdateStatusBarDensity();
            Relayout(); // re-fit the scaled content on any size change (rotation, split-screen); no-op on desktop
        };

        // Android only: pin ScaledContent top-left and magnify it. Both the transform and the MobileInsets
        // subscription are Android-exclusive, so desktop keeps a plain stretched grid with zero overhead.
        if (OperatingSystem.IsAndroid())
        {
            ScaledContent.HorizontalAlignment = HorizontalAlignment.Left;
            ScaledContent.VerticalAlignment = VerticalAlignment.Top;
            ScaledContent.RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative);
            ScaledContent.RenderTransform = new ScaleTransform { ScaleX = MobileScale, ScaleY = MobileScale };
            MobileInsets.Changed += Relayout;
        }

        // Kept across transient detach/reattach (unsubscribing on Unloaded would silently end notifications);
        // released by Detach when a language change replaces this view with a new one.
        NotificationHub.Requested += OnNotification;
        FlowDirection = Language.Current.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Loaded += OnLoaded;
        DataContextChanged += (_, _) =>
        {
            if (observedMain is not null) observedMain.PropertyChanged -= OnMainPropertyChanged;
            observedMain = DataContext as MainWindowViewModel;
            if (observedMain is not null) observedMain.PropertyChanged += OnMainPropertyChanged;
        };
        DetachedFromVisualTree += (_, _) => CancelCloseDialog();
    }

    internal Task<CloseDecision?> ShowCloseDialogAsync(bool canMinimizeToTray)
    {
        if (OperatingSystem.IsAndroid() || DataContext is not MainWindowViewModel { IsShuttingDown: false })
        {
            return Task.FromResult<CloseDecision?>(null);
        }

        if (closeDialog is not null)
        {
            return closeDialog.Task;
        }

        closeDialog = new(TaskCreationOptions.RunContinuationsAsynchronously);
        focusBeforeCloseDialog = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        RememberCloseSetting.IsChecked = false;
        BackgroundCloseButton.IsVisible = canMinimizeToTray;
        TrayUnavailableText.IsVisible = !canMinimizeToTray;
        MainContent.IsEnabled = false;
        CloseOverlay.IsVisible = true;
        CancelCloseButton.Focus();
        return closeDialog.Task;
    }

    /// <summary>Releases everything that would keep this view alive once a language change replaced it.</summary>
    internal void Detach()
    {
        NotificationHub.Requested -= OnNotification;
        MobileInsets.Changed -= Relayout;
        CancelCloseDialog();
        AttachTo(null);
        DataContext = null; // also leaves the window model's PropertyChanged
    }

    /// <summary>
    /// The shortcuts and the messages belong to the window: a key pressed while no control has the focus only reaches
    /// the window itself. Android shows the same view in a new window each time its activity is created again.
    /// </summary>
    private void AttachTo(TopLevel? top)
    {
        if (ReferenceEquals(top, host)) return;
        if (host is not null)
        {
            host.RemoveHandler(KeyDownEvent, OnShortcut);
            host.PropertyChanged -= OnHostPropertyChanged;
            if (notifications?.Parent is Panel layer) layer.Children.Remove(notifications);
            notifications = null;
        }
        host = top;
        if (host is null) return;
        host.AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        host.PropertyChanged += OnHostPropertyChanged;
        notifications = new WindowNotificationManager(host) { Position = NotificationPosition.BottomRight, MaxItems = MaximumNotifications };
        ShowWaitingNotifications();
    }

    internal bool TryDismissDialog()
    {
        if (closeDialog is not null)
        {
            CancelCloseDialog();
            return true;
        }
        if (DataContext is not MainWindowViewModel window) return false;
        IRelayCommand? dismiss = window switch
        {
            { HasPendingBatch: true } => window.CancelBatchCommand,
            { ChangelogOpen: true } => window.CloseChangelogCommand,
            { AboutOpen: true } => window.CloseAboutCommand,
            { SelectedTab: { ManualUpdatePending: true } tab } => tab.CancelManualUpdateCommand,
            _ => null,
        };
        if (dismiss is null) return TabView?.DismissSizeTip() == true;
        dismiss.Execute(null);
        return true;
    }

    /// <summary>The view of the selected tab: one view shows them all in turn.</summary>
    private RatioTabView? TabView => this.GetVisualDescendants().OfType<RatioTabView>().FirstOrDefault();

    internal void CancelCloseDialog() => CompleteCloseDialog(null);

    private async void OnOpenRelease(object? sender, RoutedEventArgs e) =>
        await OpenLinkAsync((DataContext as MainWindowViewModel)?.ReleaseUri);
    private async void OnOpenProject(object? sender, RoutedEventArgs e) =>
        await OpenLinkAsync(new Uri("https://github.com/Freenitial/RatioMaster.NET_2.0"));
    private async void OnReportBug(object? sender, RoutedEventArgs e) =>
        await OpenLinkAsync(new Uri("https://github.com/Freenitial/RatioMaster.NET_2.0/issues/new"));

    private async Task OpenLinkAsync(Uri? uri)
    {
        if (uri is null) return;
        try
        {
            if (TopLevel.GetTopLevel(this) is { } top) await top.Launcher.LaunchUriAsync(uri);
        }
        catch (Exception ex) { NotificationHub.Show(Strings.OpenLinkFailedTitle, ex.Message, error: true); }
    }

    private void CompleteCloseDialog(CloseBehavior? behavior)
    {
        if (closeDialog is not { } pending)
        {
            return;
        }

        CloseDecision? decision = behavior is { } choice
            ? new CloseDecision(choice, RememberCloseSetting.IsChecked == true)
            : null;
        closeDialog = null;
        CloseOverlay.IsVisible = false;
        RefreshInteractionState();
        focusBeforeCloseDialog?.Focus();
        focusBeforeCloseDialog = null;
        pending.TrySetResult(decision);
    }

    private void OnCancelClose(object? sender, RoutedEventArgs e) => CancelCloseDialog();

    private void OnBackgroundClose(object? sender, RoutedEventArgs e) => CompleteCloseDialog(CloseBehavior.Background);

    private void OnQuitClose(object? sender, RoutedEventArgs e) => CompleteCloseDialog(CloseBehavior.Quit);

    private void OnMainPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedTab))
        {
            ShowSelectedTab();
            return;
        }
        if (e.PropertyName == nameof(MainWindowViewModel.HasPendingBatch))
        {
            RefreshInteractionState();
            if (observedMain?.HasPendingBatch == true)
                Dispatcher.UIThread.Post(() => CancelBatchButton.Focus(), DispatcherPriority.Input);
            return;
        }
        if (e.PropertyName != nameof(MainWindowViewModel.HasInfoOverlay)) return;
        RefreshInteractionState();
        bool open = observedMain?.HasInfoOverlay == true;
        if (open && !infoOverlayActive) focusBeforeInfoOverlay = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        infoOverlayActive = open;
        if (open)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (closeDialog is not null || observedMain?.HasInfoOverlay != true) return;
                (observedMain.ChangelogOpen ? ChangelogBackButton : AboutCloseButton).Focus();
            }, DispatcherPriority.Input);
        }
        else
        {
            focusBeforeInfoOverlay?.Focus();
            focusBeforeInfoOverlay = null;
        }
    }

    private void RefreshInteractionState() => MainContent.IsEnabled =
        closeDialog is null && observedMain?.HasInfoOverlay != true && observedMain?.HasPendingBatch != true;

    private async void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && TryDismissDialog())
        {
            e.Handled = true;
            return;
        }
        if (DataContext is not MainWindowViewModel { IsShuttingDown: false, HasInfoOverlay: false, HasPendingBatch: false } window
            || closeDialog is not null || window.SelectedTab is not { ManualUpdatePending: false } tab) return;

        // On macOS shortcuts use Command; Control keeps working there for those used to it.
        KeyModifiers modifiers = OperatingSystem.IsMacOS() && e.KeyModifiers.HasFlag(KeyModifiers.Meta)
            ? e.KeyModifiers ^ (KeyModifiers.Meta | KeyModifiers.Control) : e.KeyModifiers;
        if (Shortcut(window, tab, modifiers, e.Key) is not { } action) return;
        e.Handled = true;
        try { await action(); }
        catch (Exception error) { NotificationHub.Show(Strings.ActionFailedTitle, error.Message, error: true); }
    }

    /// <summary>What a key does now, or null: a shortcut that cannot act leaves its key to the focused control.</summary>
    private Func<Task>? Shortcut(MainWindowViewModel window, RatioTabViewModel tab, KeyModifiers modifiers, Key key)
    {
        const KeyModifiers Control = KeyModifiers.Control, ControlShift = KeyModifiers.Control | KeyModifiers.Shift;
        return (modifiers, key) switch
        {
            (KeyModifiers.None, Key.F5) when tab.ManualUpdateCommand.CanExecute(null) => () => Execute(tab.ManualUpdateCommand),
            (Control, Key.O) when tab.InputsEnabled && TabView is { } view => view.BrowseAsync,
            (ControlShift, Key.O) when TabView is { } view => view.AddFolderAsync,
            (Control, Key.T) => () => Execute(window.AddTabCommand),
            (Control, Key.W) => () => window.CloseTabCommand.ExecuteAsync(tab),
            (Control, Key.Tab) => () => Select(1),
            (ControlShift, Key.Tab) => () => Select(-1),
            (Control, Key.Enter) when tab.StartCommand.CanExecute(null) => () => tab.StartCommand.ExecuteAsync(null),
            (Control, Key.OemPeriod) when tab.StopCommand.CanExecute(null) => () => tab.StopCommand.ExecuteAsync(null),
            (ControlShift, Key.C) when TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard => () => clipboard.SetTextAsync(tab.HashHex),
            _ => null,
        };

        Task Select(int step)
        {
            window.SelectNeighbour(step);
            return Task.CompletedTask;
        }

        static Task Execute(IRelayCommand command)
        {
            command.Execute(null);
            return Task.CompletedTask;
        }
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is { } top) AttachTo(top);

        if (DataContext is MainWindowViewModel { StartupWarningShown: false, StartupWarning: { Length: > 0 } warning } model)
        {
            model.StartupWarningShown = true;
            NotificationHub.Show(Strings.SavedSettingsTitle, warning);
        }

        // A view rebuilt for another language opens over the same state: an open panel stays modal and focused.
        RefreshInteractionState();
        infoOverlayActive = observedMain?.HasInfoOverlay == true;
        Control? focus = observedMain switch
        {
            { HasPendingBatch: true } => CancelBatchButton,
            { ChangelogOpen: true } => ChangelogBackButton,
            { AboutOpen: true } => LanguageBox,
            _ => null,
        };
        if (focus is not null) Dispatcher.UIThread.Post(() => focus.Focus(), DispatcherPriority.Input);
        UpdateTabArrows();
        ShowSelectedTab();
        UpdateStatusBarDensity();
        Relayout(); // RenderScaling is available while the TopLevel is attached.
    }

    /// <summary>
    /// Fit the scaled Android UI inside the safe area supplied by <see cref="MobileInsets"/>.
    /// TopLevel.AutoSafeAreaPadding is disabled so only this layout applies the insets.
    /// Desktop content uses the unscaled layout.
    /// </summary>
    private void Relayout()
    {
        if (!OperatingSystem.IsAndroid()) return;

        double scaling = TopLevel.GetTopLevel(this)?.RenderScaling is > 0 and var value ? value : 1;
        Thickness bars = MobileInsets.Bars, gestures = Bounds.Width > Bounds.Height ? MobileInsets.Gestures : default;
        double left = Math.Max(bars.Left, gestures.Left) / scaling, right = Math.Max(bars.Right, gestures.Right) / scaling;
        double top = bars.Top / scaling, bottom = Math.Max(bars.Bottom, MobileInsets.MandatoryGestures.Bottom) / scaling;

        // The content grows from its top left corner, so its size before scaling is the safe area divided by the scale.
        ScaledContent.Margin = new Thickness(left, top, 0, 0);
        double width = (Bounds.Width - left - right) / MobileScale, height = (Bounds.Height - top - bottom) / MobileScale;
        ScaledContent.Width = width > 0 ? width : double.NaN;
        ScaledContent.Height = height > 0 ? height : double.NaN;
    }

    // ── Tab overflow: arrows + wheel/swipe, no scrollbar ──
    private double MaximumTabOffset => Math.Max(0, TabScroll.Extent.Width - TabScroll.Viewport.Width);

    private void UpdateTabArrows()
    {
        TabLeftBtn.IsVisible = MaximumTabOffset > 1 && TabScroll.Offset.X > 1;
        TabRightBtn.IsVisible = MaximumTabOffset > 1 && TabScroll.Offset.X < MaximumTabOffset - 1;
    }

    /// <summary>
    /// The selected tab can be one just added, or lie outside the visible part of a full strip. An arrow that appears
    /// takes some of the width: the second pass allows for it.
    /// </summary>
    private void ShowSelectedTab() => Dispatcher.UIThread.Post(() =>
    {
        for (int pass = 0; pass < 2 && observedMain?.SelectedTab is { } tab; pass++)
        {
            TabStrip.ContainerFromItem(tab)?.BringIntoView();
            UpdateTabArrows();
            UpdateLayout();
        }
    }, DispatcherPriority.Background);

    private void ScrollTabs(double delta)
    {
        TabScroll.Offset = TabScroll.Offset.WithX(Math.Clamp(TabScroll.Offset.X + delta, 0, MaximumTabOffset));
        UpdateTabArrows();
    }

    private void OnTabScrollLeft(object? sender, RoutedEventArgs e) => ScrollTabs(-150);

    private void OnTabScrollRight(object? sender, RoutedEventArgs e) => ScrollTabs(150);

    private void OnTabWheel(object? sender, PointerWheelEventArgs e)
    {
        // Translate vertical wheel / trackpad swipe into horizontal tab scrolling.
        double delta = (e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X) * -80;
        if (delta == 0) return;
        ScrollTabs(delta);
        e.Handled = true;
    }

    // ── Status bar: shrink the gaps (and the status-text width) progressively as the view narrows ──
    private void UpdateStatusBarDensity()
    {
        if (Bounds.Width <= 0) return;

        // From 0 at 540 pixels and below (tightest) to 1 at 980 and above (roomy).
        double room = Math.Clamp((Bounds.Width - 540) / (980 - 540), 0, 1);
        StatsPanel.ItemSpacing = Math.Round(double.Lerp(6, 24, room));

        // On a narrow window the counters need the whole bar, and the tabs the whole strip: texts step aside.
        StatusTextBlock.IsVisible = LocalIpLabel.IsVisible = Bounds.Width >= 500;
        StatusTextBlock.MaxWidth = Math.Round(double.Lerp(70, 320, room));
    }

    private void OnNotification(string title, string message, bool error) => Dispatcher.UIThread.Post(() =>
    {
        // Shown in a hidden or minimized window, a message would expire before anybody sees it: it waits instead.
        if (notifications is null || !WindowVisible)
        {
            if (waitingNotifications.Count == MaximumNotifications) waitingNotifications.Dequeue();
            waitingNotifications.Enqueue((title, message, error));
        }
        else ShowNotification(title, message, error);
    });

    private void ShowNotification(string title, string message, bool error) => notifications?.Show(
        new Notification(title, message, error ? NotificationType.Error : NotificationType.Information,
            TimeSpan.FromSeconds(error ? 12 : 5)));

    private bool WindowVisible => TopLevel.GetTopLevel(this) is not Window window
        || (window.IsVisible && window.WindowState != WindowState.Minimized);

    private void OnHostPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == IsVisibleProperty) ShowWaitingNotifications();
    }

    private void ShowWaitingNotifications()
    {
        if (notifications is null || !WindowVisible) return;
        while (waitingNotifications.TryDequeue(out var waiting)) ShowNotification(waiting.Title, waiting.Message, waiting.Error);
    }
}
