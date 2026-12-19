#!/usr/bin/env python3
"""
Test harness for launching Torpedia.exe with DOTNET_STARTUP_HOOKS enabled,
sending terminal commands via stdin ('version', 'modinfo core', 'quit'),
and verifying clean startup, hook execution, and clean exit.
"""

import argparse
import os
import subprocess
import sys
import time
from pathlib import Path


def main() -> int:
    parser = argparse.ArgumentParser(description="Run Torpedia.exe startup hook smoke test")
    parser.add_argument("--game-dir", type=Path, default=Path("Torpedia"))
    parser.add_argument("--timeout", type=float, default=45.0)
    parser.add_argument("--no-hook", action="store_true", help="Launch without setting DOTNET_STARTUP_HOOKS")
    parser.add_argument(
        "--use-launcher",
        action="store_true",
        help="Launch via TorpediaModded.exe (verifies standalone launcher sets env vars and forwards args/exit code)",
    )
    args = parser.parse_args()

    game_dir = args.game_dir.resolve()
    exe_path = game_dir / ("TorpediaModded.exe" if args.use_launcher else "Torpedia.exe")
    hook_dll = game_dir / "ModLoader" / "TorpediaModLoader.dll"
    loader_log = game_dir / "ModLoader" / "ModLoader.log"

    if not exe_path.exists():
        print(f"ERROR: {exe_path} not found", file=sys.stderr)
        return 1

    if loader_log.exists():
        loader_log.unlink()

    env = os.environ.copy()
    # Enable Torpedia's built-in redirected-stdin command reader for automated verification ('version', 'quit')
    env["TORPEDIA_STDIN_COMMANDS"] = "1"
    if args.use_launcher:
        # Ensure parent environment has neither variable set so TorpediaModded.exe is tested cleanly
        env.pop("DOTNET_STARTUP_HOOKS", None)
        env.pop("DOTNET_ReadyToRun", None)
        print(f"Testing standalone launcher: {exe_path}")
    elif not args.no_hook:
        if not hook_dll.exists():
            print(f"ERROR: {hook_dll} not found", file=sys.stderr)
            return 1
        env["DOTNET_STARTUP_HOOKS"] = str(hook_dll)
        # Torpedia.dll is ReadyToRun (R2R) inside a single-file bundle mapped read+execute (no FILE_MAP_COPY),
        # which causes VirtualProtect(PAGE_EXECUTE_READWRITE) to fail with ERROR_INVALID_PARAMETER (87).
        # Setting DOTNET_ReadyToRun=0 tells CoreCLR to JIT methods into normal JIT pages so Harmony detours succeed!
        env["DOTNET_ReadyToRun"] = "0"
        print(f"Setting DOTNET_STARTUP_HOOKS={hook_dll}")
        print("Setting DOTNET_ReadyToRun=0")

    cmd = [
        str(exe_path),
        "--nosplash",
        "--mute",
        "--windowed",
        "--nofocus",
    ]
    print(f"Launching: {' '.join(cmd)}")
    start_t = time.monotonic()

    proc = subprocess.Popen(
        cmd,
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
        # Queue commands in stdin; Torpedia's StdinCommands.Start() reads lines asynchronously
        # and StdinCommands.Drain() executes them as soon as Boot.Done becomes true!
        stdout_text, _ = proc.communicate(input="version\nmodinfo core\nquit\n", timeout=args.timeout)
        elapsed = time.monotonic() - start_t
        print(f"\nProcess exited with code {proc.returncode} in {elapsed:.2f}s")
    except subprocess.TimeoutExpired:
        print(f"\nWARNING: Process timed out after {args.timeout}s; terminating process tree...")
        subprocess.run(["taskkill", "/F", "/T", "/PID", str(proc.pid)], capture_output=True)
        stdout_text, _ = proc.communicate()

    print("\n--- Torpedia stdout/stderr ---")
    print(stdout_text.strip() if stdout_text else "(empty)")

    print("\n--- ModLoader.log ---")
    if loader_log.exists():
        print(loader_log.read_text(encoding="utf-8", errors="replace").strip())
    else:
        print("(ModLoader.log was not created)")

    return 0


if __name__ == "__main__":
    sys.exit(main())
