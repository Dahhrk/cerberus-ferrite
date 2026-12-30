# cerberus-ferrite

In-process observability for Rust servers on the Ferrite engine (.NET 11, `new-engine` branch).

Proof-of-concept stage: a preload agent that uses Ferrite's official modding surface
(`preload/` + `PreloadContext.PatchAssembly`) to weave measurement probes into game
assemblies as they load, and serves live telemetry over HTTP from inside the server process.

## Status

Validated end-to-end on server build 133097 (2026-12-30):

- preloader discovery and lifecycle events work as documented
- Cecil probes woven into `ServerMgr.Update`/`FixedUpdate`/`LateUpdate`/`Initialize` and
  `Bootstrap.Init_Tier0`/`StartServer` fire at runtime
- patched assemblies cache correctly in `local/preload/patched/`
- measured 253/sec `ServerMgr.Update` against the 256 fps target and 16.8/sec
  `FixedUpdate` against the documented 16 Hz fixed tick

## Build

Requires .NET 11 SDK. References resolve against a local server install (default `C:\rust-ferrite`).

```
dotnet build -c Release src/Cerberus.Ferrite.Preloader
cp src/Cerberus.Ferrite.Preloader/bin/Release/net11.0/Cerberus.Ferrite.Preloader.dll <server>/preload/
```

Metrics endpoint: `http://127.0.0.1:28099/metrics` while the server runs.
