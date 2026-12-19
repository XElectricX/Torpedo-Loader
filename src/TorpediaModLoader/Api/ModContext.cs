using System;
using System.Reflection;
using HarmonyLib;

namespace Torpedia.ModLoader;

/// <summary>
/// Bundle of services and metadata handed to a C# mod when it initializes.
/// Accessible inside any <see cref="TorpediaMod"/> subclass via the <c>Context</c> property.
/// </summary>
public sealed class ModContext
{
    /// <summary>
    /// Read-only metadata and folder paths loaded from this mod's <c>mod.toml</c>.
    /// </summary>
    public ModMetadata Mod { get; }

    /// <summary>
    /// Scoped logger tagged with your mod's ID. Writes to both <c>ModLoader\ModLoader.log</c>
    /// and Torpedia's in-game <c>\</c> console / game log files.
    /// </summary>
    public ModLogger Log { get; }

    /// <summary>
    /// Dedicated Harmony instance (<c>"torpedia.mod.&lt;id&gt;"</c>) owned by this mod.
    /// Keeping each mod on its own Harmony ID allows the loader to cleanly undo only this mod's
    /// patches if it throws an unhandled exception during startup.
    /// </summary>
    public Harmony Harmony { get; }

    /// <summary>
    /// The loaded .NET <see cref="Assembly"/> (DLL) that contains your mod's entrypoint class.
    /// </summary>
    public Assembly ModAssembly { get; }

    // Internal constructor: only TorpediaModLoader creates ModContext instances during mod loading.
    internal ModContext(ModMetadata mod, ModLogger log, Harmony harmony, Assembly modAssembly)
    {
        Mod = mod;
        Log = log;
        Harmony = harmony;
        ModAssembly = modAssembly;
    }

    /// <summary>
    /// Registers a zero-argument command in Torpedia's in-game <c>\</c> developer console.
    /// Safe to call during either <c>OnLoad()</c> or <c>OnGameLoaded()</c>.
    /// Example:
    /// <code>Context.RegisterConsoleCommand("hello", "Print a greeting", () =&gt; Log.Info("Hi!"));</code>
    /// </summary>
    public void RegisterConsoleCommand(string commandName, string description, Action callback)
    {
        if (string.IsNullOrWhiteSpace(commandName))
            throw new ArgumentException("Command name cannot be empty.", nameof(commandName));
        if (callback == null)
            throw new ArgumentNullException(nameof(callback));

        ConsoleCommandBridge.EnqueueOrRegister(Mod.Id, commandName.Trim(), description ?? string.Empty, string.Empty, callback);
    }

    /// <summary>
    /// Registers a command in Torpedia's in-game <c>\</c> developer console that accepts a raw text argument.
    /// Safe to call during either <c>OnLoad()</c> or <c>OnGameLoaded()</c>.
    /// Example:
    /// <code>Context.RegisterConsoleCommand("say", "Echo text", text =&gt; Log.Info(text), "&lt;message&gt;");</code>
    /// </summary>
    public void RegisterConsoleCommand(string commandName, string description, Action<string> callback, string argsHelp = "<arg>")
    {
        if (string.IsNullOrWhiteSpace(commandName))
            throw new ArgumentException("Command name cannot be empty.", nameof(commandName));
        if (callback == null)
            throw new ArgumentNullException(nameof(callback));

        ConsoleCommandBridge.EnqueueOrRegister(Mod.Id, commandName.Trim(), description ?? string.Empty, argsHelp ?? string.Empty, callback);
    }
}
