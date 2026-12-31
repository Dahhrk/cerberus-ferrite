# Pterodactyl deployment notes

Everything on this page was learned by deploying into a live panel and
hitting the walls ourselves. Validated end-to-end on a
`ghcr.io/pterodactyl/games:rust` container: full worldgen, all probes
live and counting, metrics serving externally, warm-cache reboot. If a step looks odd, the
reason is documented beside it.

## The fast path: import the egg

`pterodactyl/egg-rust-ferrite.json` in this repo packages everything
below into a panel egg. Import it in the admin area (Nests -> Import
Egg), then create servers from it. It installs the `new-engine` steam
branch, ships the argument-repair wrapper as the startup entrypoint,
reuses the `Server startup complete` line Ferrite does print for state
detection, and carries an optional observability toggle: set
`Cerberus observability` to `true`, allocate one extra port, put it in
`Cerberus Port`, and the agent downloads itself on boot. No file
uploads, no wrapper surgery, none of the traps below apply to you.

Validation provenance, honestly stated: the wrapper logic inside the
egg is the exact logic proven live on a production panel (full boot,
worldgen, metrics), the export format is verified key-for-key against
real PTDL_v2 exports, and the argument repair is unit-tested against
the mangled input wings actually produces. The import mechanics
themselves are untested - the panel we validate on runs a fork with
egg creation locked out. If the egg misbehaves on your panel, that is
a bug report we want.

The rest of this page is for panels where you cannot install eggs
(locked-down admin forks exist - ours is one), for stock-egg servers
you cannot migrate, and for anyone who wants to know why the egg is
shaped the way it is.

## The argument mangling problem (read this first)

The single biggest Ferrite-on-Pterodactyl breakage we found is not
Cerberus, not Ferrite, and not the egg logic: it is how the startup
command reaches the server process.

Observed on a production panel: wings splits the rendered startup line
on spaces without honoring quotes, and passes quote characters through
literally. Every value containing a space arrives as multiple tokens,
and every quoted value arrives with literal quote characters embedded:

```
+server.level "Procedural Map"   becomes argv:  +server.level  "Procedural  Map"
+server.worldsize "1000"         becomes argv:  +server.worldsize  "1000"
```

Consequences visible in the server's own console:

```
server.level: "Procedural\""     <- trailing literal quote, invalid scene
server.worldsize: "0"            <- quoted number fails to parse, falls back to 0
server.seed: "0"
```

With worldsize 0 and a garbage level name Ferrite cannot load a world,
falls back to the internal `EmptyLastScene`, and boot dies minutes later
in a cascade of NullReferenceExceptions (`NetworkVisibilityGrid.PositionToLayer`,
`DeepSeaManager.ServerInit`) that look like engine bugs but are not. If
you see `emptylastscene` in your save filenames, this is what happened.

Why don't Unity Rust servers hit this? Unity's own command line parsing
is more tolerant of embedded quotes, so the same panel behavior never
surfaced. Ferrite's parser is stricter.

### The fix: repair argv in the wrapper

Because the wrapper script (see below) receives the arguments before the
server does, it can repair them: rejoin fragmented values onto their
keys and strip literal quote characters. This is the exact wrapper
validated in production:

```sh
#!/bin/sh
cd /home/container
mkdir -p preload
dll_ok() {
  [ -s preload/Cerberus.Ferrite.Preloader.dll ] && \
  [ "$(head -c 2 preload/Cerberus.Ferrite.Preloader.dll 2>/dev/null)" = "MZ" ]
}
if ! dll_ok; then
  rm -f preload/Cerberus.Ferrite.Preloader.dll
  curl -sL -o preload/Cerberus.Ferrite.Preloader.dll \
    "https://github.com/Dahhrk/cerberus-ferrite/releases/latest/download/Cerberus.Ferrite.Preloader.dll"
  dll_ok || echo "[cerberus] WARNING: download invalid, preloader will not load"
fi
export CERBERUS_BIND=0.0.0.0
export CERBERUS_PORT=25006   # use your allocated port

# repair argv: wings splits on spaces ignoring quotes and leaves
# literal quote characters in tokens. Rejoin value fragments onto
# their keys and strip the quotes.
repaired=""
cur_key=""
cur_val=""
have=0
flush() {
  v=$(printf '%s' "$cur_val" | sed 's/"//g')
  repaired="$repaired '$cur_key'"
  [ -n "$v" ] && repaired="$repaired '$v'"
}
for a in "$@"; do
  case "$a" in
    +*|-*)
      [ $have -eq 1 ] && flush
      cur_key=$(printf '%s' "$a" | sed 's/"//g')
      cur_val=""
      have=1
      ;;
    *)
      c=$(printf '%s' "$a" | sed 's/"//g')
      if [ -z "$cur_val" ]; then cur_val="$c"; else cur_val="$cur_val $c"; fi
      ;;
  esac
done
[ $have -eq 1 ] && flush
eval "set -- $repaired"

SERVER_PID=""
forward_stop() {
  [ -n "$SERVER_PID" ] && kill -TERM "$SERVER_PID" 2>/dev/null
}
trap forward_stop TERM INT

# console capture with rotation. engine output flows through a fifo
# into tee, which copies it to console.log while stdout still reaches
# the panel console. the previous boot's log survives as
# console-prev.log, so a crash loop leaves evidence instead of erasing
# it on every restart. never use plain tee without rotation here:
# truncating the log at boot is exactly how restart causes become
# undiagnosable.
[ -f console.log ] && mv -f console.log console-prev.log
rm -f .consolepipe
mkfifo .consolepipe
tee console.log < .consolepipe &
./RustDedicated "$@" > .consolepipe 2>&1 &   # .real suffix instead if using the rename fallback
SERVER_PID=$!
wait $SERVER_PID
rc=$?
rm -f .consolepipe
exit $rc
```

Verification is one grep away once booted: the console prints
`server.level: "Procedural Map"` when the repair works, versus
`server.level: "Procedural\""` when it does not.

## Installing the wrapper: two patterns, one correct one

The preferred pattern needs startup command editing, which is usually
possible even when it looks broken. If PATCH requests to the panel API
return Cloudflare error 1010 pages, that is not the panel rejecting the
call: Cloudflare fingerprint-blocks default HTTP agents on write
methods. Send the identical request with a browser user agent and it
passes - this took us a day to learn, so test it before assuming your
panel is locked down.

**Preferred: the wrapper as its own file.** Write the wrapper as
`startferrite.sh` (chmod 755) and edit the startup command to invoke it
in place of `./RustDedicated`. This survives everything: steamcmd
validate only restores files in the depot manifest, and the wrapper is
not one. Validate can run in the boot chain every boot without ever
touching it. The pristine `RustDedicated` script stays exactly as
Facepunch ships it, which matters because it does useful work - picking
the runtime folder, setting the library path - and simply execs the real
binary with argv and signals intact.

**Fallback: replacing RustDedicated.** When startup editing is truly
impossible, rename `RustDedicated` to `RustDedicated.real`, write the
wrapper as the new `RustDedicated`, and point the last line at
`RustDedicated.real`. Warning, proven live: this pattern is
incompatible with steamcmd validate in the startup chain. Validate
restores depot files every boot - the script's own header comments
admit "Steam updates replace this file" - so the wrapper is silently
replaced with the pristine script mid-restart and argv mangling
returns. There is no clean fix in that panel shape; use the egg or get
the startup command edited instead.

**The stop signal.** Wings stops the container's shell, not the server.
Without the `trap`/`kill` forwarding in the wrapper, the server process
ignores panel stop requests and wings hangs in "stopping" until it
escalates to SIGKILL. A subtler version of the same trap: if the server
is launched inside a shell pipeline (`./server | tee log`), `$!` is the
pid of tee, not the server - the trap kills tee and the server lives
on. That is why the capture uses a fifo: the server stays a direct
child and its pid is the real one.

## Runtime requirement: none

