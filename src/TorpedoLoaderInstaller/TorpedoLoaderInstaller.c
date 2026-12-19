/*
 * TorpedoLoaderInstaller.c
 * Single-file, zero-dependency native Win32 one-click installer for Torpedo Loader.
 *
 * Embeds all required files inside this executable as RCDATA resources:
 *   - TorpediaModded.exe      (native launcher / optional Ahwoo middleman)
 *   - TorpediaModLoader.dll   (CoreCLR startup hook & public C# Mod SDK)
 *   - 0Harmony.dll            (Lib.Harmony 2.4.3 net10.0 runtime patching library)
 *   - 0Harmony.LICENSE.txt    (MIT license for Harmony)
 *
 * Supports two install modes:
 *   1. Standalone Mode (default):
 *        Creates TorpediaModded.exe and ModLoader\ without touching the original Torpedia.exe.
 *        Launch modded via TorpediaModded.exe, or vanilla via Torpedia.exe.
 *   2. Ahwoo Launcher Integration Mode:
 *        Backs up Torpedia.exe -> Torpedia.orig.exe and installs the launcher as Torpedia.exe
 *        so clicking Play in the Ahwoo launcher automatically starts Torpedia with mods.
 *        Recovers safely after a Torpedia game update (replaces stale Torpedia.orig.exe with
 *        the new Torpedia.exe instead of overwriting the updated game).
 *
 * Also supports headless CLI arguments (useful for automation & testing):
 *   TorpedoLoader-Installer.exe /install-standalone "<GameDir>" [/quiet]
 *   TorpedoLoader-Installer.exe /install-ahwoo "<GameDir>" [/quiet]
 *   TorpedoLoader-Installer.exe /uninstall "<GameDir>" [/quiet]
 *   TorpedoLoader-Installer.exe /status "<GameDir>"
 */

#define WIN32_LEAN_AND_MEAN
#define COBJMACROS
#include <windows.h>
#include <commctrl.h>
#include <shellapi.h>
#include <shlobj.h>
#include <shobjidl.h>
#include <stdio.h>
#include <wchar.h>
#include "resource.h"

/* Signature string embedded inside TorpediaModded.c so we can distinguish our launcher from Torpedia.exe. */
static const char LAUNCHER_SIGNATURE[] = "TORPEDO_LOADER_LAUNCHER_SIGNATURE_V1";

/* Current installation state detected for a chosen game folder. */
typedef enum InstallStatus
{
    STATUS_INVALID_FOLDER = 0,     /* No Torpedia.exe (and no Torpedia.orig.exe) found */
    STATUS_NOT_INSTALLED = 1,      /* Vanilla Torpedia.exe detected, no Torpedo Loader files */
    STATUS_INSTALLED_STANDALONE = 2, /* TorpediaModded.exe / ModLoader present; Torpedia.exe untouched */
    STATUS_INSTALLED_AHWOO = 3,    /* Torpedia.exe is our launcher; Torpedia.orig.exe is real game */
    STATUS_GAME_UPDATED = 4,       /* Torpedia.exe was replaced by a new real game while old Torpedia.orig.exe remains */
    STATUS_BROKEN_SHIM = 5         /* Torpedia.exe is our launcher, but Torpedia.orig.exe is missing */
} InstallStatus;

typedef enum InstallMode
{
    MODE_STANDALONE = 0,
    MODE_AHWOO = 1
} InstallMode;

typedef enum ActionResult
{
    RESULT_OK = 0,
    RESULT_ERROR = 1,
    RESULT_ACCESS_DENIED = 2,
    RESULT_FILE_IN_USE = 3
} ActionResult;

/* Global UI handles & DPI scale factor */
static HINSTANCE g_hInstance = NULL;
static HWND g_hWndMain = NULL;
static HWND g_hPathEdit = NULL;
static HWND g_hStatusLabel = NULL;
static HWND g_hRadioStandalone = NULL;
static HWND g_hRadioAhwoo = NULL;
static HWND g_hInstallBtn = NULL;
static HWND g_hUninstallBtn = NULL;
static HFONT g_hFontTitle = NULL;
static HFONT g_hFontSubtitle = NULL;
static HFONT g_hFontNormal = NULL;
static HFONT g_hFontBold = NULL;
static int g_dpi = 96;
static BOOL g_suppressPathChange = FALSE;

static int ScalePx(int px)
{
    return MulDiv(px, g_dpi, 96);
}

static BOOL FileExistsW(const wchar_t* path)
{
    DWORD attr = GetFileAttributesW(path);
    return (attr != INVALID_FILE_ATTRIBUTES) && ((attr & FILE_ATTRIBUTE_DIRECTORY) == 0);
}

static BOOL DirExistsW(const wchar_t* path)
{
    DWORD attr = GetFileAttributesW(path);
    return (attr != INVALID_FILE_ATTRIBUTES) && ((attr & FILE_ATTRIBUTE_DIRECTORY) != 0);
}

static void TrimTrailingSlashes(wchar_t* path)
{
    size_t len = wcslen(path);
    while (len > 3 && (path[len - 1] == L'\\' || path[len - 1] == L'/'))
    {
        path[len - 1] = L'\0';
        len--;
    }
}

static void JoinPathW(wchar_t* out, size_t outCount, const wchar_t* dir, const wchar_t* rel)
{
    wchar_t cleanDir[4096];
    wcscpy_s(cleanDir, 4096, dir);
    TrimTrailingSlashes(cleanDir);
    swprintf_s(out, outCount, L"%s\\%s", cleanDir, rel);
}

static ActionResult ClassifyWin32Error(DWORD err)
{
    if (err == ERROR_ACCESS_DENIED)
        return RESULT_ACCESS_DENIED;
    if (err == ERROR_SHARING_VIOLATION || err == ERROR_LOCK_VIOLATION || err == ERROR_USER_MAPPED_FILE)
        return RESULT_FILE_IN_USE;
    return RESULT_ERROR;
}

/*
 * Scans a binary file in chunks for LAUNCHER_SIGNATURE.
 * Returns TRUE if the file is a Torpedo Loader launcher executable; FALSE if it is the real game (or unreadable).
 */
