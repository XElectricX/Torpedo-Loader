using System;
using System.IO;
using Brutal.Logging;

namespace Torpedia.ModLoader;

/// <summary>
/// Handles early mod loader startup, session log file creation (ModLoader\ModLoader.log),
/// environment sanity checks, and routing log messages to both disk and Torpedia's own logger.
/// </summary>
public static class ModLoaderBootstrap
{
    /// <summary>
    /// Current semantic version of Torpedo Loader (shown in logs, 'version', and the Main Menu footer).
    /// </summary>
    public const string LoaderVersion = "1";

    private static string _logFilePath = string.Empty;

    // A lock ensures two threads writing to ModLoader.log at the exact same millisecond won't corrupt the file.
    private static readonly object LogLock = new();

    /// <summary>
    /// Full path to the folder containing TorpediaModLoader.dll (usually &lt;GameDir&gt;\ModLoader).
    /// </summary>
    public static string LoaderDirectory { get; private set; } = string.Empty;

    /// <summary>
    /// Full path to the current session's ModLoader.log file.
    /// </summary>
    public static string LogFilePath => _logFilePath;

    /// <summary>
    /// Entrypoint invoked by StartupHook.Initialize() before Torpedia's Main() starts.
    /// </summary>
    public static void Start(string loaderDir)
    {
        LoaderDirectory = loaderDir;
        _logFilePath = Path.Combine(loaderDir, "ModLoader.log");

        // Create (or overwrite) ModLoader.log with a diagnostic header for this game session.
        // We wrap file I/O in try/catch so a read-only folder never prevents the game from starting.
        try
        {
            File.WriteAllText(_logFilePath,
                $"=== Torpedo Loader v{LoaderVersion} ==={Environment.NewLine}" +
                $"Timestamp (UTC): {DateTime.UtcNow:O}{Environment.NewLine}" +
                $"ProcessPath:     {Environment.ProcessPath}{Environment.NewLine}" +
                $"BaseDirectory:   {AppContext.BaseDirectory}{Environment.NewLine}" +
                $"Runtime:         {Environment.Version} ({System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}){Environment.NewLine}" +
                $"LoaderDirectory: {loaderDir}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Ignore file write errors if the game directory is read-only.
        }

        LogInfo("StartupHook executed before Program.Main(). Initializing runtime patches...");

        // Sanity check: Torpedia.exe is a .NET single-file executable with precompiled ReadyToRun (R2R) code.
        // Windows maps that single-file R2R code as read-only/execute-only, which prevents Harmony from
        // rewriting method entrypoints at runtime unless DOTNET_ReadyToRun=0 was set before launch.
        string? r2r = Environment.GetEnvironmentVariable("DOTNET_ReadyToRun")
                      ?? Environment.GetEnvironmentVariable("COMPlus_ReadyToRun");
        if (!string.Equals(r2r, "0", StringComparison.Ordinal))
        {
            LogError(
                "WARNING: DOTNET_ReadyToRun=0 is not set! Torpedia.exe bundles ReadyToRun native code in a read-only " +
                "file mapping, which prevents Harmony VirtualProtect detours (Win32Exception 87). " +
                "Launch via TorpediaModded.exe or LaunchTorpediaModded.bat so DOTNET_ReadyToRun=0 is set before CoreCLR starts.");
        }

        // Install the mod loader's own Harmony hooks into Torpedia's startup and console methods.
        try
        {
            PatchEngine.ApplyCorePatches();
        }
        catch (Exception ex)
        {
            LogError($"Failed to apply core runtime patches: {ex}");
        }
    }

    /// <summary>
    /// Writes an informational message to ModLoader.log, and optionally forwards it into Torpedia's
    /// in-game console (\) and game log file once the game's logging pipeline is online.
    /// </summary>
    public static void LogInfo(string message, bool forwardToGameLog = false)
    {
        WriteTaggedLog("INFO", "TorpedoLoader", message);
        if (forwardToGameLog)
        {
            TryForwardToGameLog(message, isError: false);
        }
    }

    /// <summary>
    /// Writes an error message to ModLoader.log, and optionally forwards it into Torpedia's
    /// in-game console (\) and game log file.
    /// </summary>
    public static void LogError(string message, bool forwardToGameLog = false)
    {
        WriteTaggedLog("ERROR", "TorpedoLoader", message);
        if (forwardToGameLog)
        {
            TryForwardToGameLog(message, isError: true);
        }
    }

    /// <summary>
    /// Appends a single timestamped line to ModLoader.log in a thread-safe way.
    /// Shared internally by both ModLoaderBootstrap and each mod's ModLogger.
    /// </summary>
    internal static void WriteTaggedLog(string level, string tag, string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss.fff}] [{level}] [{tag}] {message}";
        lock (LogLock)
        {
            try
            {
                if (!string.IsNullOrEmpty(_logFilePath))
                    File.AppendAllText(_logFilePath, line + Environment.NewLine);
            }
            catch
            {
                // Never crash the game due to a logging I/O error.
            }
        }
    }

    /// <summary>
    /// Forwards a message into Torpedia's BRUTAL logging system (Brutal.Logging).
    /// Messages sent here automatically appear in stdout, Documents\My Games\Torpedia\Logs\, and the \ console.
    /// </summary>
    private static void TryForwardToGameLog(string message, bool isError)
    {
        try
        {
            if (!LogCategory.TryGet("TorpedoLoader", out LogCategory? cat) || cat == null)
                cat = LogCategory.Make("TorpedoLoader");

            if (isError)
                cat.Error($"[TorpedoLoader] {message}");
            else
                cat.Info($"[TorpedoLoader] {message}");
        }
        catch
        {
            // Brutal.Logging isn't initialized until CrashHandler.Initialize() runs inside Program.Main().
            // Ignoring errors here lets early StartupHook code log safely to ModLoader.log first.
        }
    }
}
