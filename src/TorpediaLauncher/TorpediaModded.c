/*
 * TorpediaModded.c
 * Lightweight native Win32 bootstrapper for Torpedo Loader.
 *
 * Why this is written in plain C instead of C#:
 *   1. It compiles to a single standalone ~138 KB .exe with zero runtime dependencies and <1 ms startup.
 *   2. Using /SUBSYSTEM:WINDOWS prevents a black Command Prompt window from flashing when double-clicked
 *      or started by the Ahwoo launcher, while still forwarding stdin/stdout when launched from a terminal.
 *
 * Modes supported automatically by inspecting our own executable filename:
 *   1. Standalone Mode (named "TorpediaModded.exe"):
 *      Leaves Torpedia.exe completely untouched; spawns Torpedia.orig.exe (if present) or Torpedia.exe.
 *   2. Ahwoo Launcher Integration Mode (installed as "Torpedia.exe", while the real game is "Torpedia.orig.exe"):
 *      Spawns Torpedia.orig.exe, waits until the game closes, and returns its exact exit code so the
 *      Ahwoo launcher tracks running state accurately.
 *
 * Environment variables set before spawning Torpedia:
 *   - DOTNET_ReadyToRun=0
 *       Tells .NET to JIT-compile Torpedia.dll into normal writable memory pages instead of executing
 *       read-only single-file ReadyToRun code (which would block Harmony detours with Win32 error 87).
 *   - DOTNET_STARTUP_HOOKS=<GameDir>\ModLoader\TorpediaModLoader.dll
 *       Tells the .NET runtime to load TorpediaModLoader.dll and call StartupHook.Initialize() before Main().
 */

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <wchar.h>

/*
 * Permanent marker embedded in the compiled .exe so TorpedoLoader-Installer.exe can reliably
 * tell the difference between this launcher and the real Torpedia.exe game binary
 * (critical for safely recovering after a Torpedia game update).
 */
static const char* const volatile g_TorpedoLoaderSignature = "TORPEDO_LOADER_LAUNCHER_SIGNATURE_V1";

/* Returns TRUE if `path` exists on disk and is a regular file (not a directory). */
static BOOL FileExistsW(const wchar_t* path)
{
    DWORD attr = GetFileAttributesW(path);
    return (attr != INVALID_FILE_ATTRIBUTES) && ((attr & FILE_ATTRIBUTE_DIRECTORY) == 0);
}

/*
 * Returns a pointer to everything AFTER the executable name in the current process command line
 * (for example, ` --nosplash --debug`), preserving exact quoting without re-parsing argv.
 */
static const wchar_t* GetCommandLineArgumentsTail(void)
{
    const wchar_t* p = GetCommandLineW();
    if (!p) return L"";

    while (*p == L' ' || *p == L'\t') p++;

    /* Skip argv[0] (either quoted `"C:\Path With Spaces\TorpediaModded.exe"` or unquoted). */
    if (*p == L'"')
    {
        p++;
        while (*p && *p != L'"')
        {
            if (*p == L'\\' && *(p + 1) != L'\0')
                p++;
            p++;
        }
        if (*p == L'"') p++;
    }
    else
    {
        while (*p && *p != L' ' && *p != L'\t') p++;
    }

    return p;
}

/* Checks whether `target` is already present in a semicolon-separated DOTNET_STARTUP_HOOKS list. */
static BOOL ContainsHookInsensitive(const wchar_t* list, const wchar_t* target)
{
    size_t targetLen = wcslen(target);
    const wchar_t* cur = list;
    while (*cur)
    {
        while (*cur == L';' || *cur == L' ') cur++;
        const wchar_t* end = cur;
        while (*end && *end != L';') end++;
        size_t segLen = (size_t)(end - cur);
        if (segLen == targetLen && _wcsnicmp(cur, target, targetLen) == 0)
            return TRUE;
        cur = end;
    }
    return FALSE;
}

