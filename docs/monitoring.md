# Monitoring setup: Prometheus and Grafana

The end state this gets you: a dashboard that answers "is my server
healthy" in one glance, and alerts that tell you about hitches before
your players do.

## 1. Scrape the endpoint

The agent exposes Prometheus text format on `/metrics`. Add to
`prometheus.yml`:

```yaml
scrape_configs:
  - job_name: cerberus-ferrite
    scrape_interval: 15s
    static_configs:
      - targets: ['your-server:25006']
```

The target is the host and port the agent binds - `CERBERUS_BIND` and
`CERBERUS_PORT`, default `127.0.0.1:28099`. On panel deployments the
port must be one allocated to the server, see
[pterodactyl.md](pterodactyl.md). The endpoint is unauthenticated:
scrape from inside your network, do not expose it to the public
internet.

## 2. Import the dashboard

`grafana/dashboard.json` in this repository. Grafana - Dashboards -
New - Import - upload the file, pick your Prometheus datasource when
asked. Panels:

- **Health at a glance** - frame rate, p99 frame time, spike events,
  players, entities, uptime
- **Frame timing** - p50/p95/p99 frame time over time, frame and tick
  rates against engine targets
- **Save pipeline** - the save stall, measured: duration percentiles of
  automated save steps and save frequency against your saveinterval
- **Entities** - total across the wipe plus live composition by entity
  class
- **Resources** - working set, GC detail, CPU in cores
- **World activity** - the game's own counters and the network sleep
  system

Every panel description explains what healthy looks like. The frame
time percentile panel is the one to learn first: p99 separating from
p50 means hitches; both rising together means uniform overload.

## 3. Alert rules

`grafana/prometheus-alerts.yaml` - reference it in `rule_files`, then
edit two things before enabling:

1. `RustMemoryCeiling` - the 20GB threshold is a placeholder. Set it
   below your actual available RAM.
2. Scan the coroutine regexes after engine updates. State machine label
   names carry a compiler suffix that can shift between builds; if a
   save rule goes quiet after an update, run `tools/BuildDiff` against
   the new assembly.

The rules as shipped, gentlest to strictest:

| alert | meaning |
|---|---|
| RustEntityGrowthFast | entities growing faster than 20k/hour sustained |
| RustSpikeBurst | repeated over-threshold method calls |
| RustSaveStall | automated save steps over 500ms, the classic stall |
| RustFrameTimeHigh | p99 frame time over 50ms for 10 minutes |
| RustFrameRateLow | frame rate under 100fps sustained |
| RustMemoryCeiling | working set over your threshold |
| CerberusAgentSilent | no metrics at all - server down or weave broken |

`CerberusAgentSilent` doubles as engine-update detection: if a Ferrite
update breaks the weave, the probes go quiet and this fires. That is
the moment to run `tools/BuildDiff` and check which methods moved.
