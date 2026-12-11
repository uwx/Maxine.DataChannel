# Maxine.DataChannel

.NET bindings for [libdatachannel](https://github.com/paullouisageneau/libdatachannel), pinned to 0.25.0. The native C API and managed peer/data-channel API are independent of NFM World.

## Native library

Install libdatachannel 0.25.0 and make its shared library available to the .NET native loader (`datachannel.dll`, `libdatachannel.so`, or `libdatachannel.dylib`). The managed package does not bundle native binaries. Use matching architectures and builds with the features used by the application.

libdatachannel is MPL-2.0; its native dependencies have their own licenses. Applications distributing native binaries must include the applicable notices and comply with those licenses.

## Package

`dotnet pack src/Maxine.DataChannel/Maxine.DataChannel.csproj -c Release` creates the managed NuGet package. Native binaries are deliberately not included; package consumers must provide them separately.

### Publishing

Every push to `master` publishes a prerelease named `<VersionPrefix>-ci.<run number>.<attempt>` (currently `1.0.0-ci.1.1`). Set `VersionPrefix` in the project when starting a new release series. Push a `vMAJOR.MINOR.PATCH` tag for a stable package, or a tag such as `v1.2.3-rc.1` for a named prerelease. The `nuget.yml` workflow publishes through NuGet trusted publishing; no long-lived API key is needed.

On nuget.org, configure a trusted publishing policy for the eventual GitHub repository, workflow file `nuget.yml`, and package ID `Maxine.DataChannel`. Set the repository's `NUGET_USER` Actions secret to the NuGet account or organization username that owns the policy. Configure the policy to allow publishing new packages as well as new versions if this is the package's first release. See [NuGet trusted publishing](https://aka.ms/nuget/trusted-publishing).

WebRTC requires application-provided signaling to exchange SDP descriptions and ICE candidates. Callbacks run on native threads; applications should marshal work to their own execution context and bound their send queues.

The default libjuice ICE backend supports TURN over UDP. TCP/TLS TURN control connections require a libnice build; the documented native backend relays over UDP. Browser-side TURN behavior is independent of the server build.

See `src/Maxine.DataChannel/HighLevel/README.md` for signaling, lifecycle, and data channel usage. See `generator/README.md` for regenerating the C API from pinned upstream headers.