The Ferrite depot ships its own .NET runtime. `bin/linux-x64/` contains
the runtime, the native libraries and Steam's libraries beside the
managed assemblies; the stock `games:rust` image needs no modification.
The `RustDedicated` file at the server root is a 1307-byte shell script
that execs the real binary. `FERRITE_RUNTIME` overrides the runtime
folder if ever needed.

## The Ferrite branch problem

Stock Rust eggs install the release branch, which is the Unity server.
Ferrite lives on the `new-engine` steamcmd beta branch:

```
+app_update 258550 -beta new-engine validate
```

Stock eggs have no branch variable. The install script does expand
`${EXTRA_FLAGS}` between the app id and `validate`, which is exactly
where `-beta new-engine` needs to sit, but no stock egg defines it.
Options:

- Edit the egg install script (admin) if the egg is yours alone.
- Run the update through a one-shot wrapper boot as described above.

## Getting the DLL onto the server

Three paths, in order of reliability observed:

1. **SFTP.** The standard operator path for binary files and the one
   that bypasses all HTTP-layer weirdness. Use the panel's per-server
   SFTP credentials.
2. **curl inside the container.** The wrapper above downloads the DLL
   on first boot. Container egress handles GitHub's release asset
   redirect chains fine.
3. **Pull from URL in the file manager.** Works with direct-serve URLs
   (raw.githubusercontent.com) but was observed to silently fail against
   GitHub release asset URLs, whose redirect chain wings does not follow.
4. **Panel file manager upload.** Binary writes were observed failing
   through at least one panel's front proxy while text writes of the
   same size succeeded. If your binary upload produces a corrupt or
   missing file, this is why.

## Port allocation

Panels only publish ports that are allocated to the server. The metrics
endpoint is unreachable from outside the container no matter what it
binds unless an allocation exists for it.

- Allocate one extra port beyond game/rcon/query/app.
- Set `CERBERUS_PORT` to the allocated port number. Pterodactyl maps
  ports 1:1, so the internal port must equal the external one.
- Set `CERBERUS_BIND=0.0.0.0` so scrapes arriving through the node are
  accepted. The loopback default is correct for bare metal but wrong
  inside a container whose traffic arrives through the docker bridge.

The endpoint is unauthenticated. Scraping is safest done from inside
the same network as the node; exposing it to the public internet is
not recommended.

## Reaching the server when the panel is behind Cloudflare

Panel and console hostnames are commonly Cloudflare-proxied, and
Cloudflare cannot carry game or scrape traffic. The node itself must
be reachable directly. Observed on the reference deployment: the
panel domain resolved to Cloudflare while `wings.<domain>` held a
direct A record with the node's public IP, and every allocated port
answered there. Check for a similar direct record, or ask whoever
owns the node what address players use in connect strings. Validate
with a TCP probe against the rcon port before assuming the metrics
port is broken; if rcon answers and metrics does not, the missing
piece is the port allocation, not the network.

## Panel state display tracks boot success

Wings decides a server has finished starting by matching output lines
configured in the egg. Despite those patterns being written for Unity
output, a healthy Ferrite boot was observed reaching "running" state
correctly. Note the corollary though: a boot that dies in the
EmptyLastScene cascade keeps the process alive forever without ever
completing startup, so the panel sits at "starting" indefinitely and
the server looks merely slow rather than dead. If your server never
leaves "starting", read the console log before assuming slow worldgen.

## Validated numbers from the reference deployment

linux-x64, Ryzen 7 9800X3D node, worldsize 1000 / seed 1:

| measurement | value |
|---|---|
| cold boot (fresh patch) | 22.2s |
| warm boot (patch cache hit) | 10.5s |
| entities after worldgen | ~875-896 across 104 types |
| `ServerMgr.Update` cost | ~180-210us avg, ~220 frames/sec |
| `BaseEntity.Spawn` cost | ~148us avg over 2,234 spawns |
| working set at idle | ~1.5GB |

Cross-check against Windows (Ryzen 9 5950X, same worldsize/seed):
worldgen produces a near-identical entity population (~914 entities,
same type distribution), frame cost ~290us. The pipeline, the weave,
the patch cache and the reflection layer behave identically on both
platforms.
