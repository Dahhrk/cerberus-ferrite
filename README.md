# cerberus-ferrite

Always-on observability agent for Ferrite, the new Rust server engine.

The Rust server is a black box. When it hitches, operators guess: the map, a
plugin, entity count, the hardware. cerberus-ferrite sits inside the server
process through Facepunch's official preload surface, weaves timing probes
into game methods as they load, and answers the questions operators actually
ask over HTTP, in JSON and Prometheus formats.

**Status: proof of concept.** The core bet is validated end to end against
live Ferrite servers on Windows and Linux, including coexistence with
Carbon and a full Pterodactyl panel deployment (see
[docs/pterodactyl.md](docs/pterodactyl.md) - panel argument mangling will
break a Ferrite boot in ways that look like engine bugs; read it before
deploying). The probe set is deliberately small. Configuration is two
environment variables, `CERBERUS_PORT` and `CERBERUS_BIND`.

## What it measures today

- Per-method hit counts, wall time, and latency histograms for the frame
  loop, fixed tick, network message handling, entity spawn/destroy, and the
  save pipeline (including compiler-generated save coroutines). Histograms
  are Prometheus-native, so `histogram_quantile(0.99, ...)` answers "how
  bad are the spikes" instead of "what is the average".
- A spike event log: any probed call over the threshold (default 50ms) is
  recorded with method, exact duration and utc timestamp, so "the server
  hitched at 14:32" becomes a list of what hitched, when, and by how much
  instead of a feeling.
- Per-type entity breakdown: exactly which entity classes compose the
  server (trees, doors, deployables, electricity), read live out of the
  game's own entity set.
- Game state read out of the running server: players, sleepers, persistent
  entity count, the game's own death/spawn/position counters, and the
  network sleep system's disabled collider/behaviour totals.
- Process vitals: private bytes, working set, GC heap and collections per
  generation, total CPU, thread count, uptime.

Measured steady state on an idle worldsize-1000 server: `ServerMgr.Update`
at 237/sec against the engine's 256 fps cap, `ServerMgr.FixedUpdate` at
16.2/sec against the documented 16 Hz fixed tick, 93.7% of frames under
0.5ms - with a single frame in the 100-250ms band, the kind of hitch that
averages hide and histograms catch. A manual save of 918 entities measured
34.5ms end to end through the synchronous save path.

## How it works

Ferrite ships a first-party modding surface: assemblies in the server's
`preload/` folder run before the game and can register Cecil-based patches
against any game assembly through `PreloadContext.PatchAssembly`. Patched
assemblies are cached under `local/preload/patched` and the cache key covers
the combination of preloaders, so multiple agents compose without conflict.

cerberus-ferrite uses that surface to insert an Enter/Exit probe pair at
every return path of targeted methods. Two structural details matter:

- Exception regions, branches and leave instructions that reference a
  `ret` instruction are retargeted onto the probe block, so methods with
  `using` and try/finally stay valid IL.
- All short branches are expanded before weaving. Cecil does not widen
  short branches when a method body grows, and any branch near the 127
  byte range limit corrupts silently on write.

`tools/WeaveValidator` JIT-compiles every method of a patched assembly
without booting the server. It catches invalid IL in seconds, including
methods that only execute on rare live paths such as player connect.

## Overhead

`tools/ProbeBench` measures the probe pair directly: ~75ns per probed call
single-threaded on a Ryzen 9 5950X, histogram bucketing included. The
current probe set fires at frame and tick rate, which costs on the order
of 20us of CPU per second, well under 0.01% of one core. Cache-line
contention on a probe shared across 8 threads costs roughly a third of
throughput, so dense probing of hot multi-threaded methods will want
padded counters in a future increment.

## Configuration

Environment variables, read at server start:

- `CERBERUS_PORT` - metrics port, default 28099
- `CERBERUS_BIND` - bind address, default 127.0.0.1. Loopback is the safe
  default; the endpoint is unauthenticated, so binding wider exposes live
  server internals to anyone who can reach the port
- `CERBERUS_SPIKE_MS` - spike event threshold in milliseconds, default 50
- `CERBERUS_PROBES_FILE` - path to a probe config file, overrides discovery

Probe targets are configurable. Drop a `cerberus-probes.txt` in the server
root (or `preload/`) with one rule per line to replace the built-in set:

```
# Type:Method weaves that method plus its coroutine state machine if any
ServerMgr:Update
ServerMgr:FixedUpdate
SaveRestore:Save
# Type:* weaves every method of the type
BaseEntity:*
```

The file's hash joins the patch cache key, so editing it forces a clean
repatch on next boot. On a panel you can write this file through the file
manager, no shell needed.

## Endpoints

Once running, the agent listens on `127.0.0.1:28099`:

- `/metrics` - Prometheus text exposition format, scrape-ready
- `/json` - the same data as one JSON document, including the spike log
- `/probes` - per-method probe detail as JSON

A ready Grafana dashboard (`grafana/dashboard.json`) and Prometheus
alert rules (`grafana/prometheus-alerts.yaml`) ship in the repo. See
[docs/monitoring.md](docs/monitoring.md) for the ten-minute setup.

## Building

Requires the .NET 11 SDK and a local copy of the Ferrite dedicated server
(SteamCMD, app 258550, branch `new-engine`).

```
dotnet build src/Cerberus.Ferrite.Preloader -c Release /p:FerriteBin="D:\path\to\rust\bin"
```

`FerriteBin` defaults to `C:\rust-ferrite\bin` and points at the server's
managed assembly folder.

## Running

Bare metal Linux, from the server root:

```
curl -sL https://raw.githubusercontent.com/Dahhrk/cerberus-ferrite/master/scripts/install.sh | sh
```

On a panel (Pterodactyl and friends), read
[docs/pterodactyl.md](docs/pterodactyl.md) first - the wrapper pattern in
there is not optional decoration, it is what makes the server boot at all
on common panel shapes.

Manually: copy `Cerberus.Ferrite.Preloader.dll` into the server's
`preload/` folder and start the server as usual. Verify in the log:

```
Preloader Cerberus.Ferrite.Preloader ... from preload/Cerberus.Ferrite.Preloader.dll
[preload Cerberus.Ferrite.Preloader] metrics listening on 127.0.0.1:28099
[preload Cerberus.Ferrite.Preloader] woven timing probe into ServerMgr.Update
```

When bumping the weave, bump the cache key in `Preloader.cs` as well or the
engine will reuse stale patched assemblies from `local/preload/patched`.

## Carbon compatibility

Validated against Carbon 3.1.1393 (edge_ferrite_build). Both preloaders
patch `Assembly-CSharp` and the engine composes both patch sets into one
cached assembly:

```
Assembly-CSharp patched by Carbon.Ferrite, Cerberus.Ferrite.Preloader
```

No configuration is needed; drop both DLLs in `preload/` and start the
server.

## Repository layout

- `src/Cerberus.Ferrite.Preloader` - the agent itself
- `tools/WeaveValidator` - offline IL/JIT validation for patched assemblies
- `tools/ProbeBench` - probe overhead microbenchmark
- `tools/BuildDiff` - diff two engine builds, validate probe targets survive an update
- `grafana` - importable dashboard and Prometheus alert rules
- `pterodactyl` - importable panel egg for the new-engine branch

## License

MIT
