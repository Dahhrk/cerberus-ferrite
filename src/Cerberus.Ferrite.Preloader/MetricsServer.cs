using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ferrite.Mods;

namespace Cerberus.Ferrite;

internal static class MetricsServer
{
    private const int DefaultPort = 28099;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static void Start(PreloadContext context)
    {
        var thread = new Thread(() => Run(context)) { IsBackground = true, Name = "cerberus-metrics" };
        thread.Start();
    }

    private static void Run(PreloadContext context)
    {
        try
        {
            var port = DefaultPort;
            var portVar = Environment.GetEnvironmentVariable("CERBERUS_PORT");
            if (!string.IsNullOrEmpty(portVar) && int.TryParse(portVar, out var parsed) && parsed is > 0 and < 65536)
                port = parsed;
            var bindVar = Environment.GetEnvironmentVariable("CERBERUS_BIND");
            var bind = string.IsNullOrEmpty(bindVar) ? IPAddress.Loopback : IPAddress.Parse(bindVar);
            var listener = new TcpListener(bind, port);
            listener.Start();
            context.Log("metrics listening on " + bind + ":" + port);
            while (true)
            {
                var client = listener.AcceptTcpClient();
                ThreadPool.QueueUserWorkItem(_ => Serve(client));
            }
        }
        catch (Exception ex)
        {
            context.LogError("metrics server died: " + ex.Message);
        }
    }

