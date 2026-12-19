using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Brutal.ImGuiApi.Abstractions;
using HarmonyLib;

// Allows the tiny in-memory dynamic assembly we emit for mod console commands to call
// ConsoleCommandBridge's internal dispatch methods safely without exposing them in the public SDK.
[assembly: InternalsVisibleTo("TorpediaModLoader.DynamicCommands")]

namespace Torpedia.ModLoader;

/// <summary>
/// Bridges built-in ModLoader commands ('codemods') and mod-registered commands into Torpedia's
/// in-game \ developer console (TerminalInterface &amp; TerminalHelp).
///
/// Why this bridge exists:
///   Torpedia's console engine requires every registered command method to be decorated with a
///   [TerminalAction("name", "description")] attribute. To save mod authors from having to reference
///   Brutal.ImGui.Abstractions.dll and declare static attributed methods, this class dynamically
///   generates a tiny attributed wrapper method on the fly for any C# lambda passed to
///   ModContext.RegisterConsoleCommand(...).
/// </summary>
internal static class ConsoleCommandBridge
{
    private sealed record PendingCommand(
        string ModId,
        string CommandName,
        string Description,
        string ArgsHelp,
        Delegate Callback);

    private static readonly object Sync = new();

    // Commands registered during OnLoad() wait here until GameBoot finishes and we flush them in one pass.
    private static readonly List<PendingCommand> Pending = new();

    // Torpedia's TerminalHelp tracks command ownership by an arbitrary object token so a mod's
    // commands can all be cleanly unregistered at once if that mod fails during initialization.
    private static readonly Dictionary<string, object> ModOwners = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object BuiltInOwner = new();

    // Maps each generated dynamic wrapper ID back to the mod's actual C# delegate.
    private static readonly Dictionary<int, PendingCommand> CallbackTable = new();
    private static int _nextCallbackId;

    // Lazily created in-memory dynamic module used to emit [TerminalAction]-decorated static methods.
    private static ModuleBuilder? _dynamicModule;
    private static bool _terminalReady;

