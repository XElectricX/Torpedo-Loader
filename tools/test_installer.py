#!/usr/bin/env python3
"""
Automated verification suite for the single-file dist/TorpedoLoader-Installer.exe.

Tests every install, upgrade, mode-switch, game-update-recovery, and uninstall scenario
inside a temporary directory (.test_installer/) without touching any real game install:
  1. Verifies TORPEDO_LOADER_LAUNCHER_SIGNATURE_V1 is embedded in TorpediaModded.exe.
  2. Status on invalid folder -> 10 (STATUS_INVALID_FOLDER).
  3. Status on vanilla folder -> 11 (STATUS_NOT_INSTALLED).
  4. Install Standalone -> Torpedia.exe untouched byte-for-byte; ModLoader/* + TorpediaModded.exe match exact build.
  5. Upgrade Standalone -> stays Standalone, Torpedia.exe still untouched.
  6. Switch Standalone -> Ahwoo Integration -> Torpedia.exe is launcher, Torpedia.orig.exe is exact original v1 game.
  7. Upgrade Ahwoo -> Ahwoo -> Torpedia.orig.exe remains exact original v1 game.
  8. Game update recovery (Ahwoo mode) -> overwrite Torpedia.exe with v2 game -> status=14 (STATUS_GAME_UPDATED)
     -> Install Ahwoo -> stale v1 backup replaced with v2 game, new Torpedia.exe is launcher!
  9. Game update + Uninstall safety -> overwrite Torpedia.exe with v3 game -> status=14
     -> Uninstall -> v3 game is PRESERVED (NOT overwritten by old v2!), stale backup & loader files removed!
 10. Switch Ahwoo -> Standalone -> original v3 game restored to Torpedia.exe, ModLoader/* + TorpediaModded.exe present!
 11. Clean Uninstall from Standalone -> returns to exact byte-for-byte vanilla v3 game!
"""

import hashlib
import shutil
import subprocess
import sys
from pathlib import Path

STATUS_INVALID = 10
STATUS_NOT_INSTALLED = 11
STATUS_STANDALONE = 12
STATUS_AHWOO = 13
STATUS_GAME_UPDATED = 14


def sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def run_installer(installer: Path, *args: str) -> int:
    res = subprocess.run([str(installer), *args])
    return res.returncode


