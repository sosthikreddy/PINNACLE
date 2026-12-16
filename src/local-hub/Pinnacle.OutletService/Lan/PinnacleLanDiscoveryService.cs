/*
 * Copyright (c) 2026 PINNACLE Software Technologies Pvt. Ltd. All Rights Reserved.
 * Proprietary and Confidential. This software, including its native executables, source code, database schemas,
 * Protobuf protocols, hardware driver abstractions, UI/UX designs, icons, documentation, and cryptographic
 * licensing mechanisms ("PINNACLE Platform"), is protected under applicable national copyright laws (including the
 * Indian Copyright Act, 1957, the U.S. Copyright Act / DMCA, and international treaties under the Berne
 * Convention and WIPO).
 *
 * Strict Prohibitions: Except as explicitly authorized in a signed commercial license agreement with PINNACLE,
 * no party may copy, reproduce, distribute, sublicense, rent, lease, decompile, disassemble, reverse-engineer,
 * bypass licensing/TPM/Ed25519 protections, scrape protocols, or create derivative works from any part of the
 * PINNACLE Platform. Unauthorized use, piracy, or infringement will be prosecuted to the fullest extent of civil and
 * criminal law.
 */

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Pinnacle.OutletService.Lan;

public sealed record LanHubBeaconAnnouncement(
    string Protocol,
    Guid TenantId,
    Guid OutletId,
    string HubRole,
    int GrpcPort,
    int LocalPosHttpPort,
    string CaThumbprintSha256,
    IReadOnlyList<string> LanIpv4Addresses,
    DateTimeOffset AnnouncedAtUtc);

/// <summary>
/// Zero-internet LAN service discovery responder and active UDP probe client.
/// Enables billing PCs, Android Captain/KDS/Manager apps to locate the local Outlet Hub without internet DNS.
/// </summary>
public sealed class PinnacleLanDiscoveryService : BackgroundService
{
    public const string ProbeRequestToken = "PINNACLE_DISCOVER_HUB_V1";
    public const int DefaultDiscoveryPort = 5444;

    private readonly OutletHubIdentity _identity;
    private readonly int _grpcPort;
    private readonly int _localPosHttpPort;
    private readonly string _caThumbprintSha256;
    private readonly int _discoveryPort;
    private readonly IPAddress _bindAddress;
    private readonly TaskCompletionSource<int> _boundPortTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public PinnacleLanDiscoveryService(
        OutletHubIdentity identity,
        int grpcPort,
        int localPosHttpPort,
        string caThumbprintSha256,
        int discoveryPort = DefaultDiscoveryPort,
        IPAddress? bindAddress = null)
    {
        _identity = identity;
        _grpcPort = grpcPort;
        _localPosHttpPort = localPosHttpPort;
        _caThumbprintSha256 = caThumbprintSha256;
        _discoveryPort = discoveryPort;
        _bindAddress = bindAddress ?? IPAddress.Any;
    }

    public Task<int> WaitForBoundPortAsync(CancellationToken ct = default) =>
        _boundPortTcs.Task.WaitAsync(ct);

    public LanHubBeaconAnnouncement BuildAnnouncement() =>
        new(
            Protocol: "pinnacle-lan-hub-v1",
            TenantId: _identity.TenantId,
            OutletId: _identity.OutletId,
            HubRole: "PRIMARY",
            GrpcPort: _grpcPort,
            LocalPosHttpPort: _localPosHttpPort,
            CaThumbprintSha256: _caThumbprintSha256,
            LanIpv4Addresses: EnumerateLocalLanIpv4s(),
            AnnouncedAtUtc: DateTimeOffset.UtcNow);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_discoveryPort < 0) return;

        using var udp = new UdpClient();
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(_bindAddress, _discoveryPort));
        if (!IPAddress.IsLoopback(_bindAddress))
        {
            udp.EnableBroadcast = true;
        }
        var actualPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        _boundPortTcs.TrySetResult(actualPort);

        var probeTask = Task.Run(async () =>
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var rx = await udp.ReceiveAsync(stoppingToken);
                    var msg = Encoding.UTF8.GetString(rx.Buffer).Trim();
                    if (string.Equals(msg, ProbeRequestToken, StringComparison.Ordinal))
                    {
                        var payload = JsonSerializer.SerializeToUtf8Bytes(BuildAnnouncement());
                        await udp.SendAsync(payload, payload.Length, rx.RemoteEndPoint);
                    }
                }
                catch (OperationCanceledException) { break; }
                catch { /* non-fatal LAN UDP transient */ }
            }
        }, stoppingToken);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!IPAddress.IsLoopback(_bindAddress))
            {
                try
                {
                    var payload = JsonSerializer.SerializeToUtf8Bytes(BuildAnnouncement());
                    await udp.SendAsync(payload, payload.Length, new IPEndPoint(IPAddress.Broadcast, actualPort));
                }
                catch { /* skip offline interface without crashing hub */ }
            }

            if (!await timer.WaitForNextTickAsync(stoppingToken)) break;
        }

        await probeTask;
    }

    public static async Task<IReadOnlyList<LanHubBeaconAnnouncement>> ProbeLanHubsAsync(
        int discoveryPort = DefaultDiscoveryPort,
        TimeSpan? timeout = null,
        IPAddress? targetUnicastOrBroadcast = null,
        CancellationToken ct = default)
    {
        var results = new Dictionary<Guid, LanHubBeaconAnnouncement>();
        var targetIp = targetUnicastOrBroadcast ?? IPAddress.Broadcast;
        using var client = new UdpClient(new IPEndPoint(IPAddress.IsLoopback(targetIp) ? IPAddress.Loopback : IPAddress.Any, 0));
        if (!IPAddress.IsLoopback(targetIp)) client.EnableBroadcast = true;
        var probeBytes = Encoding.UTF8.GetBytes(ProbeRequestToken);
        var endpoint = new IPEndPoint(targetIp, discoveryPort);
        await client.SendAsync(probeBytes, probeBytes.Length, endpoint);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromMilliseconds(800));
        while (!cts.IsCancellationRequested)
        {
            try
            {
                var rx = await client.ReceiveAsync(cts.Token);
                var ann = JsonSerializer.Deserialize<LanHubBeaconAnnouncement>(rx.Buffer);
                if (ann is not null && string.Equals(ann.Protocol, "pinnacle-lan-hub-v1", StringComparison.Ordinal))
                {
                    results[ann.OutletId] = ann;
                }
            }
            catch (OperationCanceledException) { break; }
            catch { break; }
        }

        return results.Values.ToArray();
    }

    private static IReadOnlyList<string> EnumerateLocalLanIpv4s()
    {
        var ips = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                    {
                        ips.Add(ua.Address.ToString());
                    }
                }
            }
        }
        catch { /* fallback below */ }

        if (ips.Count == 0) ips.Add("127.0.0.1");
        return ips;
    }
}
