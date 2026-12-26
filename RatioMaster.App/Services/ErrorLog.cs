namespace RatioMaster.Services;

using System.Globalization;
using System.Runtime.InteropServices;

/// <summary>Keeps unexpected errors in errors.log beside the session file, to attach to a bug report.</summary>
internal static class ErrorLog
{
    private const string FileName = "errors.log";
    private const long MaxFileBytes = 256 * 1024;
    private static readonly object Sync = new();

    internal static void Write(Exception error) => Write(error, SessionStore.SettingsDirectory);

    /// <summary>Never throws: it is called while something else already went wrong.</summary>
    internal static void Write(Exception error, string directory)
    {
        try
        {
            string path = Path.Combine(directory, FileName);
            string entry = string.Create(CultureInfo.InvariantCulture,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} RatioMaster.NET {typeof(ErrorLog).Assembly.GetName().Version?.ToString(3)} on {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture}){Environment.NewLine}{error}{Environment.NewLine}{Environment.NewLine}");
            lock (Sync)
            {
                Directory.CreateDirectory(directory);
                if (new FileInfo(path) is { Exists: true, Length: > MaxFileBytes }) File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, entry);
            }
        }
        catch (Exception) { }
    }
}
