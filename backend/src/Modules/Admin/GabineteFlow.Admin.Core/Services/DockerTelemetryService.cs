using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Core.Dtos;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Admin.Core.Services;

public sealed class DockerTelemetryService(
    IConfiguration configuration,
    IAdminTelemetryRepository repository,
    ILogger<DockerTelemetryService> logger,
    TimeProvider? clock = null
) : IDockerTelemetryService
{
    private (VpsHostResourceMetricView Value, DateTimeOffset ExpiresAt)? _cached;
    private readonly SemaphoreSlim _cacheLock = new(1, 1);
    private DateTimeOffset UtcNow => (clock ?? TimeProvider.System).GetUtcNow();

    public async Task<VpsHostResourceMetricView> GetVpsHostAndDockerMetricsAsync(
        CancellationToken ct = default
    )
    {
        var now = UtcNow;
        if (_cached is { } hit && hit.ExpiresAt > now)
        {
            return hit.Value;
        }

        await _cacheLock.WaitAsync(ct);
        try
        {
            if (_cached is { } hit2 && hit2.ExpiresAt > UtcNow)
            {
                return hit2.Value;
            }

            var result = await FetchVpsHostAndDockerMetricsAsync(ct);
            _cached = (result, UtcNow.AddSeconds(10));
            return result;
        }
        finally
        {
            _cacheLock.Release();
        }
    }

    private async Task<VpsHostResourceMetricView> FetchVpsHostAndDockerMetricsAsync(CancellationToken ct)
    {
        // 1. Obter recursos de Host e PostgreSQL
        var hostName = Environment.MachineName;
        var osDesc = RuntimeInformation.OSDescription;
        var cpuCores = Environment.ProcessorCount;

        var (totalMemGb, usedMemGb, memPercent) = GetHostMemoryMetrics();
        var (diskTotalGb, diskFreeGb, diskUsedGb, diskPercent) = GetHostDiskMetrics();
        var (pgSizeBytes, pgActiveConns) = await repository.GetPostgresOperationalMetricsAsync(ct);

        // 2. Tentar comunicar com o Docker Engine
        var (client, connectionSource) = CreateDockerHttpClient();
        var containerMetrics = new List<DockerContainerMetricView>();
        var dockerConnected = false;
        var dockerVersion = "Desconectado";

        if (client is not null)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));

                // Versão do Docker
                var verResp = await client.GetAsync("/version", cts.Token);
                if (verResp.IsSuccessStatusCode)
                {
                    dockerConnected = true;
                    var verJson = await verResp.Content.ReadAsStringAsync(cts.Token);
                    using var verDoc = JsonDocument.Parse(verJson);
                    if (verDoc.RootElement.TryGetProperty("Version", out var vProp))
                    {
                        dockerVersion = vProp.GetString() ?? "Docker Engine";
                    }

                    // Listagem de contentores
                    var listResp = await client.GetAsync("/containers/json?all=true", cts.Token);
                    if (listResp.IsSuccessStatusCode)
                    {
                        var listJson = await listResp.Content.ReadAsStringAsync(cts.Token);
                        using var listDoc = JsonDocument.Parse(listJson);

                        var summaries = listDoc
                            .RootElement.EnumerateArray()
                            .Select(c =>
                            {
                                var id = c.GetProperty("Id").GetString() ?? "";
                                var names = c.GetProperty("Names");
                                var rawName =
                                    names.GetArrayLength() > 0
                                        ? names[0].GetString() ?? "container"
                                        : "container";
                                var cleanName = rawName.TrimStart('/');
                                var image = c.GetProperty("Image").GetString() ?? "";
                                var state = c.GetProperty("State").GetString() ?? "unknown";
                                var status = c.GetProperty("Status").GetString() ?? "";
                                var isHealthy =
                                    status.Contains("healthy", StringComparison.OrdinalIgnoreCase)
                                    || state == "running";
                                return (id, cleanName, image, state, status, isHealthy);
                            })
                            .ToArray();

                        // Docker /stats?stream=false samples ~1s per container: query concurrently instead of N+1.
                        using var statsGate = new SemaphoreSlim(4, 4);
                        var statsTasks = summaries.Select(async s =>
                        {
                            await statsGate.WaitAsync(cts.Token);
                            try
                            {
                                var (cpuPct, memBytes, memLimit, memPct, rxBytes, txBytes, rBytes, wBytes) =
                                    await QueryContainerStatsAsync(client, s.id, cts.Token);
                                return new DockerContainerMetricView(
                                    s.id[..Math.Min(12, s.id.Length)],
                                    s.cleanName,
                                    s.image,
                                    s.state,
                                    s.status,
                                    s.isHealthy,
                                    cpuPct,
                                    memBytes,
                                    memLimit,
                                    memPct,
                                    rxBytes,
                                    txBytes,
                                    rBytes,
                                    wBytes,
                                    UtcNow
                                );
                            }
                            finally
                            {
                                statsGate.Release();
                            }
                        });
                        containerMetrics.AddRange(await Task.WhenAll(statsTasks));
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (logger.IsEnabled(LogLevel.Debug))
                {
                    logger.LogDebug(
                        ex,
                        "Não foi possível consultar a API do Docker em {Source}",
                        connectionSource
                    );
                }

                dockerConnected = false;
            }
            finally
            {
                client.Dispose();
            }
        }

        // Without the Docker API there is no container list: the page says so instead of showing expected containers.
        return new VpsHostResourceMetricView(
            hostName,
            osDesc,
            cpuCores,
            totalMemGb,
            usedMemGb,
            memPercent,
            diskTotalGb,
            diskFreeGb,
            diskUsedGb,
            diskPercent,
            pgSizeBytes,
            pgActiveConns,
            dockerConnected,
            dockerVersion,
            connectionSource,
            containerMetrics
        );
    }

    private static async Task<(
        double CpuPct,
        long MemBytes,
        long MemLimit,
        double MemPct,
        long Rx,
        long Tx,
        long ReadBytes,
        long WriteBytes
    )> QueryContainerStatsAsync(HttpClient client, string containerId, CancellationToken ct)
    {
        try
        {
            var resp = await client.GetAsync($"/containers/{containerId}/stats?stream=false", ct);
            if (!resp.IsSuccessStatusCode)
            {
                return (0, 0, 0, 0, 0, 0, 0, 0);
            }

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            // Memória
            long memUsage = 0,
                memLimit = 0;
            if (root.TryGetProperty("memory_stats", out var memStats))
            {
                if (memStats.TryGetProperty("usage", out var u))
                {
                    memUsage = u.GetInt64();
                }

                if (memStats.TryGetProperty("limit", out var l))
                {
                    memLimit = l.GetInt64();
                }
            }

            var memPct = memLimit > 0 ? Math.Round(memUsage / (double)memLimit * 100.0, 1) : 0.0;

            // CPU
            double cpuPct = 0;
            if (
                root.TryGetProperty("cpu_stats", out var cpu)
                && root.TryGetProperty("precpu_stats", out var precpu)
            )
            {
                var curTotal = cpu.GetProperty("cpu_usage").GetProperty("total_usage").GetInt64();
                var curSys = cpu.TryGetProperty("system_cpu_usage", out var cs) ? cs.GetInt64() : 0;
                var preTotal = precpu.GetProperty("cpu_usage").GetProperty("total_usage").GetInt64();
                var preSys = precpu.TryGetProperty("system_cpu_usage", out var ps) ? ps.GetInt64() : 0;

                var cpuDelta = curTotal - preTotal;
                var sysDelta = curSys - preSys;
                var onlineCpus = cpu.TryGetProperty("online_cpus", out var oc)
                    ? oc.GetInt32()
                    : Environment.ProcessorCount;

                if (sysDelta > 0 && cpuDelta > 0)
                {
                    cpuPct = Math.Round(cpuDelta / (double)sysDelta * onlineCpus * 100.0, 1);
                }
            }

            // Redes
            long rx = 0,
                tx = 0;
            if (root.TryGetProperty("networks", out var nets))
            {
                foreach (var iface in nets.EnumerateObject())
                {
                    if (iface.Value.TryGetProperty("rx_bytes", out var r))
                    {
                        rx += r.GetInt64();
                    }

                    if (iface.Value.TryGetProperty("tx_bytes", out var t))
                    {
                        tx += t.GetInt64();
                    }
                }
            }

            return (cpuPct, memUsage, memLimit, memPct, rx, tx, 0, 0);
        }
        catch
        {
            return (0, 0, 0, 0, 0, 0, 0, 0);
        }
    }

    private (HttpClient? Client, string Source) CreateDockerHttpClient()
    {
        // 1. Host explícito configurado
        var explicitHost = configuration["Docker:Host"] ?? Environment.GetEnvironmentVariable("DOCKER_HOST");
        if (!string.IsNullOrWhiteSpace(explicitHost))
        {
            var uriStr = explicitHost.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase)
                ? "http://" + explicitHost[6..]
                : explicitHost;
            var uri = new Uri(uriStr);
            return (
                new HttpClient { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(3) },
                $"TCP ({uri.Host}:{uri.Port})"
            );
        }

        // 2. Túnel SSH padrão do Painel-Admin-VPS (porta 23750 mapeada para /var/run/docker.sock)
        if (IsTcpPortOpen("127.0.0.1", 23750))
        {
            return (
                new HttpClient
                {
                    BaseAddress = new Uri("http://127.0.0.1:23750"),
                    Timeout = TimeSpan.FromSeconds(3),
                },
                "Túnel SSH VPS (127.0.0.1:23750)"
            );
        }

        // 3. Socket Unix padrão Linux/VPS (/var/run/docker.sock)
        var unixSocket = "/var/run/docker.sock";
        if (File.Exists(unixSocket))
        {
            var handler = new SocketsHttpHandler
            {
                ConnectCallback = async (context, ct) =>
                {
                    var sock = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    await sock.ConnectAsync(new UnixDomainSocketEndPoint(unixSocket), ct);
                    return new NetworkStream(sock, true);
                },
            };
            return (
                new HttpClient(handler)
                {
                    BaseAddress = new Uri("http://localhost"),
                    Timeout = TimeSpan.FromSeconds(3),
                },
                "Unix Socket (/var/run/docker.sock)"
            );
        }

        // 4. Windows Named Pipe (se o utilizador tiver Docker Desktop em execução)
        if (OperatingSystem.IsWindows() && File.Exists(@"\\.\pipe\docker_engine"))
        {
            try
            {
                var handler = new SocketsHttpHandler
                {
                    ConnectCallback = async (context, ct) =>
                    {
                        var pipe = new NamedPipeClientStream(
                            ".",
                            "docker_engine",
                            PipeDirection.InOut,
                            PipeOptions.Asynchronous
                        );
                        await pipe.ConnectAsync(ct);
                        return pipe;
                    },
                };
                return (
                    new HttpClient(handler)
                    {
                        BaseAddress = new Uri("http://localhost"),
                        Timeout = TimeSpan.FromSeconds(3),
                    },
                    @"Named Pipe (\\.\pipe\docker_engine)"
                );
            }
            catch { }
        }

        return (null, "Ambiente Local · Socket Docker VPS não anexado");
    }

    private static bool IsTcpPortOpen(string host, int port)
    {
        try
        {
            using var tcp = new TcpClient();
            var ar = tcp.BeginConnect(host, port, null, null);
            var success = ar.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(250));
            if (!success)
            {
                return false;
            }

            tcp.EndConnect(ar);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static (double TotalGb, double UsedGb, double Percent) GetHostMemoryMetrics()
    {
        try
        {
            if (File.Exists("/proc/meminfo"))
            {
                var lines = File.ReadAllLines("/proc/meminfo");
                long totalKb = 0,
                    availKb = 0;
                foreach (var line in lines)
                {
                    if (line.StartsWith("MemTotal:", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length > 1 && long.TryParse(parts[1], out var val))
                        {
                            totalKb = val;
                        }
                    }
                    else if (line.StartsWith("MemAvailable:", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length > 1 && long.TryParse(parts[1], out var val))
                        {
                            availKb = val;
                        }
                    }
                }

                if (totalKb > 0)
                {
                    var totalGb = Math.Round(totalKb / 1024.0 / 1024.0, 1);
                    var usedGb = Math.Round((totalKb - availKb) / 1024.0 / 1024.0, 1);
                    var pct = Math.Round(usedGb / totalGb * 100.0, 1);
                    return (totalGb, usedGb, pct);
                }
            }
        }
        catch { }

        // Without /proc (Windows): physical memory and the machine's memory load as seen by the runtime.
        var gcInfo = GC.GetGCMemoryInfo();
        var totalBytes = gcInfo.TotalAvailableMemoryBytes;
        var usedBytes = gcInfo.MemoryLoadBytes;
        var tGb = Math.Max(1.0, Math.Round(totalBytes / 1024.0 / 1024.0 / 1024.0, 1));
        var uGb = Math.Round(usedBytes / 1024.0 / 1024.0 / 1024.0, 2);
        return (tGb, uGb, Math.Round(uGb / tGb * 100.0, 1));
    }

    private static (double TotalGb, double FreeGb, double UsedGb, double Percent) GetHostDiskMetrics()
    {
        var drives = DriveInfo.GetDrives().Where(d => d.IsReady).ToList();

        var mainDrive =
            drives.FirstOrDefault(d =>
                d.RootDirectory.FullName == "/"
                || d.RootDirectory.FullName.StartsWith("C", StringComparison.OrdinalIgnoreCase)
            )
            ?? drives.FirstOrDefault()
            ?? throw new InvalidOperationException("Nenhum disco disponível para medir.");

        var totalGb = Math.Round(mainDrive.TotalSize / 1024.0 / 1024.0 / 1024.0, 1);
        var freeGb = Math.Round(mainDrive.AvailableFreeSpace / 1024.0 / 1024.0 / 1024.0, 1);
        var usedGb = Math.Round(totalGb - freeGb, 1);

        var pct = totalGb > 0 ? Math.Round(usedGb / totalGb * 100.0, 1) : 0;

        return (totalGb, freeGb, usedGb, pct);
    }
}
