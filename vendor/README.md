# vendor

`package.ps1` expects the official BepInEx 6 IL2CPP build here, unmodified:

    BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793+dbc82f0.zip  (34,339,235 bytes)
    https://builds.bepinex.dev/projects/bepinex_be/793/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793%2Bdbc82f0.zip

It is not committed (size). Bumping the BepInEx build means re-testing the interop fix
patcher, since that works around an Il2CppInterop bug that a newer build may fix or change.
