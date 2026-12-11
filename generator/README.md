# Native binding generation (libdatachannel C API)

`../src/Maxine.DataChannel/Native/Rtc.cs` is generated — do not edit it by hand. Regenerate it with
ClangSharpPInvokeGenerator from the pinned upstream headers vendored in this
repository. No system Clang install is needed: the generator tool package
bundles libclang/libClangSharp (on Windows it picks up the MSVC
`stdbool.h`/`stdint.h` headers via libclang's driver detection, which only
contributes the standard integer/`bool` typedefs).

## Pin

| Item | Value |
|---|---|
| Upstream | [paullouisageneau/libdatachannel](https://github.com/paullouisageneau/libdatachannel) |
| Release | v0.25.0 (tag `v0.25.0`, commit `af4d275e6a61ba3da7ed83dec8d2edb63f51a2bc`) |
| Headers | `../native/headers/rtc/rtc.h`, `../native/headers/rtc/version.h` (verbatim from the v0.25.0 source archive, LF form; the windows-x64 release zip carries the same text with CRLF endings) |
| Source archive SHA-256 | `319a49bce81255bbac4ee28d1e3a8e12b1466030705319de4a4ed566541dc34a` |
| Windows-x64 release zip SHA-256 | `9b7b0bc1446af329290adccde2bc17034991b09ec23321e64115ac8fd9330e52` |
| Generator | ClangSharpPInvokeGenerator **23.1.5** (Clang 23.1.5, commit `392dfff97d29b59d77e5cac6d4b6ef2585fe7117`), pinned in `../.config/dotnet-tools.json` |
| License | MPL-2.0 — see `../native/LICENSE-libdatachannel.txt` and the header prepended to the generated file (`header.txt`) |

Full machine-readable pin: `upstream.json`.

## Regenerate

Prerequisite: .NET SDK (any SDK that can restore the pinned tool; the tool
itself is a `dotnet tool`, no project build of this library is involved).

```powershell
# Windows, from anywhere:
Maxine.DataChannel/generator/generate.ps1
```

```sh
# Linux/macOS, from anywhere:
sh Maxine.DataChannel/generator/generate.sh
```

Both scripts `cd` to `Maxine.DataChannel/`, run `dotnet tool restore` (installs
the pinned generator from the local tool manifest), verify the generator
reports version 23.1.5, and run it with the response file
`ClangSharpPInvokeGenerator.rsp`. A globally installed
`ClangSharpPInvokeGenerator` 23.1.5 (`dotnet tool install -g
ClangSharpPInvokeGenerator --version 23.1.5`) works as an alternative to the
local manifest.

Manual equivalent, run from `Maxine.DataChannel/`:

```sh
dotnet tool restore
dotnet tool run ClangSharpPInvokeGenerator -- @generator/ClangSharpPInvokeGenerator.rsp
```

## Configuration (`ClangSharpPInvokeGenerator.rsp`)

Paths in the response file are relative to `Maxine.DataChannel/`.

| Option | Value | Meaning |
|---|---|---|
| `-x c` | C mode | Parse as C (the header is the C API; `extern "C"` guards stay inert) |
| `-f` ×2 | `native/headers/rtc/rtc.h`, `native/headers/rtc/version.h` | Both files are inputs, so the `RTC_VERSION*` macros from `version.h` are bound too (passing only `rtc.h` drops them) |
| `-I` | `native/headers/rtc` | Resolves `#include "version.h"` |
| `-D RTC_ENABLE_MEDIA=1` | media on | Default in the header; pinned explicitly so all media/track/packetizer APIs are generated |
| `-D RTC_ENABLE_WEBSOCKET=1` | WebSocket on | Default in the header; pinned explicitly so WebSocket/WebSocketServer APIs are generated |
| `-n` | `Maxine.DataChannel.Native` | Generated namespace |
| `-m` | `Rtc` | Generated `public static unsafe partial class Rtc` |
| `-l` | `datachannel` | `DllImport` library name (matches the native library; no `lib` prefix / extension is added by design) |
| `-o` | `src/Maxine.DataChannel/Native/Rtc.cs` | Single-file output (default file mode), inside the project directory so the SDK-style project's default glob includes it. Multi-file output splits types into files that would lack the `using` directives their `[NativeTypeName]` attributes need unless the consuming project supplies global usings, so single-file is deliberate |
| `-hf` | `generator/header.txt` | Copyright/MPL + provenance header prepended to the generated file |
| `-c codegen=default` | — | Function-pointer codegen: callback typedefs become unmanaged Cdecl function pointers |
| `-g macro-bindings` | on | Object-like `#define` constants (`RTC_ERR_*`, `RTC_DEFAULT_*`, `RTC_VERSION*`) become `const` fields on `Rtc` |
| `--log exclusions` | on | Prints any excluded declarations to the console during generation (currently none) |

## Deliberate choices

- Method, type, and enum-member names keep their C names (`rtcCreatePeerConnection`,
  `rtcConfiguration`, `RTC_CONNECTED`, …): no prefix stripping. The generated surface
  therefore mirrors `rtc.h` and the DLL exports 1:1.
- `CAPI_STDCALL` is not defined, matching upstream release builds: imports use
  `CallingConvention.Cdecl`.
- C `_Bool` fields/returns map to `byte`, as generated. Callback parameters are
  unmanaged Cdecl function pointers (see the `NativeTypeName` annotation on each
  parameter for the original `rtc*CallbackFunc` typedef name).

## Updating the pin

1. Download the new release tarball and windows-x64 zip; verify their SHA-256
   digests against the GitHub release assets.
2. Copy `include/rtc/rtc.h` and `include/rtc/version.h` from the source
   tarball into `../native/headers/rtc/` (LF form, as shipped in git) and
   `LICENSE` to `../native/LICENSE-libdatachannel.txt`.
3. Update `upstream.json` (version, tag, commit, digests) and the version
   recorded in `header.txt` and in the scripts' version check if the
   generator version changes.
4. Regenerate (above) and re-check that every `RTC_C_EXPORT` declaration in
   the new `rtc.h` has a matching `DllImport` and that the import set still
   matches the new DLL's exports.
5. Review the diff of `../src/Maxine.DataChannel/Native/Rtc.cs` before committing.