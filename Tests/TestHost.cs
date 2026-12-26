#if DEBUG
using RatioMaster.Engine;

namespace RatioMaster;

/// <summary>The live settings of an engine under test: a fixed upload rate, no listener and no stop rule by default.</summary>
internal sealed class TestHost : IEngineHost
{
    public bool UseTcpListener { get; set; }
    public bool RequestScrape { get; init; }
    public long UploadRateBytes { get; init; } = 100;
    public long DownloadRateBytes { get; init; }
    public bool RandomUploadEnabled => false;
    public bool RandomDownloadEnabled => false;
    public StopConditionSettings StopCondition { get; init; } = new(RatioMaster.Engine.StopCondition.Never, double.NaN);
}
#endif