static BOOL IsTorpedoLoaderLauncherExe(const wchar_t* exePath)
{
    HANDLE hFile = CreateFileW(exePath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    if (hFile == INVALID_HANDLE_VALUE)
        return FALSE;

    const size_t sigLen = sizeof(LAUNCHER_SIGNATURE) - 1;
    /* Launcher EXEs are tiny (~138 KB); Torpedia.exe is ~44 MB. Checking file size is an instant fast-path. */
    LARGE_INTEGER size;
    if (!GetFileSizeEx(hFile, &size) || size.QuadPart <= 0 || size.QuadPart > 8 * 1024 * 1024)
    {
        CloseHandle(hFile);
        return FALSE;
    }

    const DWORD chunkSize = 65536;
    BYTE* buf = (BYTE*)HeapAlloc(GetProcessHeap(), 0, chunkSize + sigLen);
    if (!buf)
    {
        CloseHandle(hFile);
        return FALSE;
    }

    BOOL found = FALSE;
    DWORD carry = 0;
    for (;;)
    {
        DWORD bytesRead = 0;
        if (!ReadFile(hFile, buf + carry, chunkSize, &bytesRead, NULL) || bytesRead == 0)
            break;

        DWORD total = carry + bytesRead;
        if (total >= sigLen)
        {
            DWORD limit = total - (DWORD)sigLen;
            for (DWORD i = 0; i <= limit; i++)
            {
                if (memcmp(buf + i, LAUNCHER_SIGNATURE, sigLen) == 0)
                {
                    found = TRUE;
                    break;
                }
            }
            if (found)
                break;

            carry = (DWORD)(sigLen - 1);
            memmove(buf, buf + total - carry, carry);
        }
        else
        {
            carry = total;
        }
    }

    HeapFree(GetProcessHeap(), 0, buf);
    CloseHandle(hFile);
    return found;
}

static InstallStatus DetectInstallStatus(const wchar_t* gameDir)
{
    if (!gameDir || gameDir[0] == L'\0' || !DirExistsW(gameDir))
        return STATUS_INVALID_FOLDER;

    wchar_t mainExe[4096], origExe[4096], moddedExe[4096], loaderDll[4096];
    JoinPathW(mainExe, 4096, gameDir, L"Torpedia.exe");
    JoinPathW(origExe, 4096, gameDir, L"Torpedia.orig.exe");
    JoinPathW(moddedExe, 4096, gameDir, L"TorpediaModded.exe");
    JoinPathW(loaderDll, 4096, gameDir, L"ModLoader\\TorpediaModLoader.dll");

    BOOL hasMain = FileExistsW(mainExe);
    BOOL hasOrig = FileExistsW(origExe);
    BOOL hasModded = FileExistsW(moddedExe);
    BOOL hasLoaderDll = FileExistsW(loaderDll);

    if (!hasMain && !hasOrig)
        return STATUS_INVALID_FOLDER;

    if (hasMain && IsTorpedoLoaderLauncherExe(mainExe))
    {
        return hasOrig ? STATUS_INSTALLED_AHWOO : STATUS_BROKEN_SHIM;
    }

    /* Main Torpedia.exe is NOT our launcher. If an older Torpedia.orig.exe exists, the game was updated! */
    if (hasOrig)
        return STATUS_GAME_UPDATED;

    if (hasModded || hasLoaderDll)
        return STATUS_INSTALLED_STANDALONE;

    return STATUS_NOT_INSTALLED;
}

static const wchar_t* StatusDisplayText(InstallStatus status)
{
    switch (status)
    {
    case STATUS_NOT_INSTALLED:
        return L"Status: Vanilla Torpedia detected (Torpedo Loader not installed).";
    case STATUS_INSTALLED_STANDALONE:
        return L"Status: Installed - Standalone mode (Torpedia.exe untouched).";
    case STATUS_INSTALLED_AHWOO:
        return L"Status: Installed - Ahwoo Launcher Integration active.";
    case STATUS_GAME_UPDATED:
        return L"Status: Torpedia game update detected! Re-install to refresh backup.";
    case STATUS_BROKEN_SHIM:
        return L"Status: Warning - Torpedia.orig.exe is missing. Verify game files in Ahwoo.";
    default:
        return L"Status: Torpedia.exe not found in this folder.";
    }
}

/* Extracts an embedded RCDATA resource directly to a file on disk. */
static ActionResult WriteResourceToFile(int resourceId, const wchar_t* destPath, wchar_t* errMsg, size_t errCount)
{
    HRSRC hRes = FindResourceW(g_hInstance, MAKEINTRESOURCEW(resourceId), RT_RCDATA);
    if (!hRes)
    {
        swprintf_s(errMsg, errCount, L"Internal error: missing embedded resource %d.", resourceId);
        return RESULT_ERROR;
    }

    HGLOBAL hMem = LoadResource(g_hInstance, hRes);
    if (!hMem)
    {
        swprintf_s(errMsg, errCount, L"Internal error: failed loading resource %d.", resourceId);
        return RESULT_ERROR;
    }

    DWORD size = SizeofResource(g_hInstance, hRes);
    const void* data = LockResource(hMem);
    if (!data || size == 0)
    {
        swprintf_s(errMsg, errCount, L"Internal error: empty resource %d.", resourceId);
        return RESULT_ERROR;
    }

    HANDLE hFile = CreateFileW(destPath, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (hFile == INVALID_HANDLE_VALUE)
    {
        DWORD err = GetLastError();
        if (err == ERROR_ACCESS_DENIED)
            swprintf_s(errMsg, errCount, L"Permission denied writing:\n%s", destPath);
        else if (err == ERROR_SHARING_VIOLATION || err == ERROR_LOCK_VIOLATION || err == ERROR_USER_MAPPED_FILE)
            swprintf_s(errMsg, errCount, L"A file is currently in use. Please close Torpedia and try again.\n\n%s", destPath);
        else
            swprintf_s(errMsg, errCount, L"Failed writing file (error %lu):\n%s", err, destPath);
        return ClassifyWin32Error(err);
    }

    DWORD written = 0;
    BOOL ok = WriteFile(hFile, data, size, &written, NULL);
    DWORD err = ok ? 0 : GetLastError();
    CloseHandle(hFile);

    if (!ok || written != size)
    {
        swprintf_s(errMsg, errCount, L"Failed writing complete file (error %lu):\n%s", err, destPath);
        return ClassifyWin32Error(err);
    }

    return RESULT_OK;
}

static BOOL EnsureDirectoryExists(const wchar_t* dirPath, ActionResult* outResult, wchar_t* errMsg, size_t errCount)
{
    if (DirExistsW(dirPath))
        return TRUE;

    if (CreateDirectoryW(dirPath, NULL))
        return TRUE;

    DWORD err = GetLastError();
    if (err == ERROR_ALREADY_EXISTS && DirExistsW(dirPath))
        return TRUE;

    *outResult = ClassifyWin32Error(err);
    if (err == ERROR_ACCESS_DENIED)
        swprintf_s(errMsg, errCount, L"Permission denied creating folder:\n%s", dirPath);
    else
        swprintf_s(errMsg, errCount, L"Failed creating folder (error %lu):\n%s", err, dirPath);
    return FALSE;
}

static ActionResult DeleteFileIfPresent(const wchar_t* path, wchar_t* errMsg, size_t errCount)
{
    if (!FileExistsW(path))
        return RESULT_OK;

    if (DeleteFileW(path))
        return RESULT_OK;

    DWORD err = GetLastError();
    if (err == ERROR_FILE_NOT_FOUND)
        return RESULT_OK;

    if (err == ERROR_ACCESS_DENIED)
        swprintf_s(errMsg, errCount, L"Permission denied deleting:\n%s", path);
    else if (err == ERROR_SHARING_VIOLATION || err == ERROR_LOCK_VIOLATION || err == ERROR_USER_MAPPED_FILE)
        swprintf_s(errMsg, errCount, L"A file is currently in use. Please close Torpedia and try again.\n\n%s", path);
    else
        swprintf_s(errMsg, errCount, L"Failed deleting file (error %lu):\n%s", err, path);
    return ClassifyWin32Error(err);
}

static ActionResult MoveFileReplace(const wchar_t* src, const wchar_t* dst, wchar_t* errMsg, size_t errCount)
{
    if (MoveFileExW(src, dst, MOVEFILE_REPLACE_EXISTING))
        return RESULT_OK;

    DWORD err = GetLastError();
    if (err == ERROR_ACCESS_DENIED)
        swprintf_s(errMsg, errCount, L"Permission denied moving:\n%s\nto:\n%s", src, dst);
    else if (err == ERROR_SHARING_VIOLATION || err == ERROR_LOCK_VIOLATION || err == ERROR_USER_MAPPED_FILE)
        swprintf_s(errMsg, errCount, L"A file is currently in use. Please close Torpedia and try again.\n\n%s", src);
    else
        swprintf_s(errMsg, errCount, L"Failed moving file (error %lu):\n%s", err, src);
    return ClassifyWin32Error(err);
}

static void RemoveDirectoryIfEmpty(const wchar_t* dirPath)
{
    if (DirExistsW(dirPath))
        RemoveDirectoryW(dirPath);
}

/*
 * Performs a clean install, update, mode switch, or post-game-update recovery.
 */
static ActionResult PerformInstall(const wchar_t* gameDir, InstallMode mode, wchar_t* summaryMsg, size_t summaryCount, wchar_t* errMsg, size_t errCount)
{
    InstallStatus status = DetectInstallStatus(gameDir);
    if (status == STATUS_INVALID_FOLDER)
    {
        swprintf_s(errMsg, errCount, L"Could not find Torpedia.exe in:\n%s", gameDir);
        return RESULT_ERROR;
    }

    if (status == STATUS_BROKEN_SHIM)
    {
        swprintf_s(errMsg, errCount,
            L"Torpedia.exe appears to be an old Torpedo Loader launcher, and Torpedia.orig.exe is missing.\n\n"
            L"Please verify/repair Torpedia in the Ahwoo launcher first, then re-run this installer.");
        return RESULT_ERROR;
    }

    wchar_t mainExe[4096], origExe[4096], moddedExe[4096], modLoaderDir[4096];
    wchar_t loaderDll[4096], harmonyDll[4096], harmonyLic[4096];
    JoinPathW(mainExe, 4096, gameDir, L"Torpedia.exe");
    JoinPathW(origExe, 4096, gameDir, L"Torpedia.orig.exe");
    JoinPathW(moddedExe, 4096, gameDir, L"TorpediaModded.exe");
    JoinPathW(modLoaderDir, 4096, gameDir, L"ModLoader");
    JoinPathW(loaderDll, 4096, gameDir, L"ModLoader\\TorpediaModLoader.dll");
    JoinPathW(harmonyDll, 4096, gameDir, L"ModLoader\\0Harmony.dll");
    JoinPathW(harmonyLic, 4096, gameDir, L"ModLoader\\0Harmony.LICENSE.txt");

    /* 1. Create ModLoader\ folder and write payload files first (validates write permissions early). */
    ActionResult res = RESULT_OK;
    if (!EnsureDirectoryExists(modLoaderDir, &res, errMsg, errCount))
        return res;

    res = WriteResourceToFile(IDR_LOADER_DLL, loaderDll, errMsg, errCount);
    if (res != RESULT_OK) return res;

    res = WriteResourceToFile(IDR_HARMONY_DLL, harmonyDll, errMsg, errCount);
    if (res != RESULT_OK) return res;

    res = WriteResourceToFile(IDR_HARMONY_LICENSE, harmonyLic, errMsg, errCount);
    if (res != RESULT_OK) return res;

    res = WriteResourceToFile(IDR_LAUNCHER_EXE, moddedExe, errMsg, errCount);
    if (res != RESULT_OK) return res;

    /* 2. Apply chosen launch mode cleanly. */
    if (mode == MODE_STANDALONE)
    {
        if (status == STATUS_INSTALLED_AHWOO)
        {
            /* Switching from Ahwoo Integration back to Standalone: restore the real Torpedia.exe. */
            res = MoveFileReplace(origExe, mainExe, errMsg, errCount);
            if (res != RESULT_OK) return res;
        }
        else if (status == STATUS_GAME_UPDATED)
        {
            /* Game already replaced Torpedia.exe with a newer vanilla binary; drop the stale backup. */
            res = DeleteFileIfPresent(origExe, errMsg, errCount);
            if (res != RESULT_OK) return res;
        }

        swprintf_s(summaryMsg, summaryCount,
            L"Torpedo Loader v%s is installed (Standalone mode)!\n\n"
            L"- Your original Torpedia.exe was left completely untouched.\n"
            L"- Launch modded using: TorpediaModded.exe\n"
            L"- Launch vanilla using: Torpedia.exe (or Ahwoo)\n\n"
            L"Put mods in Documents\\My Games\\Torpedia\\Mods\\ and enable them ingame via the main menu's \"Mods\" menu.\n\n"
            L"You may now close the installer.",
            TORPEDO_LOADER_VERSION_W);
    }
    else /* MODE_AHWOO */
    {
        if (status == STATUS_GAME_UPDATED)
        {
            /* Remove stale outdated backup, then back up the NEW real Torpedia.exe. */
            res = DeleteFileIfPresent(origExe, errMsg, errCount);
            if (res != RESULT_OK) return res;
            res = MoveFileReplace(mainExe, origExe, errMsg, errCount);
            if (res != RESULT_OK) return res;
        }
        else if (status == STATUS_NOT_INSTALLED || status == STATUS_INSTALLED_STANDALONE)
        {
            /* Back up the untouched real Torpedia.exe -> Torpedia.orig.exe. */
            res = MoveFileReplace(mainExe, origExe, errMsg, errCount);
            if (res != RESULT_OK) return res;
        }

        /* Write updated launcher as Torpedia.exe (leaving Torpedia.orig.exe untouched when upgrading). */
        res = WriteResourceToFile(IDR_LAUNCHER_EXE, mainExe, errMsg, errCount);
        if (res != RESULT_OK) return res;

        swprintf_s(summaryMsg, summaryCount,
            L"Torpedo Loader v%s is installed (Ahwoo Launcher Integration)!\n\n"
            L"- Clicking Play in Ahwoo will now launch Torpedia with mods.\n"
            L"- The original game is safely preserved as Torpedia.orig.exe.\n"
            L"- If a game update resets Torpedia.exe, simply run this installer again.\n\n"
            L"Put mods in Documents\\My Games\\Torpedia\\Mods\\ and enable them ingame via the main menu's \"Mods\" menu.\n\n"
            L"You may now close the installer.",
            TORPEDO_LOADER_VERSION_W);
    }

    return RESULT_OK;
}

/*
 * Performs a safe, clean uninstall without ever overwriting a newly updated Torpedia.exe
 * and without touching user Mods\ or Saves\.
 */
static ActionResult PerformUninstall(const wchar_t* gameDir, wchar_t* summaryMsg, size_t summaryCount, wchar_t* errMsg, size_t errCount)
{
    InstallStatus status = DetectInstallStatus(gameDir);
    if (status == STATUS_INVALID_FOLDER)
    {
        swprintf_s(errMsg, errCount, L"Could not find Torpedia.exe in:\n%s", gameDir);
        return RESULT_ERROR;
    }

    wchar_t mainExe[4096], origExe[4096], moddedExe[4096], batFile[4096];
    wchar_t modLoaderDir[4096], loaderDll[4096], harmonyDll[4096], harmonyLic[4096], loaderLog[4096];
    JoinPathW(mainExe, 4096, gameDir, L"Torpedia.exe");
    JoinPathW(origExe, 4096, gameDir, L"Torpedia.orig.exe");
    JoinPathW(moddedExe, 4096, gameDir, L"TorpediaModded.exe");
    JoinPathW(batFile, 4096, gameDir, L"LaunchTorpediaModded.bat");
    JoinPathW(modLoaderDir, 4096, gameDir, L"ModLoader");
    JoinPathW(loaderDll, 4096, gameDir, L"ModLoader\\TorpediaModLoader.dll");
    JoinPathW(harmonyDll, 4096, gameDir, L"ModLoader\\0Harmony.dll");
    JoinPathW(harmonyLic, 4096, gameDir, L"ModLoader\\0Harmony.LICENSE.txt");
    JoinPathW(loaderLog, 4096, gameDir, L"ModLoader\\ModLoader.log");

    ActionResult res = RESULT_OK;

    if (status == STATUS_INSTALLED_AHWOO)
    {
        /* Restore original game binary cleanly. */
        res = MoveFileReplace(origExe, mainExe, errMsg, errCount);
        if (res != RESULT_OK) return res;
    }
    else if (status == STATUS_GAME_UPDATED)
    {
        /* Game already updated Torpedia.exe — DO NOT overwrite it! Only remove stale backup. */
        res = DeleteFileIfPresent(origExe, errMsg, errCount);
        if (res != RESULT_OK) return res;
    }

    res = DeleteFileIfPresent(moddedExe, errMsg, errCount);
    if (res != RESULT_OK) return res;

    res = DeleteFileIfPresent(batFile, errMsg, errCount);
    if (res != RESULT_OK) return res;

    res = DeleteFileIfPresent(loaderDll, errMsg, errCount);
    if (res != RESULT_OK) return res;

    res = DeleteFileIfPresent(harmonyDll, errMsg, errCount);
    if (res != RESULT_OK) return res;

    res = DeleteFileIfPresent(harmonyLic, errMsg, errCount);
    if (res != RESULT_OK) return res;

    DeleteFileIfPresent(loaderLog, errMsg, errCount);
    RemoveDirectoryIfEmpty(modLoaderDir);

    if (status == STATUS_GAME_UPDATED)
    {
        swprintf_s(summaryMsg, summaryCount,
            L"Torpedo Loader has been uninstalled.\n\n"
            L"Your updated Torpedia.exe was kept untouched and the outdated Torpedia.orig.exe backup was removed.\n"
            L"Your saves and Documents\\My Games\\Torpedia\\Mods folder were not touched.");
    }
    else
    {
        swprintf_s(summaryMsg, summaryCount,
            L"Torpedo Loader has been completely uninstalled.\n\n"
            L"Torpedia is back to vanilla. Your saves and Documents\\My Games\\Torpedia\\Mods folder were not touched.");
    }

    return RESULT_OK;
}

/* Attempts to auto-detect the user's Torpedia game folder. */
static BOOL AutoDetectGameDir(wchar_t* outDir, size_t outCount)
{
    /* 1. Installer's own directory (if dropped next to Torpedia.exe) */
    wchar_t selfPath[4096];
    if (GetModuleFileNameW(NULL, selfPath, 4096) > 0)
    {
        wchar_t* slash = wcsrchr(selfPath, L'\\');
        if (slash)
        {
            *slash = L'\0';
            if (DetectInstallStatus(selfPath) != STATUS_INVALID_FOLDER)
            {
                wcscpy_s(outDir, outCount, selfPath);
                return TRUE;
            }
        }
    }

    /* 2. Common Ahwoo & manual installation locations */
    const wchar_t* staticCandidates[] = {
        L"C:\\Program Files\\Ahwoo\\Games\\Torpedia",
        L"C:\\Program Files (x86)\\Ahwoo\\Games\\Torpedia",
    };

    for (size_t i = 0; i < sizeof(staticCandidates) / sizeof(staticCandidates[0]); i++)
    {
        if (DetectInstallStatus(staticCandidates[i]) != STATUS_INVALID_FOLDER)
        {
            wcscpy_s(outDir, outCount, staticCandidates[i]);
            return TRUE;
        }
    }

    wchar_t envBuf[4096];
    if (GetEnvironmentVariableW(L"LOCALAPPDATA", envBuf, 4096) > 0)
    {
        wchar_t cand[4096];
        JoinPathW(cand, 4096, envBuf, L"Ahwoo\\Games\\Torpedia");
        if (DetectInstallStatus(cand) != STATUS_INVALID_FOLDER)
        {
            wcscpy_s(outDir, outCount, cand);
            return TRUE;
        }
    }

    if (GetEnvironmentVariableW(L"USERPROFILE", envBuf, 4096) > 0)
    {
        wchar_t cand[4096];
        JoinPathW(cand, 4096, envBuf, L"Games\\Torpedia");
        if (DetectInstallStatus(cand) != STATUS_INVALID_FOLDER)
        {
            wcscpy_s(outDir, outCount, cand);
            return TRUE;
        }
    }

    outDir[0] = L'\0';
    return FALSE;
}

static void RefreshUiStatus(void)
{
    wchar_t gameDir[4096];
    GetWindowTextW(g_hPathEdit, gameDir, 4096);
    TrimTrailingSlashes(gameDir);

    InstallStatus status = DetectInstallStatus(gameDir);
    SetWindowTextW(g_hStatusLabel, StatusDisplayText(status));

    BOOL valid = (status != STATUS_INVALID_FOLDER && status != STATUS_BROKEN_SHIM);
    BOOL canUninstall = (status == STATUS_INSTALLED_STANDALONE ||
                         status == STATUS_INSTALLED_AHWOO ||
                         status == STATUS_GAME_UPDATED);

    EnableWindow(g_hInstallBtn, valid);
    EnableWindow(g_hUninstallBtn, canUninstall);

    if (status == STATUS_INSTALLED_AHWOO || status == STATUS_GAME_UPDATED)
    {
        SendMessageW(g_hRadioStandalone, BM_SETCHECK, BST_UNCHECKED, 0);
        SendMessageW(g_hRadioAhwoo, BM_SETCHECK, BST_CHECKED, 0);
    }
    else if (status == STATUS_NOT_INSTALLED || status == STATUS_INSTALLED_STANDALONE)
    {
        SendMessageW(g_hRadioStandalone, BM_SETCHECK, BST_CHECKED, 0);
        SendMessageW(g_hRadioAhwoo, BM_SETCHECK, BST_UNCHECKED, 0);
    }

    if (status == STATUS_INSTALLED_STANDALONE || status == STATUS_INSTALLED_AHWOO || status == STATUS_GAME_UPDATED)
        SetWindowTextW(g_hInstallBtn, L"Update / Apply");
    else
        SetWindowTextW(g_hInstallBtn, L"Install");
}

static void BrowseForGameFolder(HWND hwnd)
{
    IFileOpenDialog* pDialog = NULL;
    HRESULT hr = CoCreateInstance(&CLSID_FileOpenDialog, NULL, CLSCTX_INPROC_SERVER, &IID_IFileOpenDialog, (void**)&pDialog);
    if (SUCCEEDED(hr) && pDialog)
    {
        DWORD opts = 0;
        IFileOpenDialog_GetOptions(pDialog, &opts);
        IFileOpenDialog_SetOptions(pDialog, opts | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);
        IFileOpenDialog_SetTitle(pDialog, L"Select your Torpedia game folder (containing Torpedia.exe)");

        hr = IFileOpenDialog_Show(pDialog, hwnd);
        if (SUCCEEDED(hr))
        {
            IShellItem* pItem = NULL;
            if (SUCCEEDED(IFileOpenDialog_GetResult(pDialog, &pItem)) && pItem)
            {
                PWSTR path = NULL;
                if (SUCCEEDED(IShellItem_GetDisplayName(pItem, SIGDN_FILESYSPATH, &path)) && path)
                {
                    g_suppressPathChange = TRUE;
                    SetWindowTextW(g_hPathEdit, path);
                    g_suppressPathChange = FALSE;
                    RefreshUiStatus();
                    CoTaskMemFree(path);
                }
                IShellItem_Release(pItem);
            }
        }
        IFileOpenDialog_Release(pDialog);
    }
}

static void OpenModsFolder(void)
{
    wchar_t docsPath[4096];
    if (SUCCEEDED(SHGetFolderPathW(NULL, CSIDL_PERSONAL, NULL, SHGFP_TYPE_CURRENT, docsPath)))
    {
        wchar_t myGamesDir[4096], torpediaDir[4096], modsDir[4096];
        JoinPathW(myGamesDir, 4096, docsPath, L"My Games");
        JoinPathW(torpediaDir, 4096, myGamesDir, L"Torpedia");
        JoinPathW(modsDir, 4096, torpediaDir, L"Mods");
        CreateDirectoryW(myGamesDir, NULL);
        CreateDirectoryW(torpediaDir, NULL);
        CreateDirectoryW(modsDir, NULL);
        ShellExecuteW(NULL, L"open", modsDir, NULL, NULL, SW_SHOWNORMAL);
    }
}

/* Re-launches this installer elevated via UAC, passing the requested action and folder cleanly. */
static BOOL RelaunchElevated(const wchar_t* flag, const wchar_t* gameDir)
{
    wchar_t selfPath[4096];
    if (GetModuleFileNameW(NULL, selfPath, 4096) == 0)
        return FALSE;

    wchar_t params[8192];
    swprintf_s(params, 8192, L"%s \"%s\"", flag, gameDir);

    SHELLEXECUTEINFOW sei;
    ZeroMemory(&sei, sizeof(sei));
    sei.cbSize = sizeof(sei);
    sei.lpVerb = L"runas";
    sei.lpFile = selfPath;
    sei.lpParameters = params;
    sei.nShow = SW_SHOWNORMAL;

    return ShellExecuteExW(&sei);
}

static void OnInstallClicked(HWND hwnd)
{
    wchar_t gameDir[4096];
    GetWindowTextW(g_hPathEdit, gameDir, 4096);
    TrimTrailingSlashes(gameDir);

    InstallMode mode = (SendMessageW(g_hRadioAhwoo, BM_GETCHECK, 0, 0) == BST_CHECKED)
        ? MODE_AHWOO
        : MODE_STANDALONE;

    wchar_t summary[2048] = { 0 };
    wchar_t errMsg[2048] = { 0 };
    ActionResult res = PerformInstall(gameDir, mode, summary, 2048, errMsg, 2048);

    if (res == RESULT_OK)
    {
        RefreshUiStatus();
        MessageBoxW(hwnd, summary, TORPEDO_LOADER_TITLE_W, MB_ICONINFORMATION | MB_OK);
    }
    else if (res == RESULT_ACCESS_DENIED)
    {
        int choice = MessageBoxW(
            hwnd,
            L"Administrator permission is required to modify this game folder (for example, inside Program Files).\n\n"
            L"Would you like to restart Torpedo Loader Installer as Administrator and continue?",
            TORPEDO_LOADER_TITLE_W,
            MB_ICONQUESTION | MB_YESNO);
        if (choice == IDYES)
        {
            const wchar_t* flag = (mode == MODE_AHWOO) ? L"/install-ahwoo" : L"/install-standalone";
            if (RelaunchElevated(flag, gameDir))
                DestroyWindow(hwnd);
        }
    }
    else
    {
        MessageBoxW(hwnd, errMsg, TORPEDO_LOADER_TITLE_W, MB_ICONERROR | MB_OK);
    }
}

static void OnUninstallClicked(HWND hwnd)
{
    wchar_t gameDir[4096];
    GetWindowTextW(g_hPathEdit, gameDir, 4096);
    TrimTrailingSlashes(gameDir);

    int confirm = MessageBoxW(
        hwnd,
        L"Remove Torpedo Loader from this Torpedia folder?\n\n"
        L"Your saves and mods in Documents\\My Games\\Torpedia\\ will NOT be deleted.",
        TORPEDO_LOADER_TITLE_W,
        MB_ICONQUESTION | MB_YESNO);
    if (confirm != IDYES)
        return;

    wchar_t summary[2048] = { 0 };
    wchar_t errMsg[2048] = { 0 };
    ActionResult res = PerformUninstall(gameDir, summary, 2048, errMsg, 2048);

    if (res == RESULT_OK)
    {
        RefreshUiStatus();
        MessageBoxW(hwnd, summary, TORPEDO_LOADER_TITLE_W, MB_ICONINFORMATION | MB_OK);
    }
    else if (res == RESULT_ACCESS_DENIED)
    {
        int choice = MessageBoxW(
            hwnd,
            L"Administrator permission is required to uninstall from this folder.\n\n"
            L"Would you like to restart Torpedo Loader Installer as Administrator and continue?",
            TORPEDO_LOADER_TITLE_W,
            MB_ICONQUESTION | MB_YESNO);
        if (choice == IDYES)
        {
            if (RelaunchElevated(L"/uninstall", gameDir))
                DestroyWindow(hwnd);
        }
    }
    else
    {
        MessageBoxW(hwnd, errMsg, TORPEDO_LOADER_TITLE_W, MB_ICONERROR | MB_OK);
    }
}

static HFONT MakeUiFont(int ptHeight, int weight)
{
    return CreateFontW(
        -MulDiv(ptHeight, g_dpi, 72),
        0, 0, 0, weight, FALSE, FALSE, FALSE,
        DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS,
        CLEARTYPE_QUALITY, DEFAULT_PITCH | FF_SWISS, L"Segoe UI");
}

static void CreateUiControls(HWND hwnd)
{
    g_hFontTitle = MakeUiFont(15, FW_SEMIBOLD);
    g_hFontSubtitle = MakeUiFont(9, FW_NORMAL);
    g_hFontNormal = MakeUiFont(9, FW_NORMAL);
    g_hFontBold = MakeUiFont(9, FW_SEMIBOLD);

    int m = ScalePx(18);
    int contentW = ScalePx(524);

    HWND hTitle = CreateWindowW(L"STATIC", L"Torpedo Loader v" TORPEDO_LOADER_VERSION_W,
        WS_CHILD | WS_VISIBLE, m, ScalePx(14), contentW, ScalePx(28), hwnd, NULL, g_hInstance, NULL);
    SendMessageW(hTitle, WM_SETFONT, (WPARAM)g_hFontTitle, TRUE);

    HWND hSub = CreateWindowW(L"STATIC", L"One-click C# mod loader installer for Torpedia",
        WS_CHILD | WS_VISIBLE, m, ScalePx(42), contentW, ScalePx(20), hwnd, NULL, g_hInstance, NULL);
    SendMessageW(hSub, WM_SETFONT, (WPARAM)g_hFontSubtitle, TRUE);

    /* Game Folder row */
    HWND hFolderLbl = CreateWindowW(L"STATIC", L"Torpedia Game Folder:",
        WS_CHILD | WS_VISIBLE, m, ScalePx(74), contentW, ScalePx(18), hwnd, NULL, g_hInstance, NULL);
    SendMessageW(hFolderLbl, WM_SETFONT, (WPARAM)g_hFontBold, TRUE);

    g_hPathEdit = CreateWindowExW(WS_EX_CLIENTEDGE, L"EDIT", L"",
        WS_CHILD | WS_VISIBLE | ES_AUTOHSCROLL | WS_TABSTOP,
        m, ScalePx(95), contentW - ScalePx(96), ScalePx(25), hwnd, (HMENU)IDC_PATH_EDIT, g_hInstance, NULL);
    SendMessageW(g_hPathEdit, WM_SETFONT, (WPARAM)g_hFontNormal, TRUE);

    HWND hBrowse = CreateWindowW(L"BUTTON", L"Browse...",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP,
        m + contentW - ScalePx(88), ScalePx(94), ScalePx(88), ScalePx(27), hwnd, (HMENU)IDC_BROWSE_BTN, g_hInstance, NULL);
    SendMessageW(hBrowse, WM_SETFONT, (WPARAM)g_hFontNormal, TRUE);

    g_hStatusLabel = CreateWindowW(L"STATIC", L"",
        WS_CHILD | WS_VISIBLE, m, ScalePx(128), contentW, ScalePx(20), hwnd, (HMENU)IDC_STATUS_LABEL, g_hInstance, NULL);
    SendMessageW(g_hStatusLabel, WM_SETFONT, (WPARAM)g_hFontNormal, TRUE);

    /* Launch mode group box */
    HWND hGroup = CreateWindowW(L"BUTTON", L"Launch Mode",
        WS_CHILD | WS_VISIBLE | BS_GROUPBOX,
        m, ScalePx(158), contentW, ScalePx(110), hwnd, NULL, g_hInstance, NULL);
    SendMessageW(hGroup, WM_SETFONT, (WPARAM)g_hFontBold, TRUE);

    g_hRadioStandalone = CreateWindowW(L"BUTTON",
        L"Standalone Mode (Recommended - keeps Torpedia.exe untouched)",
        WS_CHILD | WS_VISIBLE | BS_AUTORADIOBUTTON | WS_GROUP | WS_TABSTOP,
        m + ScalePx(14), ScalePx(182), contentW - ScalePx(28), ScalePx(20), hwnd, (HMENU)IDC_MODE_STANDALONE, g_hInstance, NULL);
    SendMessageW(g_hRadioStandalone, WM_SETFONT, (WPARAM)g_hFontBold, TRUE);

    HWND hStandDesc = CreateWindowW(L"STATIC",
        L"Creates TorpediaModded.exe alongside Torpedia.exe. Launch modded with TorpediaModded.exe.",
        WS_CHILD | WS_VISIBLE, m + ScalePx(32), ScalePx(203), contentW - ScalePx(48), ScalePx(18), hwnd, NULL, g_hInstance, NULL);
    SendMessageW(hStandDesc, WM_SETFONT, (WPARAM)g_hFontNormal, TRUE);

    g_hRadioAhwoo = CreateWindowW(L"BUTTON",
        L"Ahwoo Launcher Integration (Play button launches modded)",
        WS_CHILD | WS_VISIBLE | BS_AUTORADIOBUTTON | WS_TABSTOP,
        m + ScalePx(14), ScalePx(227), contentW - ScalePx(28), ScalePx(20), hwnd, (HMENU)IDC_MODE_AHWOO, g_hInstance, NULL);
    SendMessageW(g_hRadioAhwoo, WM_SETFONT, (WPARAM)g_hFontBold, TRUE);

    HWND hAhwooDesc = CreateWindowW(L"STATIC",
        L"Backs up Torpedia.exe as Torpedia.orig.exe. Re-run installer after Torpedia game updates.",
        WS_CHILD | WS_VISIBLE, m + ScalePx(32), ScalePx(247), contentW - ScalePx(48), ScalePx(18), hwnd, NULL, g_hInstance, NULL);
    SendMessageW(hAhwooDesc, WM_SETFONT, (WPARAM)g_hFontNormal, TRUE);

    /* Action buttons row */
    int btnY = ScalePx(286);
    int btnH = ScalePx(32);

    g_hInstallBtn = CreateWindowW(L"BUTTON", L"Install",
        WS_CHILD | WS_VISIBLE | BS_DEFPUSHBUTTON | WS_TABSTOP,
        m, btnY, ScalePx(128), btnH, hwnd, (HMENU)IDC_INSTALL_BTN, g_hInstance, NULL);
    SendMessageW(g_hInstallBtn, WM_SETFONT, (WPARAM)g_hFontBold, TRUE);

    g_hUninstallBtn = CreateWindowW(L"BUTTON", L"Uninstall",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP,
        m + ScalePx(138), btnY, ScalePx(104), btnH, hwnd, (HMENU)IDC_UNINSTALL_BTN, g_hInstance, NULL);
    SendMessageW(g_hUninstallBtn, WM_SETFONT, (WPARAM)g_hFontNormal, TRUE);

    HWND hOpenMods = CreateWindowW(L"BUTTON", L"Open Mods Folder",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP,
        m + ScalePx(252), btnY, ScalePx(138), btnH, hwnd, (HMENU)IDC_OPEN_MODS_BTN, g_hInstance, NULL);
    SendMessageW(hOpenMods, WM_SETFONT, (WPARAM)g_hFontNormal, TRUE);

    HWND hClose = CreateWindowW(L"BUTTON", L"Close",
        WS_CHILD | WS_VISIBLE | WS_TABSTOP,
        m + contentW - ScalePx(86), btnY, ScalePx(86), btnH, hwnd, (HMENU)IDC_CLOSE_BTN, g_hInstance, NULL);
    SendMessageW(hClose, WM_SETFONT, (WPARAM)g_hFontNormal, TRUE);

    /* Populate auto-detected game directory */
    wchar_t detected[4096];
    if (AutoDetectGameDir(detected, 4096))
    {
        g_suppressPathChange = TRUE;
        SetWindowTextW(g_hPathEdit, detected);
        g_suppressPathChange = FALSE;
    }
    SendMessageW(g_hRadioStandalone, BM_SETCHECK, BST_CHECKED, 0);
    RefreshUiStatus();
}

static LRESULT CALLBACK MainWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
    switch (msg)
    {
    case WM_CREATE:
        CreateUiControls(hwnd);
        return 0;

    case WM_CTLCOLORSTATIC:
    {
        HDC hdc = (HDC)wParam;
        SetBkMode(hdc, TRANSPARENT);
        return (LRESULT)GetSysColorBrush(COLOR_BTNFACE);
    }

    case WM_COMMAND:
    {
        int id = LOWORD(wParam);
        int code = HIWORD(wParam);
        if (id == IDC_PATH_EDIT && code == EN_CHANGE && !g_suppressPathChange)
        {
            RefreshUiStatus();
            return 0;
        }
        if (id == IDC_BROWSE_BTN)
        {
            BrowseForGameFolder(hwnd);
            return 0;
        }
        if (id == IDC_INSTALL_BTN)
        {
            OnInstallClicked(hwnd);
            return 0;
        }
        if (id == IDC_UNINSTALL_BTN)
        {
            OnUninstallClicked(hwnd);
            return 0;
        }
        if (id == IDC_OPEN_MODS_BTN)
        {
            OpenModsFolder();
            return 0;
        }
        if (id == IDC_CLOSE_BTN)
        {
            DestroyWindow(hwnd);
            return 0;
        }
        break;
    }

    case WM_DESTROY:
        if (g_hFontTitle) DeleteObject(g_hFontTitle);
        if (g_hFontSubtitle) DeleteObject(g_hFontSubtitle);
        if (g_hFontNormal) DeleteObject(g_hFontNormal);
        if (g_hFontBold) DeleteObject(g_hFontBold);
        PostQuitMessage(0);
        return 0;
    }

    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

/* Handles CLI mode for elevated relaunches and automated testing. */
static BOOL TryRunCliMode(int argc, LPWSTR* argv, int* outExitCode)
{
    if (argc < 3)
        return FALSE;

    const wchar_t* cmd = argv[1];
    wchar_t gameDir[4096];
    wcscpy_s(gameDir, 4096, argv[2]);
    TrimTrailingSlashes(gameDir);

    BOOL quiet = FALSE;
    for (int i = 3; i < argc; i++)
    {
        if (_wcsicmp(argv[i], L"/quiet") == 0 || _wcsicmp(argv[i], L"-q") == 0)
            quiet = TRUE;
    }

    if (_wcsicmp(cmd, L"/status") == 0)
    {
        /* Returns 10 + InstallStatus so automated tests can inspect status cleanly from a GUI subsystem EXE. */
        InstallStatus st = DetectInstallStatus(gameDir);
        *outExitCode = 10 + (int)st;
        return TRUE;
    }

    wchar_t summary[2048] = { 0 };
    wchar_t errMsg[2048] = { 0 };
    ActionResult res = RESULT_ERROR;

    if (_wcsicmp(cmd, L"/install-standalone") == 0)
    {
        res = PerformInstall(gameDir, MODE_STANDALONE, summary, 2048, errMsg, 2048);
    }
    else if (_wcsicmp(cmd, L"/install-ahwoo") == 0)
    {
        res = PerformInstall(gameDir, MODE_AHWOO, summary, 2048, errMsg, 2048);
    }
    else if (_wcsicmp(cmd, L"/uninstall") == 0)
    {
        res = PerformUninstall(gameDir, summary, 2048, errMsg, 2048);
    }
    else
    {
        return FALSE;
    }

    if (!quiet)
    {
        if (res == RESULT_OK)
            MessageBoxW(NULL, summary, TORPEDO_LOADER_TITLE_W, MB_ICONINFORMATION | MB_OK);
        else
            MessageBoxW(NULL, errMsg, TORPEDO_LOADER_TITLE_W, MB_ICONERROR | MB_OK);
    }

    *outExitCode = (int)res;
    return TRUE;
}

int WINAPI wWinMain(HINSTANCE hInstance, HINSTANCE hPrevInstance, PWSTR pCmdLine, int nCmdShow)
{
    (void)hPrevInstance;
    (void)pCmdLine;
    g_hInstance = hInstance;

    /* Check headless CLI arguments first (used by UAC relaunch and automated tests). */
    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (argv)
    {
        int cliExit = 0;
        BOOL ranCli = TryRunCliMode(argc, argv, &cliExit);
        LocalFree(argv);
        if (ranCli)
            return cliExit;
    }

    CoInitializeEx(NULL, COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE);
    INITCOMMONCONTROLSEX icc = { sizeof(icc), ICC_STANDARD_CLASSES };
    InitCommonControlsEx(&icc);

    HDC hdc = GetDC(NULL);
    if (hdc)
    {
        g_dpi = GetDeviceCaps(hdc, LOGPIXELSY);
        ReleaseDC(NULL, hdc);
    }

    const wchar_t* className = L"TorpedoLoaderInstallerWnd";
    WNDCLASSEXW wc;
    ZeroMemory(&wc, sizeof(wc));
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = MainWndProc;
    wc.hInstance = hInstance;
    wc.hCursor = LoadCursorW(NULL, IDC_ARROW);
    wc.hbrBackground = (HBRUSH)(COLOR_BTNFACE + 1);
    wc.lpszClassName = className;
    wc.hIcon = LoadIconW(NULL, IDI_APPLICATION);
    RegisterClassExW(&wc);

    RECT rc = { 0, 0, ScalePx(560), ScalePx(336) };
    DWORD style = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX;
    AdjustWindowRect(&rc, style, FALSE);
    int w = rc.right - rc.left;
    int h = rc.bottom - rc.top;
    int x = (GetSystemMetrics(SM_CXSCREEN) - w) / 2;
    int y = (GetSystemMetrics(SM_CYSCREEN) - h) / 2;

    g_hWndMain = CreateWindowExW(
        0, className, TORPEDO_LOADER_TITLE_W, style,
        x, y, w, h, NULL, NULL, hInstance, NULL);

    if (!g_hWndMain)
    {
        CoUninitialize();
        return 1;
    }

    ShowWindow(g_hWndMain, nCmdShow);
    UpdateWindow(g_hWndMain);

    MSG msg;
    while (GetMessageW(&msg, NULL, 0, 0) > 0)
    {
        if (!IsDialogMessageW(g_hWndMain, &msg))
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }

    CoUninitialize();
    return (int)msg.wParam;
}
