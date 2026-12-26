namespace RatioMaster.Engine;

/// <summary>The settings a session reads at every tick, so that a change applies while it runs. Read from any thread.</summary>
internal interface IEngineHost
{
    bool UseTcpListener { get; }

    bool RequestScrape { get; }

    long UploadRateBytes { get; }

    long DownloadRateBytes { get; }

    /// <summary>Lets the upload rate drift along a smooth curve instead of a flat line.</summary>
    bool RandomUploadEnabled { get; }

    /// <summary>The same for the download rate.</summary>
    bool RandomDownloadEnabled { get; }

    /// <summary>The condition and its threshold, published together so the engine never reads a torn pair.</summary>
    StopConditionSettings StopCondition { get; }
}

/// <summary>Automatic stop rules. Display text is localized separately; sessions persist the stable identifiers.</summary>
public enum StopCondition
{
    Never,
    RatioAbove,
    UploadAbove,
    DownloadAbove,
    AfterTime,
    SeedersBelow,
    LeechersBelow,
    SwarmRatioBelow,
}

/// <summary>A rule and its threshold, in the unit of the rule; a threshold that is not a number never stops anything.</summary>
internal sealed record StopConditionSettings(StopCondition Condition, double Value);
