#!/usr/bin/env python3
"""
Scaffolds a new C# code mod project under mods/<mod_id>/ using the Torpedia.ModSdk.
"""

import argparse
import re
import sys
from pathlib import Path

MOD_ID_PATTERN = re.compile(r"^[a-z][a-z0-9._-]{2,63}$")


def to_pascal_case(mod_id: str) -> str:
    parts = re.split(r"[._-]+", mod_id)
    return "".join(p[:1].upper() + p[1:] for p in parts if p)


def validate_mod_id(mod_id: str) -> None:
    if mod_id == "core":
        raise ValueError("Mod ID 'core' is reserved by Torpedia.")
    if not MOD_ID_PATTERN.match(mod_id):
        raise ValueError(
            f"Invalid mod ID '{mod_id}': must be 3..64 chars of lowercase [a-z0-9._-] starting with a letter."
        )


def scaffold_mod(
    out_root: Path,
    mod_id: str,
    name: str,
    author: str,
    description: str,
    version: str,
) -> Path:
    validate_mod_id(mod_id)
    pascal = to_pascal_case(mod_id)
    mod_dir = out_root / mod_id
    if mod_dir.exists():
        raise FileExistsError(f"Target mod directory already exists: {mod_dir}")

    mod_dir.mkdir(parents=True, exist_ok=False)

    # Compute relative path from mod_dir back to repo root sdk/
    repo_root = Path(__file__).resolve().parent.parent
    try:
        rel_to_root = Path(
            *([".."] * len(mod_dir.resolve().relative_to(repo_root).parts))
        )
        sdk_rel = str(rel_to_root / "sdk").replace("/", "\\")
    except ValueError:
        sdk_rel = str((repo_root / "sdk").resolve())

    (mod_dir / "NuGet.Config").write_text(
        '<?xml version="1.0" encoding="utf-8"?>\n'
        "<configuration>\n"
        "  <packageSources>\n"
        "    <clear />\n"
        "  </packageSources>\n"
        "</configuration>\n",
        encoding="utf-8",
    )

    (mod_dir / "mod.toml").write_text(
        f'id = "{mod_id}"\n'
        f'name = "{name}"\n'
        f'version = "{version}"\n'
        f'author = "{author}"\n'
        f'description = "{description}"\n'
        'required_game_version = ">= 0.1.6021"\n'
        "assets = []\n",
        encoding="utf-8",
    )

    (mod_dir / f"{pascal}.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk">\n'
        f'  <Import Project="{sdk_rel}\\Torpedia.ModSdk.props" />\n\n'
        "  <PropertyGroup>\n"
        f"    <ModId>{mod_id}</ModId>\n"
        f"    <AssemblyName>{pascal}</AssemblyName>\n"
        f"    <RootNamespace>{pascal}</RootNamespace>\n"
        "  </PropertyGroup>\n\n"
        f'  <Import Project="{sdk_rel}\\Torpedia.ModSdk.targets" />\n'
        "</Project>\n",
        encoding="utf-8",
    )

    (mod_dir / f"{pascal}Mod.cs").write_text(
        "using HarmonyLib;\n"
        "using Torpedia.ModLoader;\n\n"
        f"namespace {pascal};\n\n"
        "/// <summary>\n"
        f"/// Entrypoint for {name}. Inheriting from TorpediaMod automatically applies all\n"
        "/// [HarmonyPatch] classes in this assembly and calls OnLoad() / OnGameLoaded().\n"
        "/// </summary>\n"
        f"public sealed class {pascal}Mod : TorpediaMod\n"
        "{\n"
        "    // Runs during early boot after XML Defs are parsed and Harmony patches are applied.\n"
        "    protected override void OnLoad()\n"
        "    {\n"
        '        Log.Info($"Initialized {Mod.Name} v{Mod.Version}!");\n'
        "    }\n\n"
        "    // Runs at the end of GameBoot.Load() once all UI panels and game managers are ready.\n"
        "    public override void OnGameLoaded()\n"
        "    {\n"
        '        Log.Info($"{Mod.Name} ready (GameBoot finished).");\n'
        "    }\n"
        "}\n",
        encoding="utf-8",
    )

    return mod_dir


def main() -> int:
    parser = argparse.ArgumentParser(description="Scaffold a new C# mod project for Torpedia")
    parser.add_argument("--id", required=True, help="Mod ID (3..64 lowercase [a-z0-9._-], starting with a letter)")
    parser.add_argument("--name", required=True, help="Display name for mod.toml")
    parser.add_argument("--author", default="ModAuthor", help="Author name")
    parser.add_argument("--description", default="Custom C# mod for Torpedia.", help="Short mod description")
    parser.add_argument("--version", default="0.1.0", help="MAJOR.MINOR.PATCH version (default: 0.1.0)")
    parser.add_argument("--out-root", type=Path, default=Path("mods"), help="Parent directory (default: mods)")
    args = parser.parse_args()

    mod_dir = scaffold_mod(
        out_root=args.out_root,
        mod_id=args.id,
        name=args.name,
        author=args.author,
        description=args.description,
        version=args.version,
    )
    print(f"Scaffolded C# mod project at: {mod_dir}")
    print(f"Build & stage with: dotnet build \"{mod_dir}\" -c Release")
    return 0


if __name__ == "__main__":
    sys.exit(main())
