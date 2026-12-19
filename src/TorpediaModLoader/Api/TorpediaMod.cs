using HarmonyLib;

namespace Torpedia.ModLoader;

/// <summary>
/// Contract ("interface") that every C# mod entrypoint implements so TorpediaModLoader knows how to start it.
///
/// Tip for C# beginners:
///   An "interface" only defines which methods a class must provide. Most mod authors should NOT
///   implement ITorpediaMod directly — instead, inherit from the <see cref="TorpediaMod"/> base class
///   below, which handles Harmony auto-patching and gives you ready-to-use Log, Mod, and Context properties.
/// </summary>
public interface ITorpediaMod
{
    /// <summary>
    /// Called on Torpedia's main thread right after enabled mods and XML Defs are loaded and validated,
    /// BEFORE DefRegistrars, UI panels, and GameManager systems initialize.
    /// </summary>
    void OnLoad(ModContext context);

    /// <summary>
    /// Called on Torpedia's main thread at the end of GameBoot.Load() after all Defs, UI panels,
    /// prefabs, console commands, and GameManager systems have finished initializing.
    /// </summary>
    void OnGameLoaded();
}

/// <summary>
/// Recommended base class for C# Torpedia mods.
///
/// How to use this class:
///   Create a public class in your mod that inherits from TorpediaMod:
///     <code>public sealed class MyMod : TorpediaMod { ... }</code>
///   TorpediaModLoader automatically finds your class, creates an instance of it, applies all
///   <see cref="HarmonyPatch"/> classes in your DLL, and calls <see cref="OnLoad"/> and <see cref="OnGameLoaded"/>.
///
/// C# keywords explained:
///   - "abstract": You cannot do `new TorpediaMod()` directly; you create your own subclass that inherits from it.
///   - "virtual":  Subclasses are allowed (but not forced) to customize a method or property using `override`.
/// </summary>
public abstract class TorpediaMod : ITorpediaMod
{
    /// <summary>
    /// Full runtime context for this mod (metadata, logger, Harmony instance, console command helper).
    /// Populated automatically right before <see cref="OnLoad"/> is called.
    /// </summary>
    public ModContext Context { get; private set; } = null!;

    /// <summary>Shortcut to <c>Context.Mod</c> (your mod's id, name, version, and folder path from mod.toml).</summary>
    public ModMetadata Mod => Context.Mod;

    /// <summary>Shortcut to <c>Context.Log</c> (writes to both ModLoader.log and Torpedia's \ console).</summary>
    public ModLogger Log => Context.Log;

    /// <summary>Shortcut to <c>Context.Harmony</c> (this mod's dedicated Harmony patching instance).</summary>
    public Harmony Harmony => Context.Harmony;

    /// <summary>
    /// When true (the default), TorpediaMod automatically scans your mod's DLL and applies every
    /// class decorated with <see cref="HarmonyPatch"/> right before <see cref="OnLoad"/> runs.
    /// Override this property to return <c>false</c> if you prefer calling <c>Harmony.Patch(...)</c> manually.
    /// </summary>
    protected virtual bool AutoApplyHarmonyPatches => true;

    // Explicit interface implementation: called internally by CodeModDiscovery during Phase 1 boot.
    // Using `void ITorpediaMod.OnLoad(...)` keeps this plumbing method hidden from subclasses so
    // mod authors only see the clean zero-argument `protected override void OnLoad()` below.
    void ITorpediaMod.OnLoad(ModContext context)
    {
        Context = context;
        if (AutoApplyHarmonyPatches)
        {
            context.Harmony.PatchAll(GetType().Assembly);
        }
        OnLoad();
    }

    /// <summary>
    /// Override this to run setup code during early boot (after XML Defs are parsed and Harmony patches
    /// are applied, but before game UI panels and managers finish initializing).
    /// </summary>
    protected virtual void OnLoad()
    {
    }

    /// <summary>
    /// Override this to run setup code at the end of GameBoot.Load(), once all game Defs,
    /// UI panels, prefabs, and GameManager systems are fully initialized and ready to query.
    /// </summary>
    public virtual void OnGameLoaded()
    {
    }
}
