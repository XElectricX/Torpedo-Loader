using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using HarmonyLib;

namespace Torpedia.ModLoader;

/// <summary>
/// Discovers, loads, initializes, and error-isolates C# assemblies inside enabled Torpedia mods.
///
/// Big-picture flow:
///   Torpedia already handles mod.toml validation, dependency checks, load ordering, and the Mods UI.
///   Instead of duplicating that system, we read Torpedia's own GameBoot.Content.Mods list and load
///   any Assemblies\*.dll files found inside those enabled mod folders in two clean phases:
///     Phase 1 (LoadEnabledCodeMods): Early boot on the main thread -> load DLLs, apply Harmony patches, call OnLoad().
///     Phase 2 (NotifyGameLoaded):    End of GameBoot on the main thread -> call OnGameLoaded(), register console commands, update UI badge.
/// </summary>
internal static class CodeModDiscovery
{
    // Guards so each phase executes at most once per game session.
    private static bool _loadedForSession;
    private static bool _notifiedGameLoaded;

    /// <summary>
    /// Phase 1: Runs on the main thread right after Torpedia finishes reading manifests and XML Defs
    /// (at ContentLoaders.BeginLoadAll), before DefRegistrars, UI panels, and managers initialize.
    /// </summary>
    public static void LoadEnabledCodeMods()
    {
        if (_loadedForSession)
            return;
        _loadedForSession = true;

        ModLoaderRegistry.Clear();

        // Read the exact ordered list of enabled, validated mods from Torpedia's GameBoot.Content.Mods.
        List<ModMetadata> activeMods = ReadActiveModsFromGameBoot();
        if (activeMods.Count == 0)
        {
            ModLoaderBootstrap.LogInfo("No active mods reported by GameBoot.Content.Mods.");
            return;
        }

        // Pass 1: Scan all enabled user mods for an Assemblies\ folder containing *.dll files,
        // and register ALL of their folders with StartupHook's assembly resolver BEFORE loading any types.
        // Why two passes? If Mod B depends on a library DLL inside Mod A's Assemblies\ folder,
        // registering all probing paths first ensures .NET can resolve cross-mod references immediately.
        var candidateMods = new List<(ModMetadata Meta, string[] DllFiles)>();
        foreach (ModMetadata meta in activeMods)
        {
            // Skip Torpedia's built-in "core" content pack.
            if (meta.Id.Equals("core", StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.IsNullOrEmpty(meta.AssembliesPath) || !Directory.Exists(meta.AssembliesPath))
                continue;

            // Collect top-level .dll files sorted alphabetically (skipping .NET localization satellite *.resources.dll).
            string[] dlls = Directory.GetFiles(meta.AssembliesPath, "*.dll", SearchOption.TopDirectoryOnly)
                .Where(p => !p.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase))
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (dlls.Length == 0)
                continue;

            candidateMods.Add((meta, dlls));

            // Allow mods to ship optional native C/C++ DLLs in either Native\ or Assemblies\.
            string nativeSubdir = Path.Combine(meta.DirectoryPath, "Native");
            StartupHook.RegisterProbeDirectories(
                managedDir: meta.AssembliesPath,
                nativeDir: Directory.Exists(nativeSubdir) ? nativeSubdir : meta.AssembliesPath);
        }

        if (candidateMods.Count == 0)
        {
            ModLoaderBootstrap.LogInfo(
                $"Scanned {activeMods.Count} active mod(s); none contain C# assemblies under Assemblies/*.dll.",
                forwardToGameLog: true);
            return;
        }

        ModLoaderBootstrap.LogInfo(
            $"Found {candidateMods.Count} enabled mod(s) with Assemblies/*.dll. Initializing in ModManifest load order...",
            forwardToGameLog: true);

        // Pass 2: Load and initialize each mod strictly in ModManifest.toml load order.
        foreach (var (meta, dllFiles) in candidateMods)
        {
            LoadSingleMod(meta, dllFiles);
        }
    }

    /// <summary>
    /// Phase 2: Runs on the main thread at the end of GameBoot.Load() (just prior to ModLoadFailedPopup.OpenIfAny)
    /// so all loaded code mods receive OnGameLoaded() and any failures surface in Torpedia's native popup.
    /// </summary>
    public static void NotifyGameLoaded()
    {
        if (_notifiedGameLoaded)
            return;
        _notifiedGameLoaded = true;

        // Take a snapshot array because if a mod throws inside OnGameLoaded(), HandleModFailure()
        // removes it from ModLoaderRegistry.LoadedMods while we iterate.
        LoadedCodeMod[] snapshot = ModLoaderRegistry.LoadedMods.ToArray();
        foreach (LoadedCodeMod mod in snapshot)
        {
            try
            {
                foreach (ITorpediaMod entrypoint in mod.Entrypoints)
                {
                    entrypoint.OnGameLoaded();
                }
            }
            catch (Exception ex)
            {
                HandleModFailure(mod.Metadata, mod.Harmony, "OnGameLoaded", ex, removeFromLoaded: true);
            }
        }

        // Now that all mods are initialized (and any broken ones rolled back), register the 'codemods'
        // console command and flush any custom console commands queued by healthy mods.
        ConsoleCommandBridge.RegisterBuiltInCommandsAndFlushPending();
        UpdateMainMenuVersionBadge();
    }

