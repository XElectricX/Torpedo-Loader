using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace Torpedia.ModLoader;

/// <summary>
/// Runtime record for a C# code mod (or shared library mod) that loaded successfully in this game session.
/// </summary>
public sealed class LoadedCodeMod
{
    public ModMetadata Metadata { get; }
    public Harmony Harmony { get; }

    /// <summary>All managed .NET assemblies loaded from this mod's <c>Assemblies\</c> folder.</summary>
    public IReadOnlyList<Assembly> Assemblies { get; }

    /// <summary>All instantiated <see cref="ITorpediaMod"/> entrypoint objects discovered in this mod.</summary>
    public IReadOnlyList<ITorpediaMod> Entrypoints { get; }

    internal LoadedCodeMod(
        ModMetadata metadata,
        Harmony harmony,
        IReadOnlyList<Assembly> assemblies,
        IReadOnlyList<ITorpediaMod> entrypoints)
    {
        Metadata = metadata;
        Harmony = harmony;
        Assemblies = assemblies;
        Entrypoints = entrypoints;
    }

    /// <summary>
    /// Returns how many game methods currently have active Harmony patches owned by this mod.
    /// </summary>
    public int GetPatchedMethodCount()
    {
        try
        {
            return Harmony.GetPatchedMethods().Count();
        }
        catch
        {
            return 0;
        }
    }
}

/// <summary>
/// Runtime record for an enabled mod whose C# code failed to load or threw an unhandled exception.
/// </summary>
public sealed class FailedCodeMod
{
    public ModMetadata Metadata { get; }

    /// <summary>Lifecycle stage where the failure happened (e.g. "OnLoad" or "OnGameLoaded").</summary>
    public string Stage { get; }

    /// <summary>The underlying exception that caused this mod to be disabled.</summary>
    public Exception Exception { get; }

    /// <summary>One-line summary shown in the \ console and Torpedia's "Mods Failed to Load" popup.</summary>
    public string Reason => $"Code mod failed during {Stage}: {Exception.GetType().Name}: {Exception.Message}";

    internal FailedCodeMod(ModMetadata metadata, string stage, Exception exception)
    {
        Metadata = metadata;
        Stage = stage;
        Exception = exception;
    }
}

/// <summary>
/// Public read-only registry of all C# code mods loaded (or failed) during the current game session.
/// Useful for mods that want to detect optional companion mods at runtime via <see cref="TryGetLoadedMod"/>.
/// </summary>
public static class ModLoaderRegistry
{
    private static readonly List<LoadedCodeMod> Loaded = new();
    private static readonly List<FailedCodeMod> Failed = new();

    /// <summary>All C# code mods currently active in load order.</summary>
    public static IReadOnlyList<LoadedCodeMod> LoadedMods => Loaded;

    /// <summary>All C# code mods that threw an error and were isolated/disabled this session.</summary>
    public static IReadOnlyList<FailedCodeMod> FailedMods => Failed;

    /// <summary>
    /// Checks whether a given mod ID is currently loaded as a C# code mod (case-insensitive).
    /// </summary>
    public static bool TryGetLoadedMod(string modId, out LoadedCodeMod? mod)
    {
        mod = Loaded.FirstOrDefault(m => m.Metadata.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        return mod != null;
    }

    /// <summary>
    /// Checks whether a given mod ID failed to load as a C# code mod (case-insensitive).
    /// </summary>
    public static bool TryGetFailedMod(string modId, out FailedCodeMod? mod)
    {
        mod = Failed.FirstOrDefault(m => m.Metadata.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        return mod != null;
    }

    internal static void Clear()
    {
        Loaded.Clear();
        Failed.Clear();
    }

    internal static void AddLoaded(LoadedCodeMod mod) => Loaded.Add(mod);

    internal static void RemoveLoaded(string modId)
    {
        Loaded.RemoveAll(m => m.Metadata.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
    }

    internal static void AddFailed(FailedCodeMod failure) => Failed.Add(failure);
}
