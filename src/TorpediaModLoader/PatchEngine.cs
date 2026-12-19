using System;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace Torpedia.ModLoader;

/// <summary>
/// Installs the mod loader's own Harmony hooks into Torpedia's startup and console methods.
///
/// How Harmony works (for developers new to C# modding):
///   Harmony lets us attach small C# methods to existing game methods at runtime without modifying
///   Torpedia.exe on disk:
///     - A "Prefix" runs right BEFORE the original game method.
///     - A "Postfix" runs right AFTER the original game method finishes.
///   Here we hook 5 specific points in Torpedia's lifecycle so we know when logging is ready,
///   when mods are discovered, when GameBoot finishes, and when console commands like 'version' run.
/// </summary>
internal static class PatchEngine
{
    // Unique identifier for the mod loader's own Harmony patches (user mods each get "torpedia.mod.<id>").
    public const string HarmonyId = "com.torpedia.modloader";
    private static Harmony? _harmony;

    /// <summary>
    /// Registers all 5 core lifecycle patches before Torpedia's Program.Main() starts.
    /// </summary>
    public static void ApplyCorePatches()
    {
        Assembly harmonyAsm = typeof(Harmony).Assembly;
        Version? harmonyVer = harmonyAsm.GetName().Version;
        ModLoaderBootstrap.LogInfo($"Initializing Harmony ({harmonyVer}) with ID '{HarmonyId}'...");

        _harmony = new Harmony(HarmonyId);

        // Hook 1: CrashHandler.Initialize() [Postfix]
        // Runs near the very start of Program.Main() and initializes Torpedia's log files and \ console.
        // Once this finishes, forwarding logs to Brutal.Logging works.
        PatchMethod(
            "Torpedia.App.CrashHandler:Initialize",
            postfix: nameof(OnCrashHandlerInitialized));

        // Hook 2: ContentLoaders.BeginLoadAll() [Prefix]
        // Runs on the MAIN THREAD right after Torpedia finishes reading ModManifest.toml and parsing XML Defs,
        // BEFORE DefRegistrars, UI panels, and GameManager systems initialize.
        // This is where we load enabled C# mod DLLs and invoke each mod's OnLoad(ModContext).
        PatchMethod(
            "Torpedia.ModSystem.ContentLoaders:BeginLoadAll",
            prefix: nameof(OnBeforeContentLoadersBegin));

        // Hook 3: ModLoadFailedPopup.OpenIfAny(...) [Prefix]
        // Runs on the MAIN THREAD at the very end of GameBoot.Load(), right after MainMenuUi.VersionText
        // is set and right BEFORE Torpedia checks GameBoot.ModLoad.Failures to show the failure popup.
        // This lets us invoke OnGameLoaded(), register console commands, and surface any C# mod crashes in the popup.
        PatchMethod(
            "Torpedia.Ui.ModLoadFailedPopup:OpenIfAny",
            prefix: nameof(OnBeforeModLoadFailedPopup));

        // Hook 4: GameCommands.Version() [Postfix] (private static method)
        // Extends the built-in 'version' console command to also print ModLoader and code-mod counts.
        PatchMethod(
            "Torpedia.Commands.GameCommands:Version",
            postfix: nameof(OnVersionCommandExecuted));

        // Hook 5: GameCommands.ModInfo(string mod) [Postfix] (private static method)
        // Extends 'modinfo <mod_id>' to append C# assembly, entrypoint, and Harmony patch details.
        PatchMethod(
            "Torpedia.Commands.GameCommands:ModInfo",
            postfix: nameof(OnModInfoCommandExecuted));
    }

    /// <summary>
    /// Helper that looks up a game method by "Namespace.Type:MethodName" using Harmony's AccessTools
    /// (which finds public, internal, AND private methods via reflection) and attaches a Prefix and/or Postfix.
    /// </summary>
    private static void PatchMethod(string targetColonName, string? prefix = null, string? postfix = null)
    {
        MethodInfo? target = AccessTools.Method(targetColonName);
        if (target == null)
        {
            ModLoaderBootstrap.LogError($"Could not locate method '{targetColonName}' for patching.");
            return;
        }

        HarmonyMethod? prefixHm = prefix != null
            ? new HarmonyMethod(typeof(PatchEngine), prefix)
            : null;
        HarmonyMethod? postfixHm = postfix != null
            ? new HarmonyMethod(typeof(PatchEngine), postfix)
            : null;

        _harmony!.Patch(target, prefix: prefixHm, postfix: postfixHm);
        ModLoaderBootstrap.LogInfo($"Patched {targetColonName} (prefix={prefix ?? "none"}, postfix={postfix ?? "none"}).");
    }

    /// <summary>
    /// Postfix for Torpedia.App.CrashHandler.Initialize().
    /// Torpedia's log pipeline is now active, so we announce the loader in the game log.
    /// </summary>
    private static void OnCrashHandlerInitialized()
    {
        ModLoaderBootstrap.LogInfo(
            $"Torpedo Loader v{ModLoaderBootstrap.LoaderVersion} active on .NET {Environment.Version} " +
            $"(Harmony {typeof(Harmony).Assembly.GetName().Version}).",
            forwardToGameLog: true);

        ApplyOptionalTestPathOverrides();
    }

