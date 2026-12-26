#if DEBUG && !ANDROID
namespace RatioMaster;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RatioMaster.Localization;
using RatioMaster.ViewModels;
using RatioMaster.Views;

/// <summary>
/// Texts are longer or shorter in each language: nothing may overlap, leave its card or lose letters, from a wide window
/// to the narrowest phones, 360 points wide, which the magnification of the Android version reduces to 288.
/// </summary>
internal static class LayoutSelfTest
{
    internal static void Run(Action<bool, string> check)
    {
        static Rect Place(Control control, Visual view)
        {
            Point from = control.TranslatePoint(default, view)!.Value;
            Point to = control.TranslatePoint(new(control.Bounds.Width, control.Bounds.Height), view)!.Value;
            return new Rect(new Point(Math.Min(from.X, to.X), from.Y), new Size(Math.Abs(to.X - from.X), to.Y - from.Y)).Deflate(0.6);
        }
        static IEnumerable<T> Inside<T>(Control parent) where T : Control =>
            parent.GetVisualDescendants().OfType<T>().Where(control => control.IsEffectivelyVisible && control.Bounds.Width > 0);
        static bool Whole(TextBlock text) => text.TextLayout.Width <= text.Bounds.Width + 0.6 && text.TextLayout.Height <= text.Bounds.Height + 0.6;
        try
        {
            // Elsewhere than on Windows, some alphabets are drawn with whatever font the system has; macOS measures all of them its own way.
            string[] systemFonts = ["ar", "fa", "he", "hi", "ja", "ko", "th", "zh-Hans", "zh-Hant"];
            foreach (LanguageInfo language in Language.All.Where(language => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() && !systemFonts.Contains(language.Code)))
            {
                Language.Apply(language.Code);
                using MainWindowViewModel model = new(usePersistence: false);
                model.Tabs[0].SetTorrentContent(FeatureSelfTest.Torrent("https://tracker.example/announce?passkey=0123456789", 99), "Example.Linux.ISO.torrent");
                model.Tabs[0].PortPlaceholder = Strings.AutoValue("65535");
                Window window = new() { Width = 1000, Height = 1400, Content = new MainView { DataContext = model } };
                window.Show();
                List<string> faults = [];
                foreach (double width in new[] { 1000.0, 860.0, 760.0, 660.0, 420.0, 360.0, 288.0 })
                {
                    window.Width = width;
                    for (int pass = 0; pass < 3; pass++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
                    RatioTabView tab = Inside<RatioTabView>(window).Single();
                    foreach (Border card in Inside<Border>(tab).Where(border => border.Classes.Contains("group")))
                    {
                        Rect limits = Place(card, window);
                        Control[] parts = [.. Inside<TextBox>(card), .. Inside<ComboBox>(card), .. Inside<Button>(card).Where(button => button.TemplatedParent is null),
                            .. Inside<CheckBox>(card), .. Inside<TextBlock>(card).Where(text => text.TemplatedParent is null && text.Name != "SizeHint"
                                && text.Classes.Any(name => name is "label" or "grouphead") || text.Text == model.Tabs[0].StopUnit)];
                        string Name(Control part) => $"{(part as TextBlock)?.Text ?? part.Name ?? (part as ContentControl)?.Content as string ?? part.GetType().Name} at {width}";
                        foreach (Control part in parts)
                        {
                            Rect place = Place(part, window);
                            if (place.Left < limits.Left || place.Right > limits.Right) faults.Add(Name(part) + " leaves its card");
                            foreach (Control other in parts)
                                if (!ReferenceEquals(part, other) && place.Intersects(Place(other, window))) faults.Add(Name(part) + " overlaps " + Name(other));
                        }
                        foreach (TextBlock text in Inside<TextBlock>(card).Where(text => text.Name != "SizeHint" && text.FindAncestorOfType<TextBox>() is null))
                        {
                            if (!Whole(text) && text.TextTrimming == TextTrimming.None) faults.Add($"\"{text.Text}\" is cut at {width}");
                            if (Place(text, window).Width < text.Bounds.Width * 0.75 - 2) faults.Add($"\"{text.Text}\" is too small to read at {width}");
                        }
                        foreach (TextBox box in Inside<TextBox>(card))
                        {
                            // Short values and automatic ones must be readable; paths, addresses and identities can scroll.
                            double room = box.Bounds.Width - box.Padding.Left - box.Padding.Right - 1.4;
                            if (box.Text is { Length: > 0 and < 7 } value && Inside<TextPresenter>(box).Any(shown => shown.TextLayout.Width > room)
                                || box.Name is "PortBox" or "PeersBox" && (value = box.PlaceholderText!) is not null && Inside<TextBlock>(box).Any(hint => hint.Text == value && hint.TextLayout.Width > room))
                                faults.Add($"\"{value}\" does not fit its field at {width}");
                        }
                        foreach (CheckBox box in Inside<CheckBox>(card)) if (box.Bounds.Height > 40) faults.Add(Name(box) + " takes several lines");
                        foreach (ComboBox box in Inside<ComboBox>(card))
                            if (Inside<ContentPresenter>(box).FirstOrDefault(part => part.Name is null or "ContentPresenter" or "PART_ContentPresenter") is { } shown
                                && Inside<TextBlock>(shown).FirstOrDefault() is { } text && Place(text, window).Width > box.Bounds.Width - 38) faults.Add($"\"{text.Text}\" does not fit its list at {width}");
                    }
                    foreach (Button button in Inside<Grid>(tab).Single(grid => grid.Name == "ActionBar").GetVisualDescendants().OfType<Button>())
                        foreach (TextBlock text in Inside<TextBlock>(button))
                            if (Place(text, window) is var place && Place(button, window) is var limits && (place.Left < limits.Left || place.Right > limits.Right || !Whole(text)))
                                faults.Add($"\"{text.Text}\" does not fit its button at {width}");
                    if (Inside<Button>(window).Any(button => button.Name is "TabLeftBtn" or "TabRightBtn")) faults.Add($"a single tab does not fit the strip at {width}");
                }
                MainView main = (MainView)window.Content;
                foreach ((string name, Action open) in new (string, Action)[]
                {
                    ("AboutOverlay", () => model.AboutOpen = true), ("CloseOverlay", () => _ = main.ShowCloseDialogAsync(true)),
                    ("BatchOverlay", () => model.PendingBatchCount = 100), ("ManualUpdateOverlay", () => model.Tabs[0].ManualUpdatePending = true),
                })
                {
                    open();
                    for (int pass = 0; pass < 3; pass++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
                    Border dialog = Inside<Border>(window).Single(border => border.Name == name);
                    foreach (Control part in Inside<Button>(dialog).Cast<Control>().Concat(Inside<TextBlock>(dialog)).Concat(Inside<CheckBox>(dialog)))
                        if (Place(part, window) is var place && (place.Left < 0 || place.Right > window.Width) || part is TextBlock { TextTrimming: var trimming } text && trimming == TextTrimming.None && !Whole(text))
                            faults.Add($"\"{(part as TextBlock)?.Text ?? part.GetType().Name}\" does not fit in {name}");
                    model.AboutOpen = model.Tabs[0].ManualUpdatePending = false;
                    model.PendingBatchCount = 0;
                    main.CancelCloseDialog();
                }
                main.Detach();
                window.Close();
                check(faults.Count == 0, "every text and field has its place in " + language.EnglishName + string.Concat(faults.Distinct().Take(12).Select(fault => "; " + fault)));
            }
        }
        finally { Language.ResetForTests(); }
    }
}
#endif
