using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ferrite.Mods;

namespace Cerberus.Ferrite;

internal static class MetricsServer
{
    private const int Port = 28099;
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
            var listener = new TcpListener(IPAddress.Loopback, Port);
            listener.Start();
            context.Log("metrics listening on 127.0.0.1:" + Port);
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

            var (status, body) = path switch
            {
                "/" or "/metrics" => ("200 OK", RenderMetrics()),
                "/probes" => ("200 OK", RenderProbes()),
                _ => ("404 Not Found", "{\"error\":\"unknown path\"}"),
            };
            var payload = Encoding.UTF8.GetBytes(body);
            var header = Encoding.ASCII.GetBytes(
                "HTTP/1.1 " + status + "\r\nContent-Type: application/json\r\nContent-Length: " + payload.Length + "\r\nConnection: close\r\n\r\n");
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
}