    /// <summary>
    /// Called by generated wrapper methods for zero-argument commands (Action).
    /// Wrapped in try/catch so a buggy mod command prints an error instead of crashing the game.
    /// </summary>
    public static void DispatchCallbackNoArgs(int id)
    {
        PendingCommand? item;
        lock (Sync)
        {
            CallbackTable.TryGetValue(id, out item);
        }
        if (item?.Callback is Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                ModLoaderBootstrap.LogError(
                    $"Unhandled exception in console command '{item.CommandName}' (mod '{item.ModId}'): {ex}",
                    forwardToGameLog: true);
            }
        }
    }

    /// <summary>
    /// Called by generated wrapper methods for single-string-argument commands (Action&lt;string&gt;).
    /// </summary>
    public static void DispatchCallbackStringArg(int id, string arg)
    {
        PendingCommand? item;
        lock (Sync)
        {
            CallbackTable.TryGetValue(id, out item);
        }
        if (item?.Callback is Action<string> action)
        {
            try
            {
                action(arg ?? string.Empty);
            }
            catch (Exception ex)
            {
                ModLoaderBootstrap.LogError(
                    $"Unhandled exception in console command '{item.CommandName}' (mod '{item.ModId}'): {ex}",
                    forwardToGameLog: true);
            }
        }
    }

    /// <summary>
    /// Queues a command if called during early OnLoad(), or registers it immediately if GameBoot has finished.
    /// </summary>
    public static void EnqueueOrRegister(
        string modId,
        string commandName,
        string description,
        string argsHelp,
        Delegate callback)
    {
        var item = new PendingCommand(modId, commandName, description, argsHelp, callback);
        bool flushNow;
        lock (Sync)
        {
            flushNow = _terminalReady;
            if (!flushNow)
                Pending.Add(item);
        }

        if (flushNow)
            TryRegisterSingle(item);
    }

    /// <summary>
    /// Registers the loader's built-in 'codemods' command and flushes all commands queued by loaded mods.
    /// </summary>
    public static void RegisterBuiltInCommandsAndFlushPending()
    {
        PendingCommand[] toFlush;
        lock (Sync)
        {
            _terminalReady = true;
            toFlush = Pending.ToArray();
            Pending.Clear();
        }

        try
        {
            object? terminal = GetTerminalInstance();
            MethodInfo? registerHelp = GetTerminalHelpRegisterMethod();
            if (terminal != null && registerHelp != null)
            {
                Action codeModsDelegate = ListCodeModsCommand;
                registerHelp.Invoke(null, new object[] { terminal, codeModsDelegate, BuiltInOwner, string.Empty });
                ModLoaderBootstrap.LogInfo("Registered in-game console command 'codemods'.");
            }
        }
        catch (Exception ex)
        {
            ModLoaderBootstrap.LogError($"Failed to register built-in 'codemods' console command: {ex}");
        }

        foreach (PendingCommand item in toFlush)
        {
            TryRegisterSingle(item);
        }
    }

    /// <summary>
    /// Removes all pending or already-registered console commands belonging to a mod (used when a mod fails).
    /// </summary>
    public static void UnregisterMod(string modId)
    {
        object? owner = null;
        lock (Sync)
        {
            Pending.RemoveAll(p => p.ModId.Equals(modId, StringComparison.OrdinalIgnoreCase));
            if (ModOwners.TryGetValue(modId, out owner))
                ModOwners.Remove(modId);
        }

        if (owner != null)
        {
            try
            {
                object? terminal = GetTerminalInstance();
                Type? helpType = AccessTools.TypeByName("Torpedia.Commands.TerminalHelp");
                MethodInfo? unreg = helpType != null ? AccessTools.Method(helpType, "Unregister") : null;
                if (terminal != null && unreg != null)
                    unreg.Invoke(null, new object[] { terminal, owner });
            }
            catch
            {
                // Best-effort cleanup
            }
        }
    }

    /// <summary>
    /// Implementation of the built-in 'codemods' in-game console command.
    /// </summary>
    [TerminalAction("codemods", "List loaded and failed C# code mods", ArgParseMode.Default)]
    private static void ListCodeModsCommand()
    {
        var loaded = ModLoaderRegistry.LoadedMods;
        var failed = ModLoaderRegistry.FailedMods;

        ModLoaderBootstrap.LogInfo(
            $"Code mods summary: {loaded.Count} loaded, {failed.Count} failed.",
            forwardToGameLog: true);

        for (int i = 0; i < loaded.Count; i++)
        {
            LoadedCodeMod mod = loaded[i];
            ModLoaderBootstrap.LogInfo(
                $"  [{i + 1}] {mod.Metadata.Id} v{mod.Metadata.Version} ('{mod.Metadata.Name}') - " +
                $"assemblies={mod.Assemblies.Count}, entrypoints={mod.Entrypoints.Count}, harmonyPatches={mod.GetPatchedMethodCount()}",
                forwardToGameLog: true);
        }

        for (int i = 0; i < failed.Count; i++)
        {
            FailedCodeMod fail = failed[i];
            ModLoaderBootstrap.LogError(
                $"  [FAILED {i + 1}] {fail.Metadata.Id} v{fail.Metadata.Version} ('{fail.Metadata.Name}') - {fail.Reason}",
                forwardToGameLog: true);
        }
    }

    private static void TryRegisterSingle(PendingCommand item)
    {
        try
        {
            object? terminal = GetTerminalInstance();
            MethodInfo? registerHelp = GetTerminalHelpRegisterMethod();
            if (terminal == null || registerHelp == null)
                return;

            object owner;
            lock (Sync)
            {
                if (!ModOwners.TryGetValue(item.ModId, out owner!))
                {
                    owner = new object();
                    ModOwners[item.ModId] = owner;
                }
            }

            Delegate wrapped = BuildAttributedCommandDelegate(item);
            registerHelp.Invoke(null, new object[] { terminal, wrapped, owner, item.ArgsHelp });
            ModLoaderBootstrap.LogInfo(
                $"Registered console command '{item.CommandName}' for mod '{item.ModId}'.");
        }
        catch (Exception ex)
        {
            ModLoaderBootstrap.LogError(
                $"Failed to register console command '{item.CommandName}' for mod '{item.ModId}': {ex}",
                forwardToGameLog: true);
        }
    }

    /// <summary>
    /// Dynamically emits a tiny static class and method decorated with [TerminalAction(commandName, description)]
    /// that forwards straight to DispatchCallbackNoArgs(id) or DispatchCallbackStringArg(id, args).
    /// </summary>
    private static Delegate BuildAttributedCommandDelegate(PendingCommand item)
    {
        // If the mod author's method already has [TerminalAction], we can register it directly without wrapping.
        if (item.Callback.Method.GetCustomAttribute<TerminalActionAttribute>() != null)
            return item.Callback;

        bool hasStringArg = item.Callback is Action<string>;
        int callbackId;
        ModuleBuilder modBuilder;

        lock (Sync)
        {
            callbackId = ++_nextCallbackId;
            CallbackTable[callbackId] = item;
            if (_dynamicModule == null)
            {
                var asmName = new AssemblyName("TorpediaModLoader.DynamicCommands");
                AssemblyBuilder asmBuilder = AssemblyBuilder.DefineDynamicAssembly(asmName, AssemblyBuilderAccess.Run);
                _dynamicModule = asmBuilder.DefineDynamicModule("MainModule");
            }
            modBuilder = _dynamicModule;
        }

        // Define a generated static class: `public static class CmdWrapper_<id>`
        TypeBuilder tb = modBuilder.DefineType(
            $"CmdWrapper_{callbackId}",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);

        // Define `public static void Invoke_<id>()` or `public static void Invoke_<id>(string args)`
        Type[] paramTypes = hasStringArg ? new[] { typeof(string) } : Type.EmptyTypes;
        MethodBuilder mb = tb.DefineMethod(
            $"Invoke_{callbackId}",
            MethodAttributes.Public | MethodAttributes.Static,
            typeof(void),
            paramTypes);

        if (hasStringArg)
            mb.DefineParameter(1, ParameterAttributes.None, "args");

        // Attach [TerminalAction(commandName, description, parseMode)] to the generated method.
        // ArgParseMode.Unparsed passes everything typed after the command name as a single string.
        ConstructorInfo attrCtor = typeof(TerminalActionAttribute).GetConstructor(
            new[] { typeof(string), typeof(string), typeof(ArgParseMode) })!;

        ArgParseMode parseMode = hasStringArg ? ArgParseMode.Unparsed : ArgParseMode.Default;
        var attrBuilder = new CustomAttributeBuilder(
            attrCtor,
            new object[] { item.CommandName, item.Description, parseMode });
        mb.SetCustomAttribute(attrBuilder);

        // Emit IL instructions equivalent to:
        //   ConsoleCommandBridge.DispatchCallbackNoArgs(callbackId);
        // or:
        //   ConsoleCommandBridge.DispatchCallbackStringArg(callbackId, args);
        ILGenerator il = mb.GetILGenerator();
        il.Emit(OpCodes.Ldc_I4, callbackId);
        if (hasStringArg)
        {
            il.Emit(OpCodes.Ldarg_0);
            MethodInfo target = typeof(ConsoleCommandBridge).GetMethod(
                nameof(DispatchCallbackStringArg),
                BindingFlags.Public | BindingFlags.Static)!;
            il.Emit(OpCodes.Call, target);
        }
        else
        {
            MethodInfo target = typeof(ConsoleCommandBridge).GetMethod(
                nameof(DispatchCallbackNoArgs),
                BindingFlags.Public | BindingFlags.Static)!;
            il.Emit(OpCodes.Call, target);
        }
        il.Emit(OpCodes.Ret);

        Type createdType = tb.CreateType()!;
        MethodInfo createdMethod = createdType.GetMethod($"Invoke_{callbackId}", BindingFlags.Public | BindingFlags.Static)!;
        return hasStringArg
            ? createdMethod.CreateDelegate(typeof(Action<string>))
            : createdMethod.CreateDelegate(typeof(Action));
    }

    private static object? GetTerminalInstance()
    {
        Type? consoleType = AccessTools.TypeByName("Torpedia.App.GameConsole");
        return consoleType != null
            ? AccessTools.PropertyGetter(consoleType, "Terminal")?.Invoke(null, null)
            : null;
    }

    private static MethodInfo? GetTerminalHelpRegisterMethod()
    {
        Type? helpType = AccessTools.TypeByName("Torpedia.Commands.TerminalHelp");
        return helpType != null
            ? AccessTools.Method(helpType, "Register", new[] { typeof(TerminalInterface), typeof(Delegate), typeof(object), typeof(string) })
            : null;
    }
}
