#!/usr/bin/env python3
"""
End-to-end Stage 2 automated verification suite for TorpediaModLoader & Torpedia.ModSdk.

Creates an isolated .test_stage2/ mod environment (via TORPEDIA_TEST_MODS_PATH and
TORPEDIA_TEST_MANIFEST_PATH, leaving %USERPROFILE%\\Documents\\My Games\\Torpedia\\Mods untouched)
and verifies:
  1. MSBuild Torpedia.ModSdk builds & stages C# mods cleanly.
  2. Enabled mods load in exact ModManifest.toml load order (alpha_lib -> hello_code_mod).
  3. Cross-mod managed DLL references resolve across separate mod Assemblies/ directories.
  4. Automatic [HarmonyPatch] discovery & execution works inside user mods.
  5. Custom console commands (both zero-arg and string-arg) work via ModContext.RegisterConsoleCommand.
  6. Disabled mods (enabled = false in ModManifest.toml) are completely skipped.
  7. Crashing mods (broken_mod throwing in OnLoad) are isolated, their Harmony patches are rolled back,
     and they are recorded as failed without crashing Torpedia or breaking healthy mods.
"""

import argparse
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path


def write_nuget_config(folder: Path) -> None:
    (folder / "NuGet.Config").write_text(
        '<?xml version="1.0" encoding="utf-8"?>\n'
        "<configuration>\n"
        "  <packageSources>\n"
        "    <clear />\n"
        "  </packageSources>\n"
        "</configuration>\n",
        encoding="utf-8",
    )


