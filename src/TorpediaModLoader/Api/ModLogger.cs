using System;
using Brutal.Logging;

namespace Torpedia.ModLoader;

/// <summary>
/// Scoped logger for an individual C# mod.
/// Every message automatically includes your mod's ID as a prefix and is written to TWO places:
///   1. &lt;GameDir&gt;\ModLoader\ModLoader.log (always available, even before the game console opens)
///   2. Torpedia's native Brutal.Logging pipeline (stdout, Documents\My Games\Torpedia\Logs\, and the \ console)
/// </summary>
public sealed class ModLogger
{
    /// <summary>
    /// The mod ID (from mod.toml) used as the tag/category on every log line.
    /// </summary>
    public string ModId { get; }

    internal ModLogger(string modId)
    {
        ModId = modId;
    }

    /// <summary>Logs a normal informational message.</summary>
    public void Info(string message)
    {
        ModLoaderBootstrap.WriteTaggedLog("INFO", ModId, message);
        try
        {
            GetCategory().Info($"[{ModId}] {message}");
        }
        catch
        {
            // Ignore if Brutal.Logging is not yet initialized.
        }
    }

    /// <summary>Logs a non-fatal warning message.</summary>
    public void Warning(string message)
    {
        ModLoaderBootstrap.WriteTaggedLog("WARN", ModId, message);
        try
        {
            GetCategory().Warning($"[{ModId}] {message}");
        }
        catch
        {
            // Ignore
        }
    }

    /// <summary>Logs a verbose diagnostic/debug message.</summary>
    public void Debug(string message)
    {
        ModLoaderBootstrap.WriteTaggedLog("DEBUG", ModId, message);
        try
        {
            GetCategory().Debug($"[{ModId}] {message}");
        }
        catch
        {
            // Ignore
        }
    }

    /// <summary>Logs an error message.</summary>
    public void Error(string message)
    {
        ModLoaderBootstrap.WriteTaggedLog("ERROR", ModId, message);
        try
        {
            GetCategory().Error($"[{ModId}] {message}");
        }
        catch
        {
            // Ignore
        }
    }

    /// <summary>Logs an error message along with a full C# exception type, message, and stack trace.</summary>
    public void Error(string message, Exception exception)
    {
        Error($"{message}: {exception}");
    }

    // Looks up or creates a named Brutal.Logging category for this mod so messages integrate cleanly with Torpedia's log system.
    private LogCategory GetCategory()
    {
        if (LogCategory.TryGet(ModId, out LogCategory? existing) && existing != null)
            return existing;
        return LogCategory.Make(ModId);
    }
}
