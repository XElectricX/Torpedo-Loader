// `using` statements import types from other namespaces so you can write `TorpediaMod`
// instead of `Torpedia.ModLoader.TorpediaMod`.
using HarmonyLib;
using Torpedia.ModLoader;

// A namespace groups your mod's classes so their names don't collide with other mods.
namespace HelloCodeMod;

/// <summary>
/// Example C# code mod demonstrating the core building blocks of a Torpedia mod:
///   1. Inheriting from <see cref="TorpediaMod"/> so the loader discovers and runs your mod automatically.
///   2. Using <see cref="TorpediaMod.Log"/> and <see cref="TorpediaMod.Mod"/> inside <see cref="OnLoad"/> / <see cref="OnGameLoaded"/>.
///   3. Registering a custom in-game `\` console command via <see cref="ModContext.RegisterConsoleCommand"/>.
///   4. Patching a method inside Torpedia.dll using <see cref="HarmonyPatch"/>.
/// </summary>
public sealed class HelloCodeModMod : TorpediaMod
{
    // Harmony patch methods must be `static`, so storing our logger in a static property
    // makes it easy for patch classes below to write tagged log messages.
    internal static ModLogger? SharedLog { get; private set; }

    /// <summary>
    /// Runs on the main thread during early boot right after Torpedia loads mod.toml manifests
    /// and XML Defs. By the time OnLoad() runs, all [HarmonyPatch] classes in this DLL have
    /// already been applied automatically.
    /// </summary>
    protected override void OnLoad()
    {
        SharedLog = Log;
        Log.Info($"Initialized {Mod.Name} v{Mod.Version} from '{Mod.DirectoryPath}'.");

        // Register a custom zero-argument command (`hellomod`) in Torpedia's in-game \ console.
        Context.RegisterConsoleCommand(
            commandName: "hellomod",
            description: "Print a greeting from Hello Code Mod",
            callback: () => Log.Info($"Hello from {Mod.Name} v{Mod.Version}!"));
    }

    /// <summary>
    /// Runs on the main thread at the end of GameBoot.Load(), once all game Defs,
    /// UI panels, prefabs, and GameManager systems are ready.
    /// </summary>
    public override void OnGameLoaded()
    {
        Log.Info($"{Mod.Name} ready (GameBoot finished). Type 'hellomod' in the \\ console!");
    }
}

/// <summary>
/// Example Harmony patch class.
///
/// The [HarmonyPatch(typeof(TargetClass), "TargetMethodName")] attribute tells Harmony WHICH
/// method in Torpedia.dll to hook (it works on public, internal, and private methods alike).
/// Because HelloCodeModMod inherits from TorpediaMod, this class is discovered and patched automatically!
/// </summary>
[HarmonyPatch(typeof(Torpedia.Commands.GameCommands), "Version")]
internal static class VersionCommandExamplePatch
{
    // A method named `Postfix` runs automatically right AFTER the original game method finishes.
    // (Similarly, a method named `Prefix` would run right BEFORE the original game method.)
    private static void Postfix()
    {
        HelloCodeModMod.SharedLog?.Info("Harmony Postfix on 'version' command executed!");
    }
}