    private static void Serve(TcpClient client)
    {
        try
        {
            using var _ = client;
            using var stream = client.GetStream();
            var buffer = new byte[8192];
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read <= 0)
                return;
            var requestLine = Encoding.ASCII.GetString(buffer, 0, read).Split('\n')[0];
            var parts = requestLine.Split(' ');
            var path = parts.Length >= 2 ? parts[1] : "/";

            var (status, contentType, body) = path switch
            {
                "/" or "/json" => ("200 OK", "application/json", RenderMetrics()),
                "/probes" => ("200 OK", "application/json", RenderProbes()),
                "/metrics" => ("200 OK", "text/plain; version=0.0.4", RenderPrometheus()),
                _ => ("404 Not Found", "application/json", "{\"error\":\"unknown path\"}"),
            };
            var payload = Encoding.UTF8.GetBytes(body);
            var header = Encoding.ASCII.GetBytes(
                "HTTP/1.1 " + status + "\r\nContent-Type: " + contentType + "\r\nContent-Length: " + payload.Length + "\r\nConnection: close\r\n\r\n");
            stream.Write(header, 0, header.Length);
            stream.Write(payload, 0, payload.Length);
        }
        catch (Exception ex)
        {
            AgentState.Context?.LogError("metrics serve failed: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static string RenderMetrics()
    {
        var proc = Process.GetCurrentProcess();
        var gameState = GameState.Read();
        var metrics = new
        {
            uptime_seconds = (DateTime.UtcNow - AgentState.StartedUtc).TotalSeconds,
            game_started = AgentState.GameStarted,
            players = gameState.Players,
            entities = gameState.Entities,
            entities_by_type = gameState.EntitiesByType,
            memory = new
            {
                gc_total_bytes = GC.GetTotalMemory(false),
                private_bytes = proc.PrivateMemorySize64,
                working_set_bytes = proc.WorkingSet64,
                gen0 = GC.CollectionCount(0),
                gen1 = GC.CollectionCount(1),
                gen2 = GC.CollectionCount(2),
            },
            cpu = new
            {
                total_processor_ms = proc.TotalProcessorTime.TotalMilliseconds,
                threads = proc.Threads.Count,
            },
            probes = Probes.All().GroupBy(p => p.Name).ToDictionary(g => g.Key, g => new
            {
                hits = g.Sum(p => p.Count),
                total_ms = Math.Round(g.Sum(p => p.TotalTicks) / (double)Stopwatch.Frequency * 1000, 3),
                avg_us = g.Sum(p => p.Count) > 0 ? Math.Round(g.Sum(p => p.TotalTicks) / (double)Stopwatch.Frequency * 1_000_000 / g.Sum(p => p.Count), 2) : 0,
            }),
            spikes = Probes.RecentSpikes().Select(s => new
            {
                method = s.Name,
                duration_ms = Math.Round(s.DurationMs, 2),
                at_utc = s.AtUtc.ToString("o"),
            }),
        };
        return JsonSerializer.Serialize(metrics, JsonOpts);
    }

    private static string RenderProbes()
    {
        var probes = Probes.All().Select(p => new
        {
            id = p.Id,
            name = p.Name,
            hits = p.Count,
            total_ms = Math.Round(p.TotalTicks / (double)Stopwatch.Frequency * 1000, 3),
            avg_us = p.Count > 0 ? Math.Round(p.TotalTicks / (double)Stopwatch.Frequency * 1_000_000 / p.Count, 2) : 0,
        });
        return JsonSerializer.Serialize(probes, JsonOpts);
    }

    private static string RenderPrometheus()
    {
        var sb = new StringBuilder();
        var proc = Process.GetCurrentProcess();
        var gameState = GameState.Read();

        sb.AppendLine("# HELP cerberus_probe_calls_total Probe hit count.");
        sb.AppendLine("# TYPE cerberus_probe_calls_total counter");
        foreach (var group in Probes.All().GroupBy(p => p.Name))
        {
            sb.AppendLine("cerberus_probe_calls_total{method=\"" + EscapeLabel(group.Key) + "\"} " + group.Sum(p => p.Count));
        }
        sb.AppendLine("# HELP cerberus_probe_time_seconds_total Total wall time inside probed methods.");
        sb.AppendLine("# TYPE cerberus_probe_time_seconds_total counter");
        foreach (var group in Probes.All().GroupBy(p => p.Name))
        {
            var seconds = group.Sum(p => p.TotalTicks) / (double)Stopwatch.Frequency;
            sb.AppendLine("cerberus_probe_time_seconds_total{method=\"" + EscapeLabel(group.Key) + "\"} " + seconds.ToString("F6", System.Globalization.CultureInfo.InvariantCulture));
        }
        sb.AppendLine("# HELP cerberus_probe_duration_seconds Wall time distribution of probed method calls.");
        sb.AppendLine("# TYPE cerberus_probe_duration_seconds histogram");
        foreach (var group in Probes.All().GroupBy(p => p.Name))
        {
            var label = EscapeLabel(group.Key);
            long cumulative = 0;
            for (var bucket = 0; bucket < Probes.BucketCount; bucket++)
            {
                cumulative += group.Sum(p => Probes.HistogramCount(p.Id, bucket));
                var upper = Probes.BucketUpperBoundSeconds(bucket);
                var le = double.IsPositiveInfinity(upper)
                    ? "+Inf"
                    : upper.ToString("G", System.Globalization.CultureInfo.InvariantCulture);
                sb.AppendLine("cerberus_probe_duration_seconds_bucket{method=\"" + label + "\",le=\"" + le + "\"} " + cumulative);
            }
            var totalSeconds = group.Sum(p => p.TotalTicks) / (double)Stopwatch.Frequency;
            sb.AppendLine("cerberus_probe_duration_seconds_sum{method=\"" + label + "\"} " + totalSeconds.ToString("F6", System.Globalization.CultureInfo.InvariantCulture));
            sb.AppendLine("cerberus_probe_duration_seconds_count{method=\"" + label + "\"} " + group.Sum(p => p.Count));
        }

        AppendMetric(sb, "cerberus_players", "gauge", "Active connected players.", gameState.Players);
        AppendMetric(sb, "cerberus_entities", "gauge", "Persistent entities tracked by the save system.", gameState.Entities);
        AppendMetric(sb, "cerberus_sleepers", "gauge", "Sleeping players.", gameState.Sleepers);
        AppendMetric(sb, "cerberus_deaths_total", "counter", "Entity deaths as counted by the game.", gameState.Deaths);
        AppendMetric(sb, "cerberus_spawns_total", "counter", "Entity spawns as counted by the game.", gameState.Spawns);
        AppendMetric(sb, "cerberus_position_changes_total", "counter", "Entity position changes as counted by the game.", gameState.PositionChanges);
        AppendMetric(sb, "cerberus_colliders_disabled", "gauge", "Colliders disabled by the network sleep system.", gameState.CollidersDisabled);
        AppendMetric(sb, "cerberus_behaviours_disabled", "gauge", "Behaviours disabled by the network sleep system.", gameState.BehavioursDisabled);
        if (gameState.EntitiesByType != null)
        {
            sb.AppendLine("# HELP cerberus_entities_by_type Persistent entity count by entity class.");
            sb.AppendLine("# TYPE cerberus_entities_by_type gauge");
            foreach (var pair in gameState.EntitiesByType.OrderByDescending(p => p.Value))
            {
                sb.AppendLine("cerberus_entities_by_type{type=\"" + EscapeLabel(pair.Key) + "\"} " + pair.Value);
            }
        }

        AppendMetric(sb, "cerberus_spike_events_total", "counter", "Probed calls exceeding the spike threshold (CERBERUS_SPIKE_MS, default 50ms).", Probes.SpikeTotal);
        AppendMetric(sb, "cerberus_uptime_seconds", "gauge", "Process uptime.", (DateTime.UtcNow - AgentState.StartedUtc).TotalSeconds);
        AppendMetric(sb, "cerberus_memory_private_bytes", "gauge", "Process private memory.", proc.PrivateMemorySize64);
        AppendMetric(sb, "cerberus_memory_working_set_bytes", "gauge", "Process working set.", proc.WorkingSet64);
        AppendMetric(sb, "cerberus_memory_gc_bytes", "gauge", "GC total memory.", GC.GetTotalMemory(false));
        AppendMetric(sb, "cerberus_cpu_seconds_total", "counter", "Total processor time.", proc.TotalProcessorTime.TotalSeconds);
        AppendMetric(sb, "cerberus_threads", "gauge", "Process thread count.", proc.Threads.Count);
        for (var gen = 0; gen <= 2; gen++)
        {
            sb.AppendLine("cerberus_gc_collections_total{gen=\"" + gen + "\"} " + GC.CollectionCount(gen));
        }
        return sb.ToString();
    }

    private static void AppendMetric(StringBuilder sb, string name, string type, string help, object? value)
    {
        if (value == null)
            return;
        sb.AppendLine("# HELP " + name + " " + help);
        sb.AppendLine("# TYPE " + name + " " + type);
        var formatted = value switch
        {
            double d => d.ToString("F6", System.Globalization.CultureInfo.InvariantCulture),
            _ => value.ToString()!,
        };
        sb.AppendLine(name + " " + formatted);
    }

    private static string EscapeLabel(string value)
    {
        return value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
    }
}
