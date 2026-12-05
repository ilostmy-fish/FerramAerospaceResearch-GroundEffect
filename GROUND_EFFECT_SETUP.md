# Ground-effect fork setup

Branch: `master`, recreated from upstream commit `8c4ed896` on the FAR v0.17 Maxwell line. The ground-effect changes are local until committed and pushed. Solution: `FerramAerospaceResearch-GroundEffect.sln` in Rider; it already contains FerramAerospaceResearch, FerramAerospaceResearch.Base and ferramGraph.

Use `C:\KSP\Kerbal Space Program (far-ge)` for build references, explicit deployment, and in-game tests. The ignored local `Directory.Build.props.user` sets `KSP_DIR_BUILD` to that path. Keep `KSP_DIR_INSTALL` blank because the upstream automatic install target removes the destination FAR game directory. Ordinary Debug/Release/Profiling builds reconstruct this repository's generated `GameData/FerramAerospaceResearch-GroundEffect` package from `PackageAssets/FerramAerospaceResearch` plus the three compiled assemblies and current Unity shader bundles. No installed copy of FAR is needed. The assembly names, project names, configuration nodes, and shader identifiers remain unchanged. Edit static resources in `PackageAssets`, not the generated package.

The Rider run configurations are `Build Debug`, `Release and Unit Tests`, `Build & Deploy to (far-ge)`, and `Build, Deploy & Launch (far-ge)`. Deployment targets only the dedicated game and backs up both the old-name and new-name FAR directories, as well as legacy FARGE2.dll if present and explicitly requested, before copying the complete package. Do not keep both FAR versions installed.

Terminal equivalents:

```powershell
dotnet build .\FerramAerospaceResearch-GroundEffect.sln -c Debug --nologo
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\ground-effect-dev.ps1 -Configuration Release -UnitTests
# Explicit opt-in, only when KSP is closed:
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\ground-effect-dev.ps1 -Configuration Release -Deploy -DisableLegacyFarge
```

The unit suite lives in `KspTests/FerramAerospaceResearch.UnitTests`. The in-game runner uses the ignored `KspTests/FerramAerospaceResearch.KspTests.Run/ksptest.json` to select the dedicated game. A `KSPDIR` environment override takes precedence at runtime. Deploy the fork to that instance before running its in-game tests. The runner launches KSP in a separate sandbox save as described in `KspTests/README.md`. Use the same FAR build for both sides of a ground-effect comparison.

Begin implementation by reading `AGENTS.md` and `AGENTS_NOTES.md`. The intended design is a built-in FAR coefficient-level ground-effect correction, with no FARGE dependency, ad hoc vessel-center/wingtip heuristic, or additional physics raycasts. Later settings belong in FAR's own menus. The initial ground-effect prototype is implemented; see AGENTS_NOTES.md for the validation history and remaining work.