def main() -> int:
    repo = Path.cwd()
    installer = repo / "dist" / "TorpedoLoader-Installer.exe"
    built_launcher = repo / "src" / "TorpediaLauncher" / "bin" / "Release" / "TorpediaModded.exe"
    built_loader = repo / "src" / "TorpediaModLoader" / "bin" / "Release" / "net8.0" / "TorpediaModLoader.dll"
    built_harmony = repo / "lib" / "net10.0" / "0Harmony.dll"
    built_license = repo / "lib" / "net10.0" / "0Harmony.LICENSE.txt"

    assert installer.exists(), f"Missing {installer}"
    assert b"TORPEDO_LOADER_LAUNCHER_SIGNATURE_V1" in built_launcher.read_bytes(), (
        "Launcher binary signature marker was stripped!"
    )
    print("[OK] Verified launcher binary signature marker.")

    work = repo / ".test_installer"
    if work.exists():
        shutil.rmtree(work)

    try:
        empty_dir = work / "empty"
        empty_dir.mkdir(parents=True)
        assert run_installer(installer, "/status", str(empty_dir)) == STATUS_INVALID
        print("[OK] Invalid folder detected (STATUS_INVALID_FOLDER).")

        game_dir = work / "MockTorpedia"
        game_dir.mkdir(parents=True)
        fake_v1 = b"MZ" + b"TORPEDIA_MOCK_GAME_V1" * 1000
        fake_v2 = b"MZ" + b"TORPEDIA_MOCK_GAME_V2" * 1200
        fake_v3 = b"MZ" + b"TORPEDIA_MOCK_GAME_V3" * 1400

        main_exe = game_dir / "Torpedia.exe"
        orig_exe = game_dir / "Torpedia.orig.exe"
        modded_exe = game_dir / "TorpediaModded.exe"
        ml_dir = game_dir / "ModLoader"
        main_exe.write_bytes(fake_v1)

        # 3. Vanilla detection
        assert run_installer(installer, "/status", str(game_dir)) == STATUS_NOT_INSTALLED
        print("[OK] Vanilla folder detected (STATUS_NOT_INSTALLED).")

        # 4. Fresh Standalone install
        assert run_installer(installer, "/install-standalone", str(game_dir), "/quiet") == 0
        assert run_installer(installer, "/status", str(game_dir)) == STATUS_STANDALONE
        assert main_exe.read_bytes() == fake_v1, "Standalone mode modified Torpedia.exe!"
        assert not orig_exe.exists(), "Standalone mode should not create Torpedia.orig.exe!"
        assert sha256(modded_exe) == sha256(built_launcher)
        assert sha256(ml_dir / "TorpediaModLoader.dll") == sha256(built_loader)
        assert sha256(ml_dir / "0Harmony.dll") == sha256(built_harmony)
        assert sha256(ml_dir / "0Harmony.LICENSE.txt") == sha256(built_license)
        print("[OK] Standalone install verified (exact embedded payload match, Torpedia.exe untouched).")

        # 5. Upgrade Standalone
        assert run_installer(installer, "/install-standalone", str(game_dir), "/quiet") == 0
        assert run_installer(installer, "/status", str(game_dir)) == STATUS_STANDALONE
        assert main_exe.read_bytes() == fake_v1
        print("[OK] Standalone upgrade verified.")

        # 6. Switch Standalone -> Ahwoo Integration
        assert run_installer(installer, "/install-ahwoo", str(game_dir), "/quiet") == 0
        assert run_installer(installer, "/status", str(game_dir)) == STATUS_AHWOO
        assert orig_exe.read_bytes() == fake_v1
        assert sha256(main_exe) == sha256(built_launcher)
        assert sha256(modded_exe) == sha256(built_launcher)
        print("[OK] Standalone -> Ahwoo integration switch verified.")

        # 7. Upgrade Ahwoo -> Ahwoo
        assert run_installer(installer, "/install-ahwoo", str(game_dir), "/quiet") == 0
        assert run_installer(installer, "/status", str(game_dir)) == STATUS_AHWOO
        assert orig_exe.read_bytes() == fake_v1
        print("[OK] Ahwoo upgrade verified (Torpedia.orig.exe preserved).")

        # 8. Game update recovery (Ahwoo replaces Torpedia.exe with v2 while old v1 backup exists)
        main_exe.write_bytes(fake_v2)
        assert run_installer(installer, "/status", str(game_dir)) == STATUS_GAME_UPDATED
        print("[OK] Game update detected (STATUS_GAME_UPDATED).")

        assert run_installer(installer, "/install-ahwoo", str(game_dir), "/quiet") == 0
        assert run_installer(installer, "/status", str(game_dir)) == STATUS_AHWOO
        assert orig_exe.read_bytes() == fake_v2, "Stale v1 backup was NOT replaced with new v2 game!"
        assert sha256(main_exe) == sha256(built_launcher)
        print("[OK] Game update recovery verified (stale v1 replaced by v2 backup).")

        # 9. Game update + Uninstall safety (Ahwoo updates to v3, user clicks Uninstall)
        main_exe.write_bytes(fake_v3)
        assert run_installer(installer, "/status", str(game_dir)) == STATUS_GAME_UPDATED
        assert run_installer(installer, "/uninstall", str(game_dir), "/quiet") == 0
        assert run_installer(installer, "/status", str(game_dir)) == STATUS_NOT_INSTALLED
        assert main_exe.read_bytes() == fake_v3, "Uninstall overwrote newly updated v3 game with stale v2!"
        assert not orig_exe.exists()
        assert not modded_exe.exists()
        assert not ml_dir.exists()
        print("[OK] Game update + Uninstall safety verified (v3 game preserved, stale backup removed).")

        # 10. Install Ahwoo on v3, then switch Ahwoo -> Standalone
        assert run_installer(installer, "/install-ahwoo", str(game_dir), "/quiet") == 0
        assert run_installer(installer, "/status", str(game_dir)) == STATUS_AHWOO
        assert run_installer(installer, "/install-standalone", str(game_dir), "/quiet") == 0
        assert run_installer(installer, "/status", str(game_dir)) == STATUS_STANDALONE
        assert main_exe.read_bytes() == fake_v3
        assert not orig_exe.exists()
        assert modded_exe.exists()
        assert (ml_dir / "TorpediaModLoader.dll").exists()
        print("[OK] Ahwoo -> Standalone switch verified (v3 restored, TorpediaModded.exe kept).")

        # 11. Clean Uninstall from Standalone
        assert run_installer(installer, "/uninstall", str(game_dir), "/quiet") == 0
        assert run_installer(installer, "/status", str(game_dir)) == STATUS_NOT_INSTALLED
        assert main_exe.read_bytes() == fake_v3
        assert not orig_exe.exists()
        assert not modded_exe.exists()
        assert not ml_dir.exists()
        print("[OK] Clean Uninstall from Standalone verified.")

        print("\nALL 11 INSTALLER SCENARIOS PASSED!")
        return 0
    finally:
        if work.exists():
            shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())
