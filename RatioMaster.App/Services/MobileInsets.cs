namespace RatioMaster.Services;

using Avalonia;

/// <summary>
/// The parts of an Android screen the system covers, in physical pixels (divide by the render scaling for layout
/// units). The activity writes them at every change, such as a rotation, and the main view lays itself out inside.
/// Desktop systems never set them.
/// </summary>
internal static class MobileInsets
{
    /// <summary>Status and navigation bars, together with the display cutout.</summary>
    internal static Thickness Bars { get; private set; }

    /// <summary>
    /// The side zones of the back swipe. A navigation bar standing on the side in landscape is sometimes reported only here.
    /// </summary>
    internal static Thickness Gestures { get; private set; }

    /// <summary>The zone of the home gesture, which can be taller than the thin navigation bar drawn inside it.</summary>
    internal static Thickness MandatoryGestures { get; private set; }

    internal static event Action? Changed;

    internal static void Update(Thickness bars, Thickness gestures, Thickness mandatoryGestures)
    {
        if (Bars == bars && Gestures == gestures && MandatoryGestures == mandatoryGestures) return;
        (Bars, Gestures, MandatoryGestures) = (bars, gestures, mandatoryGestures);
        Changed?.Invoke();
    }
}
