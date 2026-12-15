# PyroWave – built libraries

PyroWave is the low-latency codec Valve ships in Steam Remote Play for the local network, by Hans-Kristian Arntzen
(<https://github.com/Themaister/pyrowave>, MIT – `LICENSE.txt`). Matgate core uses it for the picture `pyrowave` on the direct
connection of a desk session in the local network (`docs/thixdesk-plan.md`, step 15; binding: `Mat.Remote.Screen/Video/Pyrowave.cs`).

| Folder        | File              | Built on                              |
|---------------|-------------------|---------------------------------------|
| `win-x64`     | `pyrowave.dll`    | windows-2022, MSVC, static C runtime  |
| `linux-x64`   | `libpyrowave.so`  | ubuntu-22.04 (glibc 2.34), static libstdc++ |
| `linux-arm64` | `libpyrowave.so`  | ubuntu-22.04-arm, static libstdc++    |
| `osx-arm64`   | `libpyrowave.dylib` | macos-15, upstream's Metal port (`metal/`), macOS 12+, ad hoc signed |

**macOS** uses upstream's Metal port, not the Vulkan library: Apple silicon only (it needs an Apple7 GPU, M1 or later), so an Intel Mac
has no build and a session there stays on H.264. The port decodes only into Metal textures; `build/metal-cpu-decode.patch` adds
`pyrowave_decoder_decode_cpu_buffer_synchronous` with the Vulkan library's signature (decode into three shared r8Unorm textures kept with
the decoder, wait, copy out), so `Pyrowave.cs` binds the same functions everywhere. `build/metal-roundtrip.c` is a round trip in C
(1080p NV12 in, YUV420P out, PSNR); the hosted macOS runner has no Apple7 GPU, so it and `PyrowaveTests` only count on a real Mac:

```sh
clang -O2 native/pyrowave/build/metal-roundtrip.c -o metal-roundtrip && ./metal-roundtrip native/pyrowave/osx-arm64/libpyrowave.dylib
```

Measured on a Mac mini (Apple M6, 15.12.2026): 1080p, luma PSNR above 72 dB, about 1.9 ms to encode and 3 ms to decode a picture
(CPU copies included).

`SOURCE` names the upstream commit. To update:

1. Change `PYROWAVE_COMMIT` (and `GRANITE_COMMIT`, from upstream's `checkout_granite.sh`) in `.github/workflows/pyrowave-native.yml` and push.
   The macOS job applies `build/metal-cpu-decode.patch` to `metal/`; when it no longer applies, make it again against the new
   `metal/pyrowave_decoder.mm` (`git diff metal > native/pyrowave/build/metal-cpu-decode.patch` in an upstream checkout).
2. When the run is green (the Linux jobs load the library on lavapipe; the round trip itself needs a graphics card), download its artifacts `pyrowave-<rid>` into these folders
   (`gh run download <run> -n pyrowave-win-x64 -D native/pyrowave/win-x64`, …), put the new commit into `SOURCE`, and drop the
   per-folder `LICENSE.pyrowave.txt`/`SOURCE` copies the artifacts bring.
3. Run the round trip on a machine with a graphics card:
   `cd tests/unit/Video.Tests && dotnet test -c Release --filter-class "Matgate.Display.Video.Tests.PyrowaveTests"`.

`Mat.Remote.Screen.csproj` copies the library of the system being built for next to every program that references it (the agent,
ThixDesk, the tests). It picks the library by the runtime identifier the program is published for (`-r`); since libraries are built
without one by default, `Mat.Remote.Screen` and every project between it and a program set `IsRidAgnostic` to false (Mat.Agent here,
MatDesk.Core in ThixDesk) - otherwise an osx-arm64 or linux-arm64 program built on another machine got the library of that machine.