/* Windows GUI application entrypoint (wWinMain instead of main avoids opening a console window). */
int WINAPI wWinMain(HINSTANCE hInstance, HINSTANCE hPrevInstance, PWSTR pCmdLine, int nCmdShow)
{
    (void)hInstance;
    (void)hPrevInstance;
    (void)pCmdLine;
    (void)nCmdShow;

    /* Guarantee the linker preserves g_TorpedoLoaderSignature in the compiled binary. */
    if (g_TorpedoLoaderSignature[0] != 'T')
        return 1;

    /* 1. Find our own full path (e.g. C:\...\Torpedia\TorpediaModded.exe) and split folder + filename. */
    wchar_t selfPath[4096];
    DWORD len = GetModuleFileNameW(NULL, selfPath, 4096);
    if (len == 0 || len >= 4096)
    {
        MessageBoxW(NULL, L"Failed to resolve launcher path.", L"Torpedo Loader", MB_ICONERROR);
        return 1;
    }

    wchar_t baseDir[4096];
    wcscpy_s(baseDir, 4096, selfPath);
    wchar_t* lastSlash = wcsrchr(baseDir, L'\\');
    const wchar_t* selfName = selfPath;
    if (lastSlash)
    {
        selfName = lastSlash + 1;
        *lastSlash = L'\0';
    }

    wchar_t origExe[4096];
    wchar_t mainExe[4096];
    wchar_t hookDll[4096];
    swprintf_s(origExe, 4096, L"%s\\Torpedia.orig.exe", baseDir);
    swprintf_s(mainExe, 4096, L"%s\\Torpedia.exe", baseDir);
    swprintf_s(hookDll, 4096, L"%s\\ModLoader\\TorpediaModLoader.dll", baseDir);

    /* 2. Decide which game binary to launch depending on whether we are running in shim or standalone mode. */
    const wchar_t* targetExe = NULL;
    if (_wcsicmp(selfName, L"Torpedia.exe") == 0)
    {
        if (!FileExistsW(origExe))
        {
            MessageBoxW(
                NULL,
                L"Torpedo Loader is installed as Torpedia.exe, but Torpedia.orig.exe was not found.\n\n"
                L"Please re-run TorpedoLoader-Installer.exe to repair your installation.",
                L"Torpedo Loader",
                MB_ICONERROR);
            return 1;
        }
        targetExe = origExe;
    }
    else
    {
        if (FileExistsW(origExe))
            targetExe = origExe;
        else if (FileExistsW(mainExe))
            targetExe = mainExe;
        else
        {
            MessageBoxW(
                NULL,
                L"Could not find Torpedia.exe in the game directory.",
                L"Torpedo Loader",
                MB_ICONERROR);
            return 1;
        }
    }

    if (!FileExistsW(hookDll))
    {
        MessageBoxW(
            NULL,
            L"Could not find ModLoader\\TorpediaModLoader.dll in the game directory.\n\n"
            L"Please re-run TorpedoLoader-Installer.exe.",
            L"Torpedo Loader",
            MB_ICONERROR);
        return 1;
    }

    /* 3. Set environment variables inherited by the spawned Torpedia process. */
    SetEnvironmentVariableW(L"DOTNET_ReadyToRun", L"0");

    /* Prepend our startup hook without clobbering any existing DOTNET_STARTUP_HOOKS entries. */
    wchar_t existingHooks[8192];
    DWORD existingLen = GetEnvironmentVariableW(L"DOTNET_STARTUP_HOOKS", existingHooks, 8192);
    if (existingLen == 0 || existingLen >= 8192)
    {
        SetEnvironmentVariableW(L"DOTNET_STARTUP_HOOKS", hookDll);
    }
    else if (!ContainsHookInsensitive(existingHooks, hookDll))
    {
        wchar_t combinedHooks[12288];
        swprintf_s(combinedHooks, 12288, L"%s;%s", hookDll, existingHooks);
        SetEnvironmentVariableW(L"DOTNET_STARTUP_HOOKS", combinedHooks);
    }

    /* 4. Build the child command line: "<targetExe>" <original arguments> */
    const wchar_t* tail = GetCommandLineArgumentsTail();
    wchar_t cmdLine[16384];
    swprintf_s(cmdLine, 16384, L"\"%s\"%s", targetExe, tail);

    STARTUPINFOW si;
    PROCESS_INFORMATION pi;
    ZeroMemory(&si, sizeof(si));
    ZeroMemory(&pi, sizeof(pi));
    si.cb = sizeof(si);

    /* If a terminal or test script redirected stdin/stdout/stderr, pass those pipe handles through to Torpedia. */
    HANDLE hIn = GetStdHandle(STD_INPUT_HANDLE);
    HANDLE hOut = GetStdHandle(STD_OUTPUT_HANDLE);
    HANDLE hErr = GetStdHandle(STD_ERROR_HANDLE);
    BOOL inheritHandles = FALSE;
    if ((hIn && hIn != INVALID_HANDLE_VALUE) ||
        (hOut && hOut != INVALID_HANDLE_VALUE) ||
        (hErr && hErr != INVALID_HANDLE_VALUE))
    {
        si.dwFlags |= STARTF_USESTDHANDLES;
        si.hStdInput = hIn;
        si.hStdOutput = hOut;
        si.hStdError = hErr;
        inheritHandles = TRUE;
    }

    /* 5. Launch Torpedia and wait for it to exit so launchers (like Ahwoo) track session lifetime & exit code.
       Note: We intentionally do NOT attach a kill-on-close Job Object here so Torpedia's in-game
       "Restart" button (Game.RestartApplication) can cleanly spawn a new Torpedia instance as the old one exits. */
    if (!CreateProcessW(
            targetExe,
            cmdLine,
            NULL,
            NULL,
            inheritHandles,
            0,
            NULL,
            baseDir,
            &si,
            &pi))
    {
        MessageBoxW(
            NULL,
            L"Failed to launch Torpedia executable.",
            L"Torpedo Loader",
            MB_ICONERROR);
        return 1;
    }

    WaitForSingleObject(pi.hProcess, INFINITE);

    DWORD exitCode = 0;
    GetExitCodeProcess(pi.hProcess, &exitCode);

    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);

    return (int)exitCode;
}
