using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

/// <summary>
/// The very first piece of mod loader code that runs when Torpedia starts.
///
/// How this works (for developers new to .NET):
///   The .NET runtime has a built-in feature called "Startup Hooks". When the environment variable
///   DOTNET_STARTUP_HOOKS points to a .dll file (set by TorpediaModded.exe), .NET automatically
///   loads that DLL and calls StartupHook.Initialize() BEFORE the game's own Program.Main() runs.
///
/// .NET requires two strict rules for this class:
///   1. It MUST NOT be inside a namespace (it lives in the "global" namespace).
///   2. It MUST have a method with the exact signature: public static void Initialize().
/// </summary>
public static class StartupHook
{
    // Used with Interlocked.Exchange to guarantee Initialize() runs at most once, even if called concurrently.
    private static int _initialized;

    // The folder containing TorpediaModLoader.dll (normally <GameDir>\ModLoader\).
    private static string _loaderDir = string.Empty;

    // Thread-safety lock protecting the two directory lists below.
    private static readonly object ProbeLock = new();

    // Folders where .NET should search when a mod references another managed C# .dll (e.g. 0Harmony.dll or another mod's DLL).
    private static readonly List<string> ManagedProbeDirs = new();

    // Folders where .NET should search when a mod loads a native C/C++ .dll via P/Invoke ([DllImport]).
    private static readonly List<string> NativeProbeDirs = new();

