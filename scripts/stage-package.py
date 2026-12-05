"""Assemble the complete FAR GameData directory from repository assets and built assemblies."""
import argparse
from pathlib import Path
import shutil
import tempfile

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "PackageAssets" / "FerramAerospaceResearch"
PACKAGE = ROOT / "GameData" / "FerramAerospaceResearch-GroundEffect"
ASSEMBLIES = ("FerramAerospaceResearch", "FerramAerospaceResearch.Base", "ferramGraph")
SHADERS = ("farshaders_linux.far", "farshaders_macosx.far", "farshaders_windows.far")
REQUIRED = (
    "FAR.version", "FARAeroData.cfg", "FARAeroStress.cfg", "FARAnimOverrides.cfg",
    "FARConfig.cfg", "FARDifficultyPresets.cfg", "FARPartModuleTransformExceptions.cfg",
    "FARPM.cfg", "FARVoxelGeometryOverrides.cfg", "FerramAerospaceResearch.cfg",
    "speedometerReplacement.cfg", "stockEngineGimbalIncrease.cfg", "_FARPartModule.cfg",
    "Localization/Localization.cfg", "Localization/Localization_de-de.cfg",
    "Localization/Localization_ru.cfg", "Localization/Localization_zh-cn.cfg",
    "Plugins/PluginData/FerramAerospaceResearch/config.xml",
    "RealChuteLite/RealChuteLite.cfg", "RealChuteLite/Sounds/sound_parachute_cut.wav",
    "RealChuteLite/Sounds/sound_parachute_repack.wav", "Textures/icon_button_blizzy.png",
    "Textures/icon_button_stock.png", "Textures/sprite_debug_voxel.png",
)


def require_file(path):
    if not path.is_file() or path.stat().st_size == 0:
        raise FileNotFoundError(f"Missing or empty package input: {path}")


def stage(target_dir, package=PACKAGE, source=SOURCE):
    """Build a fresh tree; leave the previous package intact if inputs/copy fail."""
    target_dir = Path(target_dir).resolve()
    package = Path(package)
    source = Path(source)
    for relative in REQUIRED:
        require_file(source / relative)
    for name in ASSEMBLIES:
        require_file(target_dir / (name + ".dll"))
    # Use the current checked-in Unity export when available; the package
    # source also contains all three prebuilt bundles for a clean checkout.
    bundles = ROOT / "Unity" / "FerramAerospaceResearch" / "AssetBundles"
    shader_sources = {}
    for name in SHADERS:
        candidate = bundles / name
        shader_sources[name] = candidate if candidate.is_file() else source / "Assets" / name
        require_file(shader_sources[name])

    package.parent.mkdir(parents=True, exist_ok=True)
    temp = Path(tempfile.mkdtemp(prefix=".far-stage-", dir=package.parent))
    fresh = temp / "new"
    previous = temp / "previous"
    committed = False
    try:
        shutil.copytree(source, fresh)
        plugins = fresh / "Plugins"
        plugins.mkdir(parents=True, exist_ok=True)
        for name in ASSEMBLIES:
            shutil.copy2(target_dir / (name + ".dll"), plugins)
            for suffix in (".pdb", ".dll.mdb"):
                symbol = target_dir / (name + suffix)
                if symbol.is_file():
                    shutil.copy2(symbol, plugins)
        assets = fresh / "Assets"
        assets.mkdir(parents=True, exist_ok=True)
        for name, path in shader_sources.items():
            shutil.copy2(path, assets / name)
        if package.exists():
            package.rename(previous)
        try:
            fresh.rename(package)
            committed = True
        except BaseException:
            if previous.exists():
                # If restoration itself fails, retain the backup rather
                # than removing the only intact previous package.
                previous.rename(package)
            raise
    finally:
        if previous.exists() and not committed:
            print(f"FAR: previous package retained at {previous}")
        else:
            shutil.rmtree(temp)
    print(f"FAR: staged complete package at {package}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--target-path", required=True, type=Path)
    parser.add_argument("--package-folder", default=PACKAGE.name)
    args = parser.parse_args()
    # Never let a misconfigured build property redirect replacement of
    # the generated directory into source assets or another mod.
    if args.package_folder != PACKAGE.name:
        parser.error(f"Expected package folder {PACKAGE.name!r}")
    if args.target_path.name != "FerramAerospaceResearch.dll":
        parser.error("Expected the main FAR project target path")
    stage(args.target_path.parent)
