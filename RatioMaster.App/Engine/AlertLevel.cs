namespace RatioMaster.Engine;

/// <summary>
/// Severity of the current condition of a session, shown in the tab's alert line and by its dot. Unlike the log,
/// each new alert replaces the previous one.
/// </summary>
public enum AlertLevel
{
    /// <summary>Nothing to report.</summary>
    None,

    /// <summary>Green: the tracker accepted the session and the swarm looks normal.</summary>
    Ok,

    /// <summary>Yellow: running but degraded, for instance with nobody to upload to.</summary>
    Warning,

    /// <summary>Red: refused by the tracker, no connection, unusable torrent or setting.</summary>
    Error,
}
