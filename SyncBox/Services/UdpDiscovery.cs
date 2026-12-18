using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SyncBox.Services
{
    /// <summary>
    /// A controller found over Wi-Fi UDP by the same handshake USB uses over serial.
    /// </summary>
    public sealed class UdpControllerDevice
    {
        public UdpControllerDevice(IPAddress address, int port, string? firmwareVersion, string rawResponse)
        {
            Address = address;
            Port = port;
            FirmwareVersion = firmwareVersion;
            RawResponse = rawResponse;
        }

        public IPAddress Address { get; }

        public int Port { get; }

        public string? FirmwareVersion { get; }

        public string RawResponse { get; }

        public string AddressText => Address.ToString();

        public override string ToString() =>
            FirmwareVersion is null
                ? $"{AddressText} (Wi-Fi UDP, no baud limit)"
                : $"{AddressText} - {FirmwareVersion} (Wi-Fi UDP, no baud limit)";
    }

    /// <summary>
    /// Result of one UDP handshake probe. <see cref="Answered"/> is true when the
    /// address sent any bytes back, even when they were not the usual firmware banner.
    /// </summary>
    public readonly struct UdpProbeResult
    {
        public static readonly UdpProbeResult Silent = new(false, null, null);

        public UdpProbeResult(bool answered, string? firmwareVersion, string? rawResponse)
        {
            Answered = answered;
            FirmwareVersion = firmwareVersion;
            RawResponse = rawResponse;
        }

        public bool Answered { get; }

        public string? FirmwareVersion { get; }

        public string? RawResponse { get; }

        /// <summary>True when the reply carried the <c>Sync Box</c> firmware banner.</summary>
        public bool IsController => FirmwareVersion is not null;
    }

    /// <summary>
    /// Finds the ESP controller over Wi-Fi exactly like USB finds it over serial:
    /// send the three-byte preamble <c>AF 05 D1</c> and wait for a line starting with
    /// <c>Sync Box</c>. There is no baud rate anywhere in this path — UDP is not a
    /// serial line, so no baud rate is set, clamped or limited.
    /// </summary>
    public static class UdpDiscovery
    {
        /// <summary>How long one address gets to answer, like the 600 ms serial probe.</summary>
        public static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromMilliseconds(600);

        /// <summary>Time the subnet broadcast question waits for any controller to answer.</summary>
        public static readonly TimeSpan DefaultBroadcastTimeout = TimeSpan.FromMilliseconds(900);

        /// <summary>
        /// Sends the handshake preamble to one address and returns the firmware banner
        /// (for example <c>Sync Box V1.0</c>), or null when the address stayed silent or
        /// answered with something else.
        /// </summary>
        public static string? ProbeUdpController(
            IPAddress address,
            int port,
            TimeSpan timeout,
            CancellationToken token = default)
        {
            return Probe(address, port, timeout, token).FirmwareVersion;
        }

        /// <summary>Async version of <see cref="ProbeUdpController"/>.</summary>
        public static async Task<string?> ProbeUdpControllerAsync(
            IPAddress address,
            int port,
            TimeSpan timeout,
            CancellationToken token = default)
        {
            UdpProbeResult result = await ProbeAsync(address, port, timeout, token).ConfigureAwait(false);
            return result.FirmwareVersion;
        }

        /// <summary>
        /// Probes one address and reports whether it answered at all, plus the banner
        /// when it sent one. A silent ESP that only listens for pixel frames does not
        /// answer here; callers then fall back to the LAN name/ARP evidence.
        /// </summary>
        public static UdpProbeResult Probe(
            IPAddress? address,
            int port,
            TimeSpan timeout,
            CancellationToken token = default)
        {
            if (address is null || !LedLimits.IsValidPort(port))
            {
                return UdpProbeResult.Silent;
            }

            if (timeout <= TimeSpan.Zero)
            {
                timeout = DefaultProbeTimeout;
            }

            if (token.IsCancellationRequested)
            {
                return UdpProbeResult.Silent;
            }

            try
            {
                using var client = CreateClient(timeout);
                var endpoint = new IPEndPoint(address, port);
                SendPreamble(client, endpoint);

                var buffer = new byte[512];
                EndPoint replyFrom = new IPEndPoint(IPAddress.Any, 0);
                int read = client.Client.ReceiveFrom(buffer, ref replyFrom);
                if (read <= 0)
                {
                    return UdpProbeResult.Silent;
                }

                return ParseReply(buffer, read);
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or ArgumentException)
            {
                // ICMP "port unreachable" arrives here on Windows when nothing listens.
                return UdpProbeResult.Silent;
            }
        }

        /// <summary>Async probe with the same semantics as <see cref="Probe"/>.</summary>
        public static async Task<UdpProbeResult> ProbeAsync(
            IPAddress? address,
            int port,
            TimeSpan timeout,
            CancellationToken token = default)
        {
            if (address is null || !LedLimits.IsValidPort(port))
            {
                return UdpProbeResult.Silent;
            }

            if (timeout <= TimeSpan.Zero)
            {
                timeout = DefaultProbeTimeout;
            }

            try
            {
                using var client = CreateClient(timeout);
                var endpoint = new IPEndPoint(address, port);
                await SendPreambleAsync(client, endpoint).ConfigureAwait(false);

                using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
                budget.CancelAfter(timeout);
                try
                {
                    UdpReceiveResult reply = await client.ReceiveAsync(budget.Token).ConfigureAwait(false);
                    return reply.Buffer.Length == 0
                        ? UdpProbeResult.Silent
                        : ParseReply(reply.Buffer, reply.Buffer.Length);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    return UdpProbeResult.Silent;
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or ArgumentException)
            {
                return UdpProbeResult.Silent;
            }
        }

        /// <summary>
        /// Asks every subnet in <paramref name="broadcasts"/> at once with the serial
        /// preamble. One broadcast packet reaches every device on the LAN, so this is the
        /// fastest possible auto-find: usually under a second instead of a whole sweep.
        /// </summary>
        public static IReadOnlyList<UdpControllerDevice> Discover(
            IEnumerable<IPAddress>? broadcasts,
            int port,
            TimeSpan timeout,
            CancellationToken token = default)
        {
            if (broadcasts is null || !LedLimits.IsValidPort(port))
            {
                return Array.Empty<UdpControllerDevice>();
            }

            if (timeout <= TimeSpan.Zero)
            {
                timeout = DefaultBroadcastTimeout;
            }

            try
            {
                using var client = CreateClient(timeout);
                var answered = new Dictionary<string, UdpControllerDevice>(StringComparer.OrdinalIgnoreCase);
                List<IPEndPoint> targets = BuildTargets(broadcasts, port);
                if (targets.Count == 0)
                {
                    return Array.Empty<UdpControllerDevice>();
                }

                foreach (IPEndPoint target in targets)
                {
                    TrySendPreamble(client, target);
                }

                var buffer = new byte[512];
                EndPoint replyFrom = new IPEndPoint(IPAddress.Any, 0);
                DateTime deadline = DateTime.UtcNow + timeout;
                while (DateTime.UtcNow < deadline && !token.IsCancellationRequested)
                {
                    try
                    {
                        int read = client.Client.ReceiveFrom(buffer, ref replyFrom);
                        if (read <= 0 || replyFrom is not IPEndPoint from)
                        {
                            continue;
                        }

                        // A machine can be handed its own broadcast back; the preamble
                        // itself is never a device answer.
                        if (read >= 3 && buffer[0] == 0xAF && buffer[1] == 0x05 && buffer[2] == 0xD1)
                        {
                            continue;
                        }

                        UdpProbeResult parsed = ParseReply(buffer, read);
                        if (!answered.ContainsKey(from.Address.ToString()))
                        {
                            answered[from.Address.ToString()] = new UdpControllerDevice(
                                from.Address,
                                port,
                                parsed.FirmwareVersion,
                                parsed.RawResponse ?? string.Empty);
                        }
                    }
                    catch (SocketException)
                    {
                        // Receive timeout: the window is over.
                        break;
                    }
                }

                return answered.Values
                    .OrderBy(device => device.AddressText, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or ArgumentException)
            {
                return Array.Empty<UdpControllerDevice>();
            }
        }

        /// <summary>Async version of <see cref="Discover"/>.</summary>
        public static async Task<IReadOnlyList<UdpControllerDevice>> DiscoverAsync(
            IEnumerable<IPAddress>? broadcasts,
            int port,
            TimeSpan timeout,
            CancellationToken token = default)
        {
            return await Task.Run(() => Discover(broadcasts, port, timeout, token), token).ConfigureAwait(false);
        }

        /// <summary>
        /// The addresses a broadcast auto-find should ask: every local subnet broadcast
        /// plus the limited broadcast address, so a DHCP controller is found without
        /// knowing anything about its address.
        /// </summary>
        public static IReadOnlyList<IPAddress> BroadcastTargets(IEnumerable<IPAddress>? subnetBroadcasts)
        {
            var targets = new List<IPAddress>();
            if (subnetBroadcasts is not null)
            {
                foreach (IPAddress address in subnetBroadcasts)
                {
                    if (address is not null && !targets.Contains(address))
                    {
                        targets.Add(address);
                    }
                }
            }

            IPAddress limited = IPAddress.Broadcast;
            if (!targets.Contains(limited))
            {
                targets.Add(limited);
            }

            return targets;
        }

        /// <summary>
        /// True when a reply really is the Sync Box banner. Kept as a separate helper so
        /// the LAN scoring and the view model share one rule.
        /// </summary>
        public static bool IsControllerReply(string? rawResponse) =>
            DeviceDiscovery.ExtractFirmwareVersion(rawResponse) is not null;

        private static List<IPEndPoint> BuildTargets(IEnumerable<IPAddress> broadcasts, int port)
        {
            var targets = new List<IPEndPoint>();
            foreach (IPAddress address in BroadcastTargets(broadcasts))
            {
                // A 0.0.0.0 broadcast is meaningless here; skip it.
                if (address.Equals(IPAddress.Any))
                {
                    continue;
                }

                targets.Add(new IPEndPoint(address, port));
            }

            return targets;
        }

        private static UdpClient CreateClient(TimeSpan timeout)
        {
            var client = new UdpClient
            {
                EnableBroadcast = true
            };
            client.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
            client.Client.ReceiveTimeout = (int)Math.Clamp(timeout.TotalMilliseconds, 50, 5000);
            client.Client.SendTimeout = 250;
            return client;
        }

        private static void SendPreamble(UdpClient client, IPEndPoint target)
        {
            ReadOnlySpan<byte> preamble = DeviceDiscovery.Preamble.Span;
            client.Client.SendTo(preamble, SocketFlags.None, target);
        }

        /// <summary>
        /// One adapter may refuse a broadcast (no route, limited broadcast blocked);
        /// that must not stop the question from going out on the other adapters.
        /// </summary>
        private static void TrySendPreamble(UdpClient client, IPEndPoint target)
        {
            try
            {
                SendPreamble(client, target);
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
            }
        }

        private static async Task SendPreambleAsync(UdpClient client, IPEndPoint target)
        {
            byte[] preamble = DeviceDiscovery.Preamble.ToArray();
            await client.SendAsync(preamble, preamble.Length, target).ConfigureAwait(false);
        }

        private static UdpProbeResult ParseReply(byte[] buffer, int read)
        {
            string text = Encoding.ASCII.GetString(buffer, 0, read);
            string? version = DeviceDiscovery.ExtractFirmwareVersion(text);
            return new UdpProbeResult(true, version, text.Trim());
        }
    }
}
