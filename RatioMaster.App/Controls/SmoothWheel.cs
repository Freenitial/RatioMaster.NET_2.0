namespace RatioMaster.Controls;

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

/// <summary>
/// The mouse wheel scrolls smoothly, as in a browser: each notch adds to a distance that an animation covers, easing out
/// at the same pace whatever the frame rate. A closed list no longer takes another value when the wheel turns over it.
/// Touch screens do not send wheel events: they keep the scrolling of Avalonia.
/// </summary>
internal static partial class SmoothWheel
{
    /// <summary>The distance left shrinks by a factor of e in this time: a notch is 95 % done after three of them.</summary>
    private const double EaseMilliseconds = 35;
    private const double FrameMilliseconds = 1000.0 / 60;

    /// <summary>Windows says how many lines a notch is worth; three is its own default.</summary>
    private const double LineHeight = 30;
    private const uint DefaultLines = 3;

    /// <summary>What Avalonia moves for a whole unit. A macOS touchpad counts on it to follow the fingers exactly.</summary>
    private const double TouchpadUnit = 50;

    private static Glide? current;

    internal static bool IsMoving => current is not null;

    /// <summary>The time the animation follows; tests advance their own.</summary>
    internal static TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>
    /// From now on, in every window. A list that opens has a window of its own on desktop systems: handlers of the class
    /// reach it, unlike those of the main window.
    /// </summary>
    internal static void Enable()
    {
        InputElement.PointerWheelChangedEvent.AddClassHandler<TopLevel>(OnWheel, RoutingStrategies.Tunnel);

        // A click or a key ends the movement: nothing slides under the pointer meanwhile.
        InputElement.PointerPressedEvent.AddClassHandler<TopLevel>((_, _) => current = null, RoutingStrategies.Tunnel);
        InputElement.KeyDownEvent.AddClassHandler<TopLevel>((_, _) => current = null, RoutingStrategies.Tunnel);
    }

    private static void OnWheel(TopLevel window, PointerWheelEventArgs e)
    {
        // The event of an opened list also passes through the window behind it.
        if (e.Source is not Visual source || !ReferenceEquals(TopLevel.GetTopLevel(source), window)) return;
        bool overClosedList = source.FindAncestorOfType<ComboBox>(includeSelf: true) is { IsDropDownOpen: false };

        // Sideways, with Shift or a touchpad: Avalonia does it.
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || Math.Abs(e.Delta.X) >= Math.Abs(e.Delta.Y))
        {
            e.Handled |= overClosedList;
            return;
        }
        bool down = e.Delta.Y < 0;
        ScrollViewer? page = source.GetSelfAndVisualAncestors().OfType<ScrollViewer>()
            .FirstOrDefault(viewer => !IsSingleLine(viewer) && (ReferenceEquals(viewer, current?.Page) || CanMove(viewer, down)));
        e.Handled |= page is not null || overClosedList;
        if (page is null) return;

        // A fraction of a notch comes from a touchpad, which is already smooth.
        if (e.Delta.Y != Math.Truncate(e.Delta.Y))
        {
            current = null;
            double unit = OperatingSystem.IsWindows() ? Notch(page) : TouchpadUnit;
            page.Offset = page.Offset.WithY(Math.Clamp(page.Offset.Y - e.Delta.Y * unit, 0, End(page)));
            return;
        }
        double distance = -e.Delta.Y * Notch(page);
        if (current?.Extend(page, distance) == true) return;
        current = new Glide(window, page, distance);
        current.Step();
    }

    private static double End(ScrollViewer page) => Math.Max(0, page.Extent.Height - page.Viewport.Height);

    private static bool CanMove(ScrollViewer page, bool down) => down ? page.Offset.Y < End(page) - 0.5 : page.Offset.Y > 0.5;

    /// <summary>A field of one line has a viewer too, sometimes a pixel short: the wheel is not meant for it.</summary>
    private static bool IsSingleLine(ScrollViewer viewer) => viewer.TemplatedParent is TextBox { AcceptsReturn: false };

    /// <summary>How far a notch goes: a number of lines, or a page, as set in Windows.</summary>
    internal static double Notch(ScrollViewer page)
    {
        const uint GetWheelLines = 0x68, WholePage = uint.MaxValue;
        uint lines = DefaultLines;
        if (OperatingSystem.IsWindows() && !SystemParametersInfo(GetWheelLines, 0, ref lines, 0)) lines = DefaultLines;
        return lines == WholePage ? page.Viewport.Height : Math.Clamp(lines, 1, 100) * LineHeight;
    }

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint parameter, ref uint value, uint update);

    /// <summary>One movement of one page. It ends by itself, or as soon as it is no longer the current one.</summary>
    private sealed class Glide(TopLevel window, ScrollViewer page, double distance)
    {
        private double left = distance;
        private double position = page.Offset.Y;
        private long lastStep;
        private bool clockAwake;

        internal ScrollViewer Page => page;

        /// <summary>Adds a notch; false for another page or the other way, where what was left is dropped.</summary>
        internal bool Extend(ScrollViewer other, double more)
        {
            // Frames stop coming for a hidden window: a movement interrupted that way starts anew.
            if (!ReferenceEquals(other, page) || Math.Sign(more) != Math.Sign(left) || Clock.GetElapsedTime(lastStep).TotalSeconds >= 1) return false;
            left += more;
            return true;
        }

        /// <summary>The first step is immediate, so that the page answers the wheel; the next ones follow the screen.</summary>
        internal void Step()
        {
            if (!ReferenceEquals(current, this)) return;

            // Moved by something else, such as its scroll bar or the log following its last line: that one goes on alone.
            if (!page.IsEffectivelyVisible || Math.Abs(page.Offset.Y - position) > 1)
            {
                current = null;
                return;
            }
            double elapsed = lastStep == 0 ? FrameMilliseconds : Math.Min(1000, Clock.GetElapsedTime(lastStep).TotalMilliseconds);
            if (elapsed < 2)
            {
                // Still the same frame: the first ones come at once, while the clock of the screen wakes up.
                window.RequestAnimationFrame(_ => Step());
                return;
            }

            // The time this clock takes to wake up is not caught up with: the page would jump at the start of each movement.
            if (lastStep != 0 && !clockAwake) (elapsed, clockAwake) = (Math.Min(elapsed, FrameMilliseconds), true);
            lastStep = Clock.GetTimestamp();

            // By whole pixels of the screen, so that texts stay sharp, and by one at least, so that it ends.
            double pixel = 1 / window.RenderScaling;
            double part = left * (1 - Math.Exp(-elapsed / EaseMilliseconds));
            if (Math.Abs(part) < pixel) part = Math.CopySign(pixel, left);
            double before = page.Offset.Y;
            page.Offset = page.Offset.WithY(Math.Clamp(Math.Round((before + part) / pixel) * pixel, 0, End(page)));
            position = page.Offset.Y;
            double moved = position - before, rest = left - moved;
            if (moved == 0 || Math.Abs(rest) < pixel || Math.Sign(rest) != Math.Sign(left))
            {
                current = null;
                return;
            }
            left = rest;
            window.RequestAnimationFrame(_ => Step());
        }
    }
}
