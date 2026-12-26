using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using RatioMaster.Services;
using RatioMaster.ViewModels;

namespace RatioMaster.Views;

public partial class MainWindow : Window
{
    private const double TitleBarHeight = 32;
    private bool placementReady;
    private bool placementQueued;
    private WindowState visibleState = WindowState.Normal;
    private WindowPlacement normalPlacement = new();

    public MainWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
        Opened += (_, _) => RestorePlacement();
        PositionChanged += (_, _) => QueuePlacement();
        SizeChanged += (_, _) => QueuePlacement();
        PropertyChanged += (_, e) =>
        {
            if (e.Property != WindowStateProperty) return;
            if (WindowState != WindowState.Minimized) visibleState = WindowState;
            QueuePlacement();
        };
    }

    /// <summary>Back to the state the window was minimized from: a maximized window comes back maximized.</summary>
    internal void RestoreFromMinimized()
    {
        if (WindowState == WindowState.Minimized) WindowState = visibleState;
    }

    /// <summary>
    /// Maximizing reports the new size and position before the new state. Waiting for all of them keeps the
    /// maximized size from being saved as the normal one.
    /// </summary>
    private void QueuePlacement()
    {
        if (placementQueued || !placementReady) return;
        placementQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            placementQueued = false;
            RememberPlacement();
        }, DispatcherPriority.Background);
    }

    private void RestorePlacement()
    {
        if (DataContext is MainWindowViewModel { WindowPlacement: { } saved })
        {
            if (double.IsFinite(saved.Width) && double.IsFinite(saved.Height))
            {
                Width = Math.Clamp(saved.Width, MinWidth, 10000);
                Height = Math.Clamp(saved.Height + (saved.LayoutVersion < 1 ? 8 : 0), MinHeight, 10000);
            }
            PixelPoint titlePoint = new(saved.X + 60, saved.Y + 16);
            if (Screens.All.Any(screen => screen.WorkingArea.Contains(titlePoint))) Position = new PixelPoint(saved.X, saved.Y);
        }
        FitScreen();
        if (DataContext is MainWindowViewModel { WindowPlacement.Maximized: true }) WindowState = WindowState.Maximized;
        placementReady = true;
        RememberPlacement();
    }

    /// <summary>On a small or strongly scaled screen the window, its title bar included, stays inside the work area.</summary>
    private void FitScreen()
    {
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is { } screen && screen.Scaling > 0)
        {
            PixelRect area = screen.WorkingArea;
            double width = area.Width / screen.Scaling, height = area.Height / screen.Scaling - TitleBarHeight;
            if (Width > width || Height > height)
            {
                Width = Math.Max(MinWidth, Math.Min(Width, width));
                Height = Math.Max(MinHeight, Math.Min(Height, height));
                int x = area.X + (int)Math.Max(0, (area.Width - Width * screen.Scaling) / 2);
                int y = area.Y + (int)Math.Max(0, (area.Height - (Height + TitleBarHeight) * screen.Scaling) / 2);
                Position = new PixelPoint(x, y);
            }
        }
        normalPlacement = new() { X = Position.X, Y = Position.Y, Width = Width, Height = Height };
    }

    private void RememberPlacement()
    {
        if (!placementReady || DataContext is not MainWindowViewModel vm || WindowState == WindowState.Minimized) return;
        if (WindowState == WindowState.Normal && Bounds.Width > 0 && Bounds.Height > 0)
            normalPlacement = new() { X = Position.X, Y = Position.Y, Width = Bounds.Width, Height = Bounds.Height };
        vm.WindowPlacement = new()
        {
            LayoutVersion = 1,
            X = normalPlacement.X, Y = normalPlacement.Y, Width = normalPlacement.Width,
            Height = normalPlacement.Height, Maximized = WindowState == WindowState.Maximized,
        };
        vm.RequestSave();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (Application.Current is not App app || app.DesktopShutdownAllowed)
        {
            return;
        }

        e.Cancel = true;
        RememberPlacement();
        _ = e.CloseReason == WindowCloseReason.WindowClosing
            ? app.RequestDesktopCloseAsync()
            : app.ShutdownDesktopAsync();
    }
}
