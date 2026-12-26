#if DEBUG && !ANDROID
namespace RatioMaster;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RatioMaster.Controls;
using RatioMaster.ViewModels;
using RatioMaster.Views;

/// <summary>The wheel over every scrolling part of the window, on a clock that gains one frame at a time.</summary>
internal static class SmoothWheelSelfTest
{
    private sealed class FrameClock : TimeProvider
    {
        private long now = TimeSpan.TicksPerDay;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => now;
        internal void Advance() => now += 16 * TimeSpan.TicksPerMillisecond;
    }

    internal static void Run(Action<bool, string> check)
    {
        FrameClock clock = new();
        SmoothWheel.Clock = clock;
        try { Run(clock, check); }
        finally { SmoothWheel.Clock = TimeProvider.System; }
    }

    private static void Run(FrameClock clock, Action<bool, string> check)
    {
        using MainWindowViewModel model = new(usePersistence: false);
        MainView view = new() { DataContext = model };
        Window window = new() { Width = 1000, Height = 400, Content = view };
        window.Show();
        void Frame()
        {
            // The frames of Avalonia are asked for in real time; what the animation counts between two of them is exact.
            Thread.Sleep(18);
            clock.Advance();
            Dispatcher.UIThread.Post(() => { });
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        T Find<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().First(control => control.Name == name);
        Point Middle(Control control) => control.TranslatePoint(new(control.Bounds.Width / 2, Math.Min(control.Bounds.Height / 2, 60)), window)!.Value;
        void Wheel(Control over, double notches, RawInputModifiers modifiers = RawInputModifiers.None) => window.MouseWheel(Middle(over), new Vector(0, notches), modifiers);

        // The successive vertical positions, until the page rests.
        List<double> Follow(ScrollViewer page)
        {
            List<double> places = [page.Offset.Y];
            for (int frames = 0, rest = 0; rest < 3 && frames < 400; frames++)
            {
                if (!SmoothWheel.IsMoving) rest++;
                Frame();
                if (page.Offset.Y != places[^1]) places.Add(page.Offset.Y);
            }
            return places;
        }
        bool Near(double a, double b) => Math.Abs(a - b) <= 1.01;
        double End(ScrollViewer page) => page.Extent.Height - page.Viewport.Height;
        Frame();

        ScrollViewer wide = Find<ScrollViewer>("WideScroll");
        double notch = SmoothWheel.Notch(wide);
        check(OperatingSystem.IsWindows() || notch == 90, "a notch is worth three lines where Windows does not tell");
        wide.Offset = default;
        Frame();
        Wheel(wide, -1);
        double first = wide.Offset.Y;
        List<double> path = Follow(wide);
        check(first > 0 && first < notch * 0.6 && path.Count > 3 && path.Zip(path.Skip(1)).All(pair => pair.Second > pair.First) && Near(path[^1], Math.Min(notch, End(wide))),
            "the page answers the wheel at once, then glides without going back: " + string.Join(" ", path.Select(place => place.ToString("0"))));

        wide.Offset = default;
        window.Height = 260;
        Frame();
        Wheel(wide, -1); Wheel(wide, -1);
        path = Follow(wide);
        check(Near(path[^1], Math.Min(2 * notch, End(wide))), "notches given together add up");
        wide.Offset = new Vector(0, 200);
        Frame();
        Wheel(wide, -1); Wheel(wide, 1);
        double turned = wide.Offset.Y;
        path = Follow(wide);
        check(turned < 200 + notch * 0.6 && path[^1] < 200 && path.Zip(path.Skip(1)).All(pair => pair.Second < pair.First), "the other way drops what was left");
        wide.Offset = default;
        Frame();
        Wheel(wide, -1);
        window.KeyPress(Key.LeftShift, RawInputModifiers.None, PhysicalKey.None, null);
        first = wide.Offset.Y;
        check(Follow(wide)[^1] == first, "a key ends the movement");
        wide.Offset = default;
        Frame();
        Wheel(wide, -0.25);
        first = wide.Offset.Y;
        check(first is > 0 and < 60 && Follow(wide)[^1] == first, "the small steps of a touchpad are followed at once, without an animation");
        wide.Offset = default;
        Frame();
        Wheel(wide, -1);
        wide.Offset = new Vector(0, End(wide));
        check(Follow(wide)[^1] == End(wide), "a page placed elsewhere meanwhile stays there");

        // Lists: closed, they keep their value; the page moves instead, if it can.
        window.Height = 400;
        wide.Offset = default;
        Frame();
        ComboBox client = Find<ComboBox>("ClientBox");
        client.BringIntoView();
        client.Focus();
        Frame();
        string family = model.SelectedTab!.SelectedFamily;
        double before = wide.Offset.Y;
        foreach (double notches in new[] { -1, 1, -0.25, 0.25 }) { Wheel(client, notches); Frame(); }
        Wheel(client, -1, RawInputModifiers.Shift);
        Follow(wide);
        check(client.IsFocused && model.SelectedTab.SelectedFamily == family, "a closed list that has the focus keeps its value under the wheel");
        Wheel(client, before > End(wide) / 2 ? 1 : -1);
        check(Follow(wide)[^1] != before || End(wide) < 1, "the page scrolls instead");
        window.Height = 900;
        Frame();
        client.Focus();
        Wheel(client, -1); Wheel(client, 1); Wheel(client, 1);
        Frame();
        check(End(wide) <= 0 && model.SelectedTab.SelectedFamily == family, "also when there is nothing to scroll");

        // The terminal: inside the page, and moved by the program when it follows the log.
        window.Height = 400;
        RatioTabViewModel tab = model.SelectedTab;
        tab.LogText = string.Join("\n", Enumerable.Range(0, 400).Select(line => "line " + line + new string('x', 200)));
        Frame(); Frame();
        TextBox log = Find<TextBox>("LogBox");
        ScrollViewer lines = log.GetVisualDescendants().OfType<ScrollViewer>().First();
        log.BringIntoView();
        Frame();
        double page = wide.Offset.Y, last = End(lines);
        check(Near(lines.Offset.Y, last), "the log starts at its last line");
        Wheel(log, 1);
        path = Follow(lines);
        check(Near(path[^1], last - notch) && path.Count > 3 && wide.Offset.Y == page, "the wheel over the terminal scrolls the log, not the page");
        Wheel(log, 1);
        Frame();
        tab.LogText += "\nA new line.";
        for (int frame = 0; frame < 4; frame++) Frame();
        double placed = lines.Offset.Y;
        check(Near(placed, End(lines)) && Follow(lines)[^1] == placed, "following the log ends the movement, which does not pull it back");
        Wheel(log, -1, RawInputModifiers.Shift);
        Frame();
        check(lines.Offset.X > 0 && lines.Offset.Y == placed, "Shift and the wheel still scroll the terminal sideways");
        window.Height = 500;
        wide.Offset = default;
        for (int frame = 0; frame < 4; frame++) Frame();
        Wheel(log, -1);
        check(Near(lines.Offset.Y, End(lines)) && Follow(wide)[^1] > 0, "at the end of the log, the wheel goes on with the page");

        // The tab strip turns the wheel into a sideways movement.
        for (int index = 0; index < 15; index++) model.AddTabCommand.Execute(null);
        for (int frame = 0; frame < 4; frame++) Frame();
        ScrollViewer strip = Find<ScrollViewer>("TabScroll");
        double end = strip.Offset.X, vertical = wide.Offset.Y;
        Wheel(strip, 1);
        Frame();
        check(end > 0 && strip.Offset.X < end && wide.Offset.Y == vertical, "the wheel over the tabs still moves them sideways");

        // The single column of a phone, and the dialogs.
        window.Width = 360;
        for (int frame = 0; frame < 4; frame++) Frame();
        ScrollViewer narrow = Find<ScrollViewer>("NarrowRoot");
        narrow.Offset = default;
        Frame();
        Wheel(narrow, -1);
        path = Follow(narrow);
        check(path.Count > 3 && Near(path[^1], notch), "the single column glides too");
        window.Width = 1000;
        model.ShowChangelogCommand.Execute(null);
        for (int frame = 0; frame < 4; frame++) Frame();
        ScrollViewer history = Find<ScrollViewer>("ChangelogScroll");
        Wheel(history, -1);
        path = Follow(history);
        check(path.Count > 3 && Near(path[^1], notch), "so does the changelog");
        model.CloseChangelogCommand.Execute(null);

        // An opened list scrolls its own entries, and turning past its end chooses nothing.
        for (int frame = 0; frame < 4; frame++) Frame();
        ComboBox languages = Find<ComboBox>("LanguageBox");
        object? chosen = languages.SelectedItem;
        languages.IsDropDownOpen = true;
        for (int frame = 0; frame < 6; frame++) Frame();
        Control entry = languages.GetRealizedContainers().First(container => container.IsEffectivelyVisible);
        ScrollViewer entries = entry.FindAncestorOfType<ScrollViewer>()!;
        TopLevel owner = TopLevel.GetTopLevel(entry)!;
        entries.Offset = default;
        Frame();
        Point over = entries.TranslatePoint(new(20, 40), owner)!.Value;
        owner.MouseWheel(over, new Vector(0, -1));
        path = Follow(entries);
        check(path.Count > 3 && Near(path[^1], Math.Min(notch, End(entries))), "an opened list glides over its entries");
        entries.Offset = new Vector(0, End(entries));
        Frame();
        owner.MouseWheel(over, new Vector(0, -1));
        Frame();
        check(languages.IsDropDownOpen && ReferenceEquals(languages.SelectedItem, chosen) && Near(entries.Offset.Y, End(entries)), "past its end nothing else happens");
        languages.IsDropDownOpen = false;
        model.CloseAboutCommand.Execute(null);
        Frame();
        view.Detach();
        window.Close();
    }
}
#endif
