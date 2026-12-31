# Nexus reconnaissance notes

Nexus is Facepunch's unreleased multi-server infrastructure, present but
dormant in the shipping Ferrite server. These notes come from static
inspection of `Facepunch.Nexus.dll` and the game assembly in depot build
1.0.0+79abbdfc. Nothing here was observed running; everything is type
surface analysis. Confirmed facts, inferences and open questions are
labeled separately.

## Why operators should care

If this ships, it is the largest structural change to Rust server
operation since the game launched: servers stop being isolated islands
and become zones in a mesh, with players, clans and persistent state
moving between them. Whoever understands the model first gets to build
the tooling the entire operator community will need.

## Confirmed: the pieces in the binary

**Player transfer is gameplay-first, not menu-first.** The game assembly
contains `NexusDock`, `NexusDockTerminal`, `NexusFerry`,
`NexusFerrySounds` and `NexusIsland`, plus `NexusTransferTrigger` - a
MonoBehaviour trigger volume with `OnTriggerEnter` and a
`PendingEntities` set. Players physically travel between servers: walk
onto a dock, board a ferry, arrive at another zone. `NexusIsland`
suggests a dedicated hub island point of interest.

**Two-tier persistent variables.** `NexusZoneClient` exposes
`TryGetNexusVariable` / `TryGetZoneVariable` / `SetNexusVariable` with
string and byte-array forms plus persistence flags. Nexus-level variables
are mesh-global, zone-level are per-server. This is a generic state
replication primitive mods will build everything on.

**Clans move to the mesh.** `NexusClan`, `NexusClanMember`,
`NexusClanRole`, a full event model (`ClanInvitedEvent`,
`ClanJoinedEvent`, `ClanKickedEvent`, `ClanDisbandedEvent`),
`GetClanLeaderboard`, and a batched score-event pipeline
(`EnqueueClanScoreEventBatch`, `SubmitClanScoreEventBatch`). Game-side
`NexusClanBackend` exists. Cross-server clans with competitive
leaderboards are clearly the design.

**Zone identity is explicit.** `get_Zone` / `set_Zone` carrying
`ZoneDetails`, `get_Nexus` / `set_Nexus` carrying `NexusDetails`. Each
server knows what zone it is and what mesh it belongs to.

**Connection plumbing is interface-driven.** Constructors take
`INexusZoneConnector`, `INexusSocketConnector`, `INexusLogger`,
`IClockProvider`. The transport is abstracted, which usually means the
backend is Facepunch-hosted infrastructure rather than something servers
run themselves.

**Authentication is Nexus-aware.** Game-side `Auth_Nexus` exists as a
distinct auth path, and `IndividualSpawnerNexusOnly` shows spawn logic
already conditional on the mesh.

**Carbon already patches Facepunch.Nexus.** The preload cache on a live
server shows `Facepunch.Nexus.fa51f795fadfe08e.dll` among patched
assemblies. Carbon's authors are preparing for it, which is as close to
a confirmation of seriousness as public evidence gets.

## Inferred, not confirmed

- The mesh is opt-in per server: nothing in the surfaces suggests
  forced enrollment, and `NexusDetails` reads like configuration you
  either have or don't.
- Facepunch operates the Nexus backend as a service. The abstraction
  layers and the clan leaderboard model point at hosted infrastructure,
  not self-hosted mesh software. If true, "server networks" become a
  first-party feature rather than a community invention, and the
  operators' role shifts from building networks to configuring zones.
- The ferry model implies maps need Nexus-aware content (the island,
  docks), so expect either procedural generation changes or specific
  support maps.

## Open questions, in order of operator impact

1. **Who hosts the backend, and at what cost?** Self-hostable vs
   first-party-only determines whether this is a feature or a platform
   lock-in.
2. **What state follows the player?** Inventory, blueprints, clan
   membership are the obvious candidates; the variable system is generic
   enough for any of them.
3. **How does zoning interact with existing server identity?** Wipe
   cycles per zone or per mesh? Player caps per zone or per mesh?
4. **What is the latency model?** Variable replication cadence, transfer
   handoff timing, what happens to a player mid-transfer when a zone
   dies.
5. **Can observers watch Nexus traffic?** `Update` on the zone client is
   a natural probe point when this activates; the message layer
   (`NexusMessage`) is another.

## How to continue the recon

- Load `Facepunch.Nexus.dll` in a decompiler (the assembly is unobfuscated
  managed code) and read `Initialize`/`Update` on `NexusZoneClient` -
  the handshake tells you who talks first and what they exchange.
- Diff the assembly per engine build with `tools/BuildDiff` - the rate
  of change in Nexus types is a proxy for how close launch is.
- Watch for `server.nexus*` convars appearing in future builds; command
  line surfaces are how operators will actually configure zones.