def build_project(csproj: Path, repo_root: Path, stage_root: Path) -> None:
    env = os.environ.copy()
    dotnet_home = repo_root / ".dotnet_home"
    roaming = dotnet_home / "Roaming"
    local = dotnet_home / "Local"
    roaming.mkdir(parents=True, exist_ok=True)
    local.mkdir(parents=True, exist_ok=True)
    env["DOTNET_CLI_HOME"] = str(dotnet_home)
    env["APPDATA"] = str(roaming)
    env["LOCALAPPDATA"] = str(local)
    env["NUGET_PACKAGES"] = str(repo_root / ".nuget")
    env["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1"
    env["DOTNET_NOLOGO"] = "1"

    cmd = [
        "dotnet",
        "build",
        str(csproj),
        "-c",
        "Release",
        f"-p:ModStageRoot={stage_root}",
    ]
    res = subprocess.run(cmd, cwd=str(repo_root), env=env, capture_output=True, text=True)
    if res.returncode != 0:
        print("BUILD FAILED:", csproj, file=sys.stderr)
        print(res.stdout, file=sys.stderr)
        print(res.stderr, file=sys.stderr)
        raise RuntimeError(f"dotnet build failed for {csproj}")


def prepare_test_mods(repo_root: Path, work_dir: Path) -> tuple[Path, Path]:
    src_root = work_dir / "src"
    mods_dir = work_dir / "Mods"
    manifest_path = work_dir / "ModManifest.toml"
    sdk_dir = (repo_root / "sdk").resolve()

    # 1. alpha_lib (loads first, exposes shared state)
    alpha_src = src_root / "alpha_lib"
    alpha_src.mkdir(parents=True, exist_ok=True)
    write_nuget_config(alpha_src)
    (alpha_src / "mod.toml").write_text(
        'id = "alpha_lib"\n'
        'name = "Alpha Shared Library"\n'
        'version = "0.1.0"\n'
        'author = "TestSuite"\n'
        'assets = []\n',
        encoding="utf-8",
    )
    (alpha_src / "AlphaLib.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk">\n'
        f'  <Import Project="{sdk_dir}\\Torpedia.ModSdk.props" />\n'
        "  <PropertyGroup>\n"
        "    <ModId>alpha_lib</ModId>\n"
        "    <AssemblyName>AlphaLib</AssemblyName>\n"
        "  </PropertyGroup>\n"
        f'  <Import Project="{sdk_dir}\\Torpedia.ModSdk.targets" />\n'
        "</Project>\n",
        encoding="utf-8",
    )
    (alpha_src / "AlphaLibMod.cs").write_text(
        "using System.Collections.Generic;\n"
        "using Torpedia.ModLoader;\n\n"
        "namespace AlphaLib;\n\n"
        "public static class AlphaSharedTimeline\n"
        "{\n"
        "    public static readonly List<string> Events = new();\n"
        "}\n\n"
        "public sealed class AlphaLibMod : TorpediaMod\n"
        "{\n"
        "    protected override void OnLoad() => AlphaSharedTimeline.Events.Add(\"alpha_lib:OnLoad\");\n"
        "    public override void OnGameLoaded() => AlphaSharedTimeline.Events.Add(\"alpha_lib:OnGameLoaded\");\n"
        "}\n",
        encoding="utf-8",
    )
    build_project(alpha_src / "AlphaLib.csproj", repo_root, mods_dir)
    alpha_dll = mods_dir / "alpha_lib" / "Assemblies" / "AlphaLib.dll"

    # 2. consumer_mod (depends on alpha_lib without copying AlphaLib.dll, applies Harmony patch + console cmds)
    cons_src = src_root / "consumer_mod"
    cons_src.mkdir(parents=True, exist_ok=True)
    write_nuget_config(cons_src)
    (cons_src / "mod.toml").write_text(
        'id = "consumer_mod"\n'
        'name = "Consumer Feature Mod"\n'
        'version = "0.2.0"\n'
        'author = "TestSuite"\n'
        'requires = ["alpha_lib >= 0.1.0"]\n'
        'assets = []\n',
        encoding="utf-8",
    )
    (cons_src / "ConsumerMod.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk">\n'
        f'  <Import Project="{sdk_dir}\\Torpedia.ModSdk.props" />\n'
        "  <PropertyGroup>\n"
        "    <ModId>consumer_mod</ModId>\n"
        "    <AssemblyName>ConsumerMod</AssemblyName>\n"
        "  </PropertyGroup>\n"
        "  <ItemGroup>\n"
        f'    <Reference Include="{alpha_dll}" Private="false" />\n'
        "  </ItemGroup>\n"
        f'  <Import Project="{sdk_dir}\\Torpedia.ModSdk.targets" />\n'
        "</Project>\n",
        encoding="utf-8",
    )
    (cons_src / "ConsumerMod.cs").write_text(
        "using AlphaLib;\n"
        "using HarmonyLib;\n"
        "using Torpedia.ModLoader;\n\n"
        "namespace ConsumerMod;\n\n"
        "public sealed class ConsumerEntryMod : TorpediaMod\n"
        "{\n"
        "    internal static ModLogger? SharedLog;\n"
        "    protected override void OnLoad()\n"
        "    {\n"
        "        SharedLog = Log;\n"
        "        AlphaSharedTimeline.Events.Add(\"consumer_mod:OnLoad\");\n"
        "        Context.RegisterConsoleCommand(\n"
        "            \"testtimeline\",\n"
        "            \"Print recorded cross-mod lifecycle timeline\",\n"
        "            () => Log.Info(\"TIMELINE=\" + string.Join(\"->\", AlphaSharedTimeline.Events)));\n"
        "        Context.RegisterConsoleCommand(\n"
        "            \"testecho\",\n"
        "            \"Echo argument string\",\n"
        "            arg => Log.Info(\"ECHO_REPLY=\" + arg));\n"
        "    }\n\n"
        "    public override void OnGameLoaded()\n"
        "    {\n"
        "        AlphaSharedTimeline.Events.Add(\"consumer_mod:OnGameLoaded\");\n"
        "    }\n"
        "}\n\n"
        "[HarmonyPatch(typeof(Torpedia.Commands.GameCommands), \"Version\")]\n"
        "internal static class ConsumerVersionPatch\n"
        "{\n"
        "    private static void Postfix()\n"
        "    {\n"
        "        ConsumerEntryMod.SharedLog?.Info(\"CONSUMER_HARMONY_PATCH_FIRED\");\n"
        "    }\n"
        "}\n",
        encoding="utf-8",
    )
    build_project(cons_src / "ConsumerMod.csproj", repo_root, mods_dir)

    # 3. disabled_mod (enabled = false in ModManifest.toml; must NOT load)
    dis_src = src_root / "disabled_mod"
    dis_src.mkdir(parents=True, exist_ok=True)
    write_nuget_config(dis_src)
    (dis_src / "mod.toml").write_text(
        'id = "disabled_mod"\n'
        'name = "Disabled Mod"\n'
        'version = "0.1.0"\n'
        'assets = []\n',
        encoding="utf-8",
    )
    (dis_src / "DisabledMod.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk">\n'
        f'  <Import Project="{sdk_dir}\\Torpedia.ModSdk.props" />\n'
        "  <PropertyGroup>\n"
        "    <ModId>disabled_mod</ModId>\n"
        "    <AssemblyName>DisabledMod</AssemblyName>\n"
        "  </PropertyGroup>\n"
        f'  <Import Project="{sdk_dir}\\Torpedia.ModSdk.targets" />\n'
        "</Project>\n",
        encoding="utf-8",
    )
    (dis_src / "DisabledMod.cs").write_text(
        "using Torpedia.ModLoader;\n"
        "namespace DisabledMod;\n"
        "public sealed class DisabledEntry : TorpediaMod\n"
        "{\n"
        "    protected override void OnLoad() => Log.Error(\"FORBIDDEN_DISABLED_MOD_EXECUTED\");\n"
        "}\n",
        encoding="utf-8",
    )
    build_project(dis_src / "DisabledMod.csproj", repo_root, mods_dir)

    # 4. broken_mod (enabled = true; applies Harmony patch then throws in OnLoad -> patch must be rolled back!)
    brk_src = src_root / "broken_mod"
    brk_src.mkdir(parents=True, exist_ok=True)
    write_nuget_config(brk_src)
    (brk_src / "mod.toml").write_text(
        'id = "broken_mod"\n'
        'name = "Broken Crashing Mod"\n'
        'version = "0.1.0"\n'
        'assets = []\n',
        encoding="utf-8",
    )
    (brk_src / "BrokenMod.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk">\n'
        f'  <Import Project="{sdk_dir}\\Torpedia.ModSdk.props" />\n'
        "  <PropertyGroup>\n"
        "    <ModId>broken_mod</ModId>\n"
        "    <AssemblyName>BrokenMod</AssemblyName>\n"
        "  </PropertyGroup>\n"
        f'  <Import Project="{sdk_dir}\\Torpedia.ModSdk.targets" />\n'
        "</Project>\n",
        encoding="utf-8",
    )
    (brk_src / "BrokenMod.cs").write_text(
        "using System;\n"
        "using HarmonyLib;\n"
        "using Torpedia.ModLoader;\n\n"
        "namespace BrokenMod;\n\n"
        "public sealed class BrokenEntry : TorpediaMod\n"
        "{\n"
        "    internal static ModLogger? SharedLog;\n"
        "    protected override void OnLoad()\n"
        "    {\n"
        "        SharedLog = Log;\n"
        "        Context.RegisterConsoleCommand(\"broken_cmd\", \"Should be unregistered\", () => { });\n"
        "        throw new InvalidOperationException(\"Simulated OnLoad crash!\");\n"
        "    }\n"
        "}\n\n"
        "[HarmonyPatch(typeof(Torpedia.Commands.GameCommands), \"Version\")]\n"
        "internal static class BrokenVersionPatch\n"
        "{\n"
        "    private static void Postfix()\n"
        "    {\n"
        "        BrokenEntry.SharedLog?.Error(\"FORBIDDEN_BROKEN_PATCH_SURVIVED\");\n"
        "    }\n"
        "}\n",
        encoding="utf-8",
    )
    build_project(brk_src / "BrokenMod.csproj", repo_root, mods_dir)

    manifest_path.write_text(
        '[[mods]]\nid = "core"\nenabled = true\n\n'
        '[[mods]]\nid = "alpha_lib"\nenabled = true\n\n'
        '[[mods]]\nid = "consumer_mod"\nenabled = true\n\n'
        '[[mods]]\nid = "disabled_mod"\nenabled = false\n\n'
        '[[mods]]\nid = "broken_mod"\nenabled = true\n',
        encoding="utf-8",
    )

    return mods_dir, manifest_path


def main() -> int:
    parser = argparse.ArgumentParser(description="Stage 2 Mod Loader verification suite")
    parser.add_argument("--prepare-only", action="store_true", help="Compile and stage test mods without launching game")
    parser.add_argument("--run-only", action="store_true", help="Launch game against already-prepared .test_stage2 mods")
    parser.add_argument("--cleanup", action="store_true", help="Remove .test_stage2 directory")
    args = parser.parse_args()

    repo_root = Path(__file__).resolve().parent.parent
    work_dir = repo_root / ".test_stage2"

    if args.cleanup:
        if work_dir.exists():
            shutil.rmtree(work_dir, ignore_errors=True)
        print("Cleaned up .test_stage2/")
        return 0

    if not args.run_only:
        if work_dir.exists():
            shutil.rmtree(work_dir)
        print("[1/2] Building 4 Stage-2 test mods with Torpedia.ModSdk...")
        mods_dir, manifest_path = prepare_test_mods(repo_root, work_dir)
        assert not (mods_dir / "consumer_mod" / "Assemblies" / "AlphaLib.dll").exists(), (
            "AlphaLib.dll should not be duplicated in consumer_mod/Assemblies"
        )
        print(f"Prepared isolated test mods in {mods_dir}")
        if args.prepare_only:
            return 0
    else:
        mods_dir = work_dir / "Mods"
        manifest_path = work_dir / "ModManifest.toml"
        if not manifest_path.exists():
            raise RuntimeError(".test_stage2 not prepared; run --prepare-only first")

    cleanup_after = not args.run_only
    try:
        print("[2/2] Launching TorpediaModded.exe against isolated test manifest...")
        game_dir = repo_root / "Torpedia"
        launcher_exe = game_dir / "TorpediaModded.exe"
        loader_log = game_dir / "ModLoader" / "ModLoader.log"
        if loader_log.exists():
            loader_log.unlink()

        env = os.environ.copy()
        env["TORPEDIA_STDIN_COMMANDS"] = "1"
        env["TORPEDIA_TEST_MODS_PATH"] = str(mods_dir)
        env["TORPEDIA_TEST_MANIFEST_PATH"] = str(manifest_path)

        stdin_script = "\n".join([
            "version",
            "codemods",
            "modinfo consumer_mod",
            "modinfo broken_mod",
            "testtimeline",
            "testecho stage2_verified_ok",
            "quit",
            "",
        ])

        start_t = time.monotonic()
        proc = subprocess.Popen(
            [str(launcher_exe), "--nosplash", "--mute", "--windowed", "--nofocus"],
            cwd=str(game_dir),
            env=env,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            encoding="utf-8",
            errors="replace",
        )
        try:
            out, _ = proc.communicate(input=stdin_script, timeout=40.0)
        except subprocess.TimeoutExpired:
            subprocess.run(["taskkill", "/F", "/T", "/PID", str(proc.pid)], capture_output=True)
            out, _ = proc.communicate()
            raise RuntimeError(f"TorpediaModded.exe timed out!\nOutput:\n{out}")

        elapsed = time.monotonic() - start_t
        print(f"TorpediaModded.exe exited with code {proc.returncode} in {elapsed:.2f}s\n")
        print("--- STDOUT ---")
        print(out.strip())

        assert proc.returncode == 0, f"Expected exit code 0, got {proc.returncode}"
        assert "TIMELINE=alpha_lib:OnLoad->consumer_mod:OnLoad->alpha_lib:OnGameLoaded->consumer_mod:OnGameLoaded" in out, (
            "Cross-mod load order timeline mismatch!"
        )
        assert "ECHO_REPLY=stage2_verified_ok" in out, "Custom string-arg console command did not fire!"
        assert "CONSUMER_HARMONY_PATCH_FIRED" in out, "Consumer mod auto-Harmony patch did not fire!"
        assert "FORBIDDEN_DISABLED_MOD_EXECUTED" not in out, "Disabled mod should NOT have been loaded!"
        assert "FORBIDDEN_BROKEN_PATCH_SURVIVED" not in out, "Broken mod's Harmony patch was NOT rolled back!"
        assert "Code mods summary: 2 loaded, 1 failed." in out, "Expected '2 loaded, 1 failed' in codemods output!"
        assert "mod 'Consumer Feature Mod' code-loader: status=LOADED" in out, "Expected LOADED modinfo output!"
        assert "mod 'Broken Crashing Mod' code-loader: status=FAILED" in out, "Expected FAILED modinfo output!"
        assert "[Torpedo Loader v1 | 2 code mod(s), 1 failed]" in out, "Expected MainMenuUi.VersionText badge update!"

        print("\nALL STAGE 2 VERIFICATION ASSERTIONS PASSED!")
        return 0
    finally:
        if cleanup_after and work_dir.exists():
            shutil.rmtree(work_dir, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())