    /// <summary>
    /// Loads all managed DLLs for one mod, instantiates any ITorpediaMod / TorpediaMod entrypoint classes,
    /// and runs OnLoad(ModContext) inside an error-isolated try/catch block.
    /// </summary>
    private static void LoadSingleMod(ModMetadata meta, string[] dllFiles)
    {
        // Give each mod its own unique Harmony ID so we can cleanly roll back ONLY this mod's patches if it crashes.
        string harmonyId = $"torpedia.mod.{meta.Id}";
        var harmony = new Harmony(harmonyId);
        var logger = new ModLogger(meta.Id);
        var loadedAssemblies = new List<Assembly>();
        var entrypoints = new List<ITorpediaMod>();

        try
        {
            // Step 1: Load each managed .NET DLL into the default AssemblyLoadContext (shared with Torpedia.dll).
            foreach (string dllPath in dllFiles)
            {
                if (!IsManagedAssembly(dllPath))
                {
                    ModLoaderBootstrap.LogInfo(
                        $"Skipping non-managed native binary '{Path.GetFileName(dllPath)}' in mod '{meta.Id}'.");
                    continue;
                }

                Assembly asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(dllPath));
                loadedAssemblies.Add(asm);
            }

            // Step 2: Scan each loaded assembly for concrete classes implementing ITorpediaMod (including TorpediaMod subclasses).
            foreach (Assembly asm in loadedAssemblies)
            {
                foreach (Type type in GetLoadableTypes(asm)
                             .Where(IsModEntrypointType)
                             .OrderBy(t => t.FullName, StringComparer.Ordinal))
                {
                    // Create an instance via its parameterless constructor (equivalent to `new MyMod()`).
                    if (Activator.CreateInstance(type) is not ITorpediaMod instance)
                        continue;

                    var context = new ModContext(meta, logger, harmony, asm);
                    instance.OnLoad(context);
                    entrypoints.Add(instance);
                }
            }

            // Note: A mod with 0 entrypoints is still valid — it may be a shared C# helper library mod!
            var loadedRecord = new LoadedCodeMod(meta, harmony, loadedAssemblies, entrypoints);
            ModLoaderRegistry.AddLoaded(loadedRecord);

            ModLoaderBootstrap.LogInfo(
                $"Loaded code mod '{meta.Id}' v{meta.Version} ('{meta.Name}'): " +
                $"{loadedAssemblies.Count} {(loadedAssemblies.Count == 1 ? "assembly" : "assemblies")}, " +
                $"{entrypoints.Count} entrypoint(s), " +
                $"{loadedRecord.GetPatchedMethodCount()} Harmony patch(es).",
                forwardToGameLog: true);
        }
        catch (Exception ex)
        {
            // Activator.CreateInstance wraps constructor exceptions inside TargetInvocationException;
            // unwrap it so logs and the popup show the real underlying error.
            Exception rootEx = ex is TargetInvocationException tie && tie.InnerException != null
                ? tie.InnerException
                : ex;

            HandleModFailure(meta, harmony, "OnLoad", rootEx, removeFromLoaded: false);
        }
    }

    /// <summary>
    /// Isolates a crashing mod so the rest of Torpedia and all other mods keep running normally:
    /// logs the error, rolls back all Harmony patches from this mod, removes its console commands,
    /// and reports the failure to Torpedia's built-in "Mods Failed to Load" popup.
    /// </summary>
    private static void HandleModFailure(
        ModMetadata meta,
        Harmony harmony,
        string stage,
        Exception ex,
        bool removeFromLoaded)
    {
        ModLoaderBootstrap.LogError(
            $"Code mod '{meta.Id}' ('{meta.Name}' v{meta.Version}) failed during {stage} and was disabled: {ex}",
            forwardToGameLog: true);

        // Undo any Harmony patches this mod had already applied before throwing.
        try
        {
            harmony.UnpatchAll(harmony.Id);
        }
        catch (Exception unpatchEx)
        {
            ModLoaderBootstrap.LogError($"Failed while rolling back Harmony patches for '{meta.Id}': {unpatchEx}");
        }

        // Remove any custom console commands queued or registered by this mod.
        ConsoleCommandBridge.UnregisterMod(meta.Id);

        if (removeFromLoaded)
            ModLoaderRegistry.RemoveLoaded(meta.Id);

        var failed = new FailedCodeMod(meta, stage, ex);
        ModLoaderRegistry.AddFailed(failed);
        TryAppendNativeGameModFailure(failed);
    }

    /// <summary>
    /// Constructs Torpedia's own Torpedia.ModSystem.ModFailure object via reflection and adds it to
    /// GameBoot.ModLoad.Failures so the game's native "Mods Failed to Load" popup and Mods menu tooltip display it.
    /// </summary>
    private static void TryAppendNativeGameModFailure(FailedCodeMod failed)
    {
        try
        {
            Type? gameBootType = AccessTools.TypeByName("Torpedia.App.GameBoot");
            object? modLoad = gameBootType != null
                ? AccessTools.PropertyGetter(gameBootType, "ModLoad")?.Invoke(null, null)
                : null;
            if (modLoad == null)
                return;

            object? failuresObj = AccessTools.PropertyGetter(modLoad.GetType(), "Failures")?.Invoke(modLoad, null);
            if (failuresObj is not IList failuresList)
                return;

            Type? failureType = AccessTools.TypeByName("Torpedia.ModSystem.ModFailure");
            Type? kindType = AccessTools.TypeByName("Torpedia.ModSystem.ModFailureKind");
            Type? defLoadErrorType = AccessTools.TypeByName("Torpedia.ModSystem.DefLoadError");
            if (failureType == null || kindType == null || defLoadErrorType == null)
                return;

            // ModFailureKind.OwnErrors has underlying byte value 0.
            object ownErrorsKind = Enum.ToObject(kindType, (byte)0);

            // Create an empty List<DefLoadError> (since this is a C# error rather than an XML Def line error).
            Type errorListType = typeof(List<>).MakeGenericType(defLoadErrorType);
            object emptyErrors = Activator.CreateInstance(errorListType)!;

            object nativeFailure = Activator.CreateInstance(
                failureType,
                failed.Metadata.Id,
                failed.Metadata.Name,
                ownErrorsKind,
                failed.Reason,
                emptyErrors)!;

            failuresList.Add(nativeFailure);
        }
        catch (Exception ex)
        {
            ModLoaderBootstrap.LogError($"Could not append native ModFailure for '{failed.Metadata.Id}': {ex}");
        }
    }

    /// <summary>
    /// Appends a compact status badge (e.g. "[Torpedo Loader v1 | 1 code mod]") to the version string
    /// displayed in the corner of Torpedia's Main Menu.
    /// </summary>
    private static void UpdateMainMenuVersionBadge()
    {
        try
        {
            Type? mainMenuType = AccessTools.TypeByName("Torpedia.Ui.MainMenuUi");
            FieldInfo? versionTextField = mainMenuType != null
                ? AccessTools.Field(mainMenuType, "VersionText")
                : null;

            if (versionTextField == null)
                return;

            string currentText = (versionTextField.GetValue(null) as string) ?? string.Empty;

            // Strip any previous badge if UpdateMainMenuVersionBadge is ever called more than once.
            int idx = currentText.IndexOf(" [Torpedo Loader", StringComparison.Ordinal);
            if (idx < 0)
                idx = currentText.IndexOf(" [ModLoader", StringComparison.Ordinal);
            if (idx >= 0)
                currentText = currentText.Substring(0, idx);

            int loadedCount = ModLoaderRegistry.LoadedMods.Count;
            int failedCount = ModLoaderRegistry.FailedMods.Count;

            string details = loadedCount > 0 && failedCount > 0
                ? $" | {loadedCount} code mod(s), {failedCount} failed"
                : loadedCount > 0
                    ? $" | {loadedCount} code mod{(loadedCount == 1 ? "" : "s")}"
                    : failedCount > 0
                        ? $" | {failedCount} code mod{(failedCount == 1 ? "" : "s")} failed"
                        : string.Empty;

            string updated = $"{currentText} [Torpedo Loader v{ModLoaderBootstrap.LoaderVersion}{details}]";
            versionTextField.SetValue(null, updated);
            ModLoaderBootstrap.LogInfo($"Updated MainMenuUi.VersionText -> '{updated}'", forwardToGameLog: true);
        }
        catch (Exception ex)
        {
            ModLoaderBootstrap.LogError($"Failed updating MainMenuUi.VersionText: {ex}");
        }
    }

    /// <summary>
    /// Reads Torpedia's GameBoot.Content.Mods list via reflection and wraps each Mod into our clean ModMetadata type.
    /// </summary>
    private static List<ModMetadata> ReadActiveModsFromGameBoot()
    {
        var list = new List<ModMetadata>();
        try
        {
            Type? gameBootType = AccessTools.TypeByName("Torpedia.App.GameBoot");
            object? contentLib = gameBootType != null
                ? AccessTools.PropertyGetter(gameBootType, "Content")?.Invoke(null, null)
                : null;

            if (contentLib == null)
                return list;

            if (AccessTools.PropertyGetter(contentLib.GetType(), "Mods")?.Invoke(contentLib, null) is not IEnumerable mods)
                return list;

            foreach (object? mod in mods)
            {
                if (mod == null) continue;
                Type modType = mod.GetType();
                string id = (AccessTools.Field(modType, "Id")?.GetValue(mod) as string) ?? string.Empty;
                if (string.IsNullOrEmpty(id)) continue;

                string name = (AccessTools.Field(modType, "Name")?.GetValue(mod) as string) ?? id;
                string version = (AccessTools.Field(modType, "Version")?.GetValue(mod) as string) ?? "0.0.0";
                string? author = AccessTools.Field(modType, "Author")?.GetValue(mod) as string;
                string? desc = AccessTools.Field(modType, "Description")?.GetValue(mod) as string;
                string dir = (AccessTools.Field(modType, "DirectoryPath")?.GetValue(mod) as string) ?? string.Empty;

                list.Add(new ModMetadata(id, name, version, author, desc, dir));
            }
        }
        catch (Exception ex)
        {
            ModLoaderBootstrap.LogError($"Failed reading GameBoot.Content.Mods: {ex}", forwardToGameLog: true);
        }
        return list;
    }

    /// <summary>
    /// Returns true if a type is a non-abstract, non-generic class implementing ITorpediaMod
    /// with a public parameterless constructor (so we can instantiate it automatically).
    /// </summary>
    private static bool IsModEntrypointType(Type type)
    {
        return type is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false }
               && typeof(ITorpediaMod).IsAssignableFrom(type)
               && type.GetConstructor(Type.EmptyTypes) != null;
    }

    /// <summary>
    /// Calls Assembly.GetTypes() and unwraps ReflectionTypeLoadException so missing-dependency errors
    /// report the specific underlying LoaderException instead of a generic wrapper message.
    /// </summary>
    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            if (ex.LoaderExceptions != null)
            {
                foreach (Exception? loaderEx in ex.LoaderExceptions)
                {
                    if (loaderEx != null)
                        throw loaderEx;
                }
            }
            throw;
        }
    }

    /// <summary>
    /// Fast Windows PE (Portable Executable) header check that distinguishes .NET managed DLLs
    /// from native C/C++ DLLs without triggering a BadImageFormatException.
    ///
    /// Every .NET DLL is a standard Windows PE file whose DataDirectory[14] (COM/CLI Descriptor)
    /// has a non-zero RVA and size. Native C/C++ DLLs have zeros in DataDirectory[14].
    /// </summary>
    private static bool IsManagedAssembly(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 0x100) return false;
            using var br = new BinaryReader(fs);

            // Every Windows PE file starts with the 2-byte DOS magic "MZ" (0x5A4D little-endian).
            if (br.ReadUInt16() != 0x5A4D)
                return false;

            // Byte offset 0x3C stores the file offset of the "PE\0\0" header.
            fs.Position = 0x3C;
            uint peOffset = br.ReadUInt32();
            if (peOffset + 24 + 96 + 14 * 8 + 8 > fs.Length)
                return false;

            fs.Position = peOffset;
            if (br.ReadUInt32() != 0x00004550) // "PE\0\0"
                return false;

            // Optional header starts 24 bytes after "PE\0\0". Magic 0x010B = 32-bit (PE32), 0x020B = 64-bit (PE32+).
            fs.Position = peOffset + 24;
            ushort optMagic = br.ReadUInt16();
            int dataDirOffset = optMagic switch
            {
                0x010B => (int)peOffset + 24 + 96,  // PE32 DataDirectory table offset
                0x020B => (int)peOffset + 24 + 112, // PE32+ DataDirectory table offset
                _ => -1,
            };
            if (dataDirOffset < 0 || dataDirOffset + 14 * 8 + 8 > fs.Length)
                return false;

            // Entry #14 (8 bytes each: 4-byte RVA + 4-byte Size) is the .NET CLI metadata header.
            fs.Position = dataDirOffset + 14 * 8;
            uint cliRva = br.ReadUInt32();
            uint cliSize = br.ReadUInt32();
            return cliRva != 0 && cliSize != 0;
        }
        catch
        {
            return false;
        }
    }
}
