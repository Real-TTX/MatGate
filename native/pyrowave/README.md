# PyroWave – built libraries

PyroWave is the low-latency codec Valve ships in Steam Remote Play for the local network, by Hans-Kristian Arntzen
(<https://github.com/Themaister/pyrowave>, MIT – `LICENSE.txt`). Matgate core uses it for the picture `pyrowave` on the direct
connection of a desk session in the local network (`docs/thixdesk-plan.md`, step 15; binding: `Mat.Remote.Screen/Video/Pyrowave.cs`).

| Folder        | File              | Built on                              |
|---------------|-------------------|---------------------------------------|
| `win-x64`     | `pyrowave.dll`    | windows-2022, MSVC, static C runtime  |
| `linux-x64`   | `libpyrowave.so`  | ubuntu-22.04 (glibc 2.34), static libstdc++ |
| `linux-arm64` | `libpyrowave.so`  | ubuntu-22.04-arm, static libstdc++    |

No macOS build yet (upstream's Metal port has a different decode API): on a Mac the codec is unavailable and a session stays on H.264.

`SOURCE` names the upstream commit. To update:

1. Change `PYROWAVE_COMMIT` (and `GRANITE_COMMIT`, from upstream's `checkout_granite.sh`) in `.github/workflows/pyrowave-native.yml` and push.
2. When the run is green (the Linux jobs load the library on lavapipe; the round trip itself needs a graphics card), download its artifacts `pyrowave-<rid>` into these folders
   (`gh run download <run> -n pyrowave-win-x64 -D native/pyrowave/win-x64`, …), put the new commit into `SOURCE`, and drop the
   per-folder `LICENSE.pyrowave.txt`/`SOURCE` copies the artifacts bring.
3. Run the round trip on a machine with a graphics card:
   `cd tests/unit/Video.Tests && dotnet test -c Release --filter-class "Matgate.Display.Video.Tests.PyrowaveTests"`.

`Mat.Remote.Screen.csproj` copies the library of the system being built for next to every program that references it (the agent,
ThixDesk, the tests).
