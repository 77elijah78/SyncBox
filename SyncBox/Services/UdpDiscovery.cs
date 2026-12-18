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

        public UdpProbeResult(bool answered, string? firmwareVersion, string? rawResponse, bool acknowledged = false)
        {
            Answered = answered;
            FirmwareVersion = firmwareVersion;
            RawResponse = rawResponse;
            Acknowledged = acknowledged;
        }

        public bool Answered { get; }

        public string? FirmwareVersion { get; }

        public string? RawResponse { get; }

        /// <summary>
        /// True when the reply acknowledged something: the banner, the letter <c>O</c> or
        /// an ACK frame. Acknowledged means the controller really processed a datagram.
        /// </summary>
        public bool Acknowledged { get; }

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
        /// Ports a Sync Box build may listen on. The configured port is always tried
        /// first; these are only used when it stays completely silent, so a controller
        /// running on another port is still found instead of a dead "connected" state.
        /// </summary>
        public static IReadOnlyList<int> DefaultPortCandidates { get; } =
            new[] { 1234, 4210, 4321, 5005, 7777, 8080, 21324 };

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

                return ParseDatagram(buffer, read);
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
                        : ParseDatagram(reply.Buffer, reply.Buffer.Length);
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

                        UdpProbeResult parsed = ParseDatagram(buffer, read);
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

        /// <summary>
        /// Reads one datagram into a probe result: the banner when present, and whether
        /// the bytes are an acknowledgement of a frame (the letter <c>O</c> or an ACK
        /// envelope) so callers can tell "it is there" from "it is the controller".
        /// </summary>
        public static UdpProbeResult ParseDatagram(byte[] buffer, int length)
        {
            if (buffer is null || length <= 0)
            {
                return UdpProbeResult.Silent;
            }

            length = Math.Min(length, buffer.Length);
            string text = Encoding.ASCII.GetString(buffer, 0, length);
            string? version = DeviceDiscovery.ExtractFirmwareVersion(text);
            bool acknowledged = version is not null || LooksLikeAck(buffer.AsSpan(0, length));
            return new UdpProbeResult(true, version, text.Trim(), acknowledged);
        }

        /// <summary>
        /// Sends one black pixel frame - the smallest thing the firmware can actually
        /// draw - and waits for an acknowledgement. This proves the LED path works, not
        /// just that the device is reachable.
        /// </summary>
        public static UdpProbeResult ProbePixels(
            IPAddress? address,
            int port,
            int ledCount,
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
                byte[] frame = BuildBlackFrame(ledCount);
                client.Client.SendTo(frame, SocketFlags.None, endpoint);

                var buffer = new byte[512];
                EndPoint replyFrom = new IPEndPoint(IPAddress.Any, 0);
                int read = client.Client.ReceiveFrom(buffer, ref replyFrom);
                return ParseDatagram(buffer, read);
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or ArgumentException)
            {
                return UdpProbeResult.Silent;
            }
        }

        /// <summary>Async version of <see cref="ProbePixels"/>.</summary>
        public static async Task<UdpProbeResult> ProbePixelsAsync(
            IPAddress? address,
            int port,
            int ledCount,
            TimeSpan timeout,
            CancellationToken token = default)
        {
            return await Task.Run(
                () => ProbePixels(address, port, ledCount, timeout, token),
                token).ConfigureAwait(false);
        }

        /// <summary>
        /// Broadcasts one black pixel frame to every subnet and collects the addresses
        /// that acknowledged it. A build that ignores the text handshake still answers
        /// this, because acknowledging pixel frames is how it acknowledges streaming.
        /// </summary>
        public static IReadOnlyList<UdpControllerDevice> DiscoverPixels(
            IEnumerable<IPAddress>? broadcasts,
            int port,
            int ledCount,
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
                List<IPEndPoint> targets = BuildTargets(broadcasts, port);
                if (targets.Count == 0)
                {
                    return Array.Empty<UdpControllerDevice>();
                }

                byte[] frame = BuildBlackFrame(ledCount);
                foreach (IPEndPoint target in targets)
                {
                    try
                    {
                        client.Client.SendTo(frame, SocketFlags.None, target);
                    }
                    catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
                    {
                    }
                }

                var answered = new Dictionary<string, UdpControllerDevice>(StringComparer.OrdinalIgnoreCase);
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

                        UdpProbeResult parsed = ParseDatagram(buffer, read);
                        if (!parsed.Acknowledged)
                        {
                            continue;
                        }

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

        /// <summary>
        /// Asks every UDP port on one address for the handshake. This is the last resort
        /// when the configured port and the usual candidates stay silent: a firmware that
        /// listens on an unusual port is still found, because the reply names its own
        /// source port. Send and receive are interleaved in chunks so a full 1-65535 scan
        /// costs a few seconds instead of minutes.
        /// </summary>
        public static IReadOnlyList<int> SweepPorts(
            IPAddress? address,
            int firstPort,
            int lastPort,
            TimeSpan settle,
            int chunkSize = 1024,
            CancellationToken token = default)
        {
            if (address is null || firstPort < 1 || lastPort > 65535 || firstPort > lastPort)
            {
                return Array.Empty<int>();
            }

            if (settle <= TimeSpan.Zero)
            {
                settle = TimeSpan.FromMilliseconds(30);
            }

            chunkSize = Math.Clamp(chunkSize, 32, 8192);
            var ports = new List<int>();
            byte[] preamble = DeviceDiscovery.Preamble.ToArray();
            var buffer = new byte[512];
            EndPoint replyFrom = new IPEndPoint(IPAddress.Any, 0);

            try
            {
                using var client = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
                client.Client.ReceiveTimeout = 0;

                for (int chunkStart = firstPort; chunkStart <= lastPort; chunkStart += chunkSize)
                {
                    token.ThrowIfCancellationRequested();
                    int chunkEnd = Math.Min(lastPort, chunkStart + chunkSize - 1);

                    for (int port = chunkStart; port <= chunkEnd; port++)
                    {
                        try
                        {
                            client.Client.SendTo(preamble, SocketFlags.None, new IPEndPoint(address, port));
                        }
                        catch (SocketException)
                        {
                            // Some ports are refused by a local filter; keep going.
                        }

                        if ((port & 0x1FF) == 0 && token.IsCancellationRequested)
                        {
                            return ports;
                        }
                    }

                    DateTime deadline = DateTime.UtcNow + settle;
                    while (DateTime.UtcNow < deadline && !token.IsCancellationRequested)
                    {
                        if (!client.Client.Poll(1000, SelectMode.SelectRead))
                        {
                            continue;
                        }

                        int read;
                        try
                        {
                            read = client.Client.ReceiveFrom(buffer, ref replyFrom);
                        }
                        catch (SocketException)
                        {
                            continue;
                        }

                        if (read <= 0 || replyFrom is not IPEndPoint from)
                        {
                            continue;
                        }

                        UdpProbeResult parsed = ParseDatagram(buffer, read);
                        if (parsed.Answered && !ports.Contains(from.Port))
                        {
                            ports.Insert(0, from.Port);
                        }

                        // The banner (or an acknowledgement) is the controller itself:
                        // there is no reason to keep knocking on 65k more doors.
                        if (parsed.IsController || parsed.Acknowledged)
                        {
                            return ports;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or ArgumentException)
            {
            }

            return ports;
        }

        /// <summary>Async version of <see cref="SweepPorts"/>.</summary>
        public static async Task<IReadOnlyList<int>> SweepPortsAsync(
            IPAddress? address,
            int firstPort,
            int lastPort,
            TimeSpan settle,
            int chunkSize = 1024,
            CancellationToken token = default)
        {
            return await Task.Run(
                () => SweepPorts(address, firstPort, lastPort, settle, chunkSize, token),
                token).ConfigureAwait(false);
        }

        /// <summary>Async version of <see cref="DiscoverPixels"/>.</summary>
        public static async Task<IReadOnlyList<UdpControllerDevice>> DiscoverPixelsAsync(
            IEnumerable<IPAddress>? broadcasts,
            int port,
            int ledCount,
            TimeSpan timeout,
            CancellationToken token = default)
        {
            return await Task.Run(
                () => DiscoverPixels(broadcasts, port, ledCount, timeout, token),
                token).ConfigureAwait(false);
        }

        /// <summary>The black frame used for pixel probes; the firmware can draw it.</summary>
        public static byte[] BuildBlackFrame(int ledCount)
        {
            ledCount = LedLimits.Clamp(ledCount);
            byte[] frame = new byte[LedProtocol.FrameSize(ledCount)];
            LedProtocol.WriteFrame(frame, LedFrameKind.Pixels, ledCount, new byte[ledCount * 3]);
            return frame;
        }

        private static bool LooksLikeAck(ReadOnlySpan<byte> data)
        {
            if (LedProtocol.CountTextAcks(data) > 0)
            {
                return true;
            }

            bool ackFrame = false;
            var reader = new LedFrameReader();
            reader.FrameReceived += frame =>
            {
                if (frame.Kind == LedFrameKind.Ack)
                {
                    ackFrame = true;
                }
            };
            reader.Append(data);
            return ackFrame;
        }
    }
}