    /// <summary>
    /// Called automatically by the .NET runtime before Torpedia's Main() method starts.
    /// </summary>
    public static void Initialize()
    {
        // Atomically set _initialized from 0 -> 1. If it was already 1, exit immediately.
        if (System.Threading.Interlocked.Exchange(ref _initialized, 1) != 0)
            return;

        // Check which .exe is actually running. Because child processes inherit environment variables
        // (including DOTNET_STARTUP_HOOKS), we only want to activate inside Torpedia itself — NOT in
        // unrelated helper/child processes.
        string? processPath = Environment.ProcessPath;
        string exeName = string.IsNullOrEmpty(processPath)
            ? string.Empty
            : Path.GetFileNameWithoutExtension(processPath);

        // Support both standard Torpedia.exe and Ahwoo shim mode (where the real game is renamed Torpedia.orig.exe).
        if (!exeName.Equals("Torpedia", StringComparison.OrdinalIgnoreCase) &&
            !exeName.Equals("Torpedia.orig", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // Find the folder where TorpediaModLoader.dll sits on disk (usually <GameDir>\ModLoader\).
        _loaderDir = Path.GetDirectoryName(typeof(StartupHook).Assembly.Location)
                     ?? AppContext.BaseDirectory;

        // Register <GameDir>\ModLoader\ so .NET can find 0Harmony.dll (which sits next to TorpediaModLoader.dll).
        RegisterProbeDirectories(_loaderDir, _loaderDir);

        // Hook into .NET's assembly resolution events. Whenever .NET cannot find a referenced DLL in the
        // game's own bundle, it asks our callback methods below before giving up with a FileNotFoundException.
        AssemblyLoadContext.Default.Resolving += OnResolvingAssembly;
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += OnResolvingUnmanagedDll;
        AppDomain.CurrentDomain.AssemblyResolve += OnAppDomainAssemblyResolve;

        // IMPORTANT (.NET JIT nuance):
        // The .NET Just-In-Time (JIT) compiler resolves all types referenced inside a method right before
        // that method starts running. Because Initialize() only uses built-in System.* types and hands off
        // to ModLoaderBootstrap.Start() in a separate class, our assembly resolvers above are already active
        // by the time .NET JIT-compiles ModLoaderBootstrap and resolves Torpedia.dll / 0Harmony.dll.
        Torpedia.ModLoader.ModLoaderBootstrap.Start(_loaderDir);
    }

    /// <summary>
    /// Adds folders (for example, an enabled mod's Assemblies\ and Native\ folders) to the search lists
    /// used when resolving managed (.NET) or unmanaged (C/C++) DLL dependencies.
    /// </summary>
    internal static void RegisterProbeDirectories(string? managedDir, string? nativeDir)
    {
        lock (ProbeLock)
        {
            if (!string.IsNullOrEmpty(managedDir) && Directory.Exists(managedDir))
            {
                bool exists = false;
                foreach (string dir in ManagedProbeDirs)
                {
                    if (dir.Equals(managedDir, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
                if (!exists)
                    ManagedProbeDirs.Add(managedDir);
            }

            if (!string.IsNullOrEmpty(nativeDir) && Directory.Exists(nativeDir))
            {
                bool exists = false;
                foreach (string dir in NativeProbeDirs)
                {
                    if (dir.Equals(nativeDir, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
                if (!exists)
                    NativeProbeDirs.Add(nativeDir);
            }
        }
    }

    /// <summary>
    /// Called by .NET whenever a managed C# assembly (like 0Harmony.dll or a dependency mod's DLL)
    /// is requested and not found in Torpedia's built-in bundle.
    /// </summary>
    private static Assembly? OnResolvingAssembly(AssemblyLoadContext context, AssemblyName name)
    {
        if (string.IsNullOrEmpty(name.Name))
            return null;

        // First, check if an assembly with the same simple name is already loaded in memory.
        // Returning the already-loaded instance avoids loading duplicate copies of the same DLL.
        foreach (Assembly loaded in context.Assemblies)
        {
            string? loadedName = loaded.GetName().Name;
            if (string.Equals(loadedName, name.Name, StringComparison.OrdinalIgnoreCase))
                return loaded;
        }

        // Take a thread-safe snapshot of our registered search directories.
        string[] dirs;
        lock (ProbeLock)
        {
            dirs = ManagedProbeDirs.ToArray();
        }

        // Search each registered directory (ModLoader\ first, then enabled mods' Assemblies\ in load order).
        foreach (string dir in dirs)
        {
            string candidate = Path.Combine(dir, name.Name + ".dll");
            if (File.Exists(candidate))
                return context.LoadFromAssemblyPath(candidate);
        }

        // Returning null tells .NET "we didn't find it, continue with default fallback behavior".
        return null;
    }

    /// <summary>
    /// Called by .NET when a mod calls into a native (non-.NET C/C++) library via [DllImport].
    /// Probes platform-appropriate library filenames (.dll on Windows, lib*.so/.so on Linux, lib*.dylib/.dylib on macOS).
    /// </summary>
    private static IntPtr OnResolvingUnmanagedDll(Assembly requestingAssembly, string unmanagedDllName)
    {
        if (string.IsNullOrEmpty(unmanagedDllName))
            return IntPtr.Zero;

        string[] candidateNames = GetNativeLibraryCandidates(unmanagedDllName);

        string[] dirs;
        lock (ProbeLock)
        {
            dirs = NativeProbeDirs.ToArray();
        }

        foreach (string dir in dirs)
        {
            foreach (string fileName in candidateNames)
            {
                string candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out IntPtr handle))
                    return handle;
            }
        }

        return IntPtr.Zero;
    }

    private static string[] GetNativeLibraryCandidates(string name)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                ? new[] { name }
                : new[] { name + ".dll" };
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            if (name.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase))
                return new[] { name, "lib" + name };
            return new[] { name + ".dylib", "lib" + name + ".dylib", name };
        }

        // Linux / other Unix platforms
        if (name.EndsWith(".so", StringComparison.OrdinalIgnoreCase) || name.Contains(".so.", StringComparison.OrdinalIgnoreCase))
            return new[] { name, "lib" + name };
        return new[] { name + ".so", "lib" + name + ".so", name };
    }

    /// <summary>
    /// Legacy AppDomain fallback resolver. Some older libraries (or reflection calls) trigger
    /// AppDomain.AssemblyResolve instead of AssemblyLoadContext.Resolving; this forwards to the same logic.
    /// </summary>
    private static Assembly? OnAppDomainAssemblyResolve(object? sender, ResolveEventArgs args)
    {
        var asmName = new AssemblyName(args.Name);
        return OnResolvingAssembly(AssemblyLoadContext.Default, asmName);
    }
}