    /// <summary>
    /// Optional helper used only by automated test scripts (such as tools/test_stage2.py).
    /// When TORPEDIA_TEST_MODS_PATH or TORPEDIA_TEST_MANIFEST_PATH is set in the environment,
    /// this redirects Torpedia's static Paths.Mods / Paths.ModManifest fields to a temporary test folder
    /// so automated tests never touch your real Documents\My Games\Torpedia\Mods folder.
    /// </summary>
    private static void ApplyOptionalTestPathOverrides()
    {
        string? testModsDir = Environment.GetEnvironmentVariable("TORPEDIA_TEST_MODS_PATH");
        string? testManifestPath = Environment.GetEnvironmentVariable("TORPEDIA_TEST_MANIFEST_PATH");
        if (string.IsNullOrWhiteSpace(testModsDir) && string.IsNullOrWhiteSpace(testManifestPath))
            return;

        try
        {
            // "+" in "Torpedia.Defines+Paths" is .NET's naming convention for a nested class (Paths inside Defines).
            Type? pathsType = AccessTools.TypeByName("Torpedia.Defines+Paths");
            if (pathsType == null)
                return;

            if (!string.IsNullOrWhiteSpace(testModsDir))
            {
                string fullMods = Path.GetFullPath(testModsDir);
                Directory.CreateDirectory(fullMods);
                AccessTools.Field(pathsType, "Mods")?.SetValue(null, fullMods);
                ModLoaderBootstrap.LogInfo($"Applied TORPEDIA_TEST_MODS_PATH -> '{fullMods}'", forwardToGameLog: true);
            }

            if (!string.IsNullOrWhiteSpace(testManifestPath))
            {
                string fullManifest = Path.GetFullPath(testManifestPath);
                string? parent = Path.GetDirectoryName(fullManifest);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);
                AccessTools.Field(pathsType, "ModManifest")?.SetValue(null, fullManifest);
                ModLoaderBootstrap.LogInfo($"Applied TORPEDIA_TEST_MANIFEST_PATH -> '{fullManifest}'", forwardToGameLog: true);
            }
        }
        catch (Exception ex)
        {
            ModLoaderBootstrap.LogError($"Failed applying test path overrides: {ex}", forwardToGameLog: true);
        }
    }

    /// <summary>
    /// Prefix for Torpedia.ModSystem.ContentLoaders.BeginLoadAll().
    /// Triggers Phase 1 of code-mod loading (discovering Assemblies\*.dll and calling OnLoad).
    /// </summary>
    private static void OnBeforeContentLoadersBegin()
    {
        try
        {
            CodeModDiscovery.LoadEnabledCodeMods();
        }
        catch (Exception ex)
        {
            ModLoaderBootstrap.LogError($"Unexpected error in LoadEnabledCodeMods: {ex}", forwardToGameLog: true);
        }
    }

    /// <summary>
    /// Prefix for Torpedia.Ui.ModLoadFailedPopup.OpenIfAny(...).
    /// Triggers Phase 2 of code-mod loading (OnGameLoaded, console commands, and Main Menu version badge).
    /// </summary>
    private static void OnBeforeModLoadFailedPopup()
    {
        try
        {
            // Only run once GameBoot has actually finished setting GameBoot.Loaded = true.
            Type? gameBootType = AccessTools.TypeByName("Torpedia.App.GameBoot");
            bool isBootLoaded = gameBootType != null &&
                                (AccessTools.PropertyGetter(gameBootType, "Loaded")?.Invoke(null, null) as bool? == true);

            if (!isBootLoaded)
                return;

            // GameBoot.Load passes the mutable GameBoot.ModLoad.Failures list directly to OpenIfAny().
            // Any ModFailure we append during NotifyGameLoaded() is therefore picked up in-place by the popup.
            CodeModDiscovery.NotifyGameLoaded();
        }
        catch (Exception ex)
        {
            ModLoaderBootstrap.LogError($"Unexpected error in OnBeforeModLoadFailedPopup: {ex}", forwardToGameLog: true);
        }
    }

    /// <summary>
    /// Postfix for Torpedia.Commands.GameCommands.Version().
    /// Appends ModLoader status right below Torpedia's own version output in the \ console.
    /// </summary>
    private static void OnVersionCommandExecuted()
    {
        int loadedCount = ModLoaderRegistry.LoadedMods.Count;
        int failedCount = ModLoaderRegistry.FailedMods.Count;
        ModLoaderBootstrap.LogInfo(
            $"Torpedo Loader v{ModLoaderBootstrap.LoaderVersion} (Harmony {typeof(Harmony).Assembly.GetName().Version}) - " +
            $"{loadedCount} code mod(s) loaded, {failedCount} failed.",
            forwardToGameLog: true);
    }

    /// <summary>
    /// Postfix for Torpedia.Commands.GameCommands.ModInfo(string mod).
    /// Notice the parameter name "mod" matches the exact parameter name in Torpedia's ModInfo(string mod) —
    /// Harmony automatically passes the original argument value into our Postfix by matching parameter names!
    /// </summary>
    private static void OnModInfoCommandExecuted(string mod)
    {
        if (string.IsNullOrWhiteSpace(mod))
            return;

        if (ModLoaderRegistry.TryGetLoadedMod(mod, out LoadedCodeMod? loaded) && loaded != null)
        {
            string asmNames = string.Join(", ", loaded.Assemblies.Select(a => a.GetName().Name));
            string epNames = loaded.Entrypoints.Count > 0
                ? string.Join(", ", loaded.Entrypoints.Select(e => e.GetType().FullName))
                : "(library only)";
            ModLoaderBootstrap.LogInfo(
                $"mod '{loaded.Metadata.Name}' code-loader: status=LOADED assemblies=[{asmNames}] " +
                $"entrypoints=[{epNames}] harmonyPatches={loaded.GetPatchedMethodCount()}",
                forwardToGameLog: true);
        }
        else if (ModLoaderRegistry.TryGetFailedMod(mod, out FailedCodeMod? failed) && failed != null)
        {
            ModLoaderBootstrap.LogError(
                $"mod '{failed.Metadata.Name}' code-loader: status=FAILED reason=\"{failed.Reason}\"",
                forwardToGameLog: true);
        }
    }
}
