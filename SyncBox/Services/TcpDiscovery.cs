using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SyncBox.Services
{
    /// <summary>A controller found by the Telnet handshake on a LAN address.</summary>
    public sealed class TcpControllerDevice
    {
        public TcpControllerDevice(IPAddress address, int port, string firmwareVersion, string rawResponse)
        {
            Address = address;
            Port = port;
            FirmwareVersion = firmwareVersion;
            RawResponse = rawResponse;
        }

        public IPAddress Address { get; }

        public int Port { get; }

        public string FirmwareVersion { get; }

        public string RawResponse { get; }

        public string AddressText => Address.ToString();

        public override string ToString() => $"{AddressText}:{Port} - {FirmwareVersion} (Telnet, no baud rate)";
    }

    /// <summary>
    /// Finds the controller over Wi-Fi the way the firmware exposes it: a Telnet server on
    /// TCP port 23 that answers the same <c>AF 05 D1</c> status question as the serial
    /// port with <c>Sync Box V1.0</c>. TCP is a real connection, so "connected" means the
    /// controller accepted the socket, and there is no baud rate anywhere.
    /// </summary>
    public static class TcpDiscovery
    {
        /// <summary>Telnet port the firmware listens on.</summary>
        public const int DefaultPort = 23;

        /// <summary>Connect plus reply budget for one address.</summary>
        public static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromSeconds(2);

        /// <summary>How long the status question waits for the banner once connected.</summary>
        public static readonly TimeSpan DefaultReplyTimeout = TimeSpan.FromMilliseconds(800);

        /// <summary>
        /// Connects to <paramref name="address"/>:<paramref name="port"/>, sends the
        /// three-byte status preamble and reads the reply. Never throws: a closed port, a
        /// refused connection or a silent server all come back as
        /// <see cref="HandshakeProbe.Silent"/>.
        /// </summary>
        public static HandshakeProbe Probe(
            IPAddress? address,
            int port,
            TimeSpan timeout,
            CancellationToken token = default)
        {
            if (address is null || !LedLimits.IsValidPort(port))
            {
                return HandshakeProbe.Silent;
            }

            if (timeout <= TimeSpan.Zero)
            {
                timeout = DefaultProbeTimeout;
            }

            if (token.IsCancellationRequested)
            {
                return HandshakeProbe.Silent;
            }

            int connectBudgetMs = (int)Math.Clamp(timeout.TotalMilliseconds * 0.6, 150, 3000);
            Socket? socket = null;
            try
            {
                socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true
                };

                IAsyncResult pending = socket.BeginConnect(address, port, null, null);
                if (!pending.AsyncWaitHandle.WaitOne(connectBudgetMs))
                {
                    return HandshakeProbe.Silent;
                }

                socket.EndConnect(pending);

                // Respect the caller's budget: a scan probing many rows must not pay the
                // full reply window on every silent Telnet server.
                int replyBudgetMs = (int)Math.Clamp(
                    Math.Min(DefaultReplyTimeout.TotalMilliseconds, timeout.TotalMilliseconds),
                    100,
                    3000);

                using var stream = new NetworkStream(socket, ownsSocket: false);
                stream.ReadTimeout = replyBudgetMs;
                stream.WriteTimeout = 500;
                stream.Write(DeviceDiscovery.Preamble.Span);

                string text = ReadReply(stream);
                if (text.Length == 0)
                {
                    return HandshakeProbe.Silent;
                }

                return ParseReply(text);
            }
            catch (Exception ex) when (
                ex is SocketException or IOException or ObjectDisposedException or
                ArgumentException or InvalidOperationException)
            {
                return HandshakeProbe.Silent;
            }
            finally
            {
                socket?.Dispose();
            }
        }

        /// <summary>Async version of <see cref="Probe"/>.</summary>
        public static async Task<HandshakeProbe> ProbeAsync(
            IPAddress? address,
            int port,
            TimeSpan timeout,
            CancellationToken token = default)
        {
            return await Task.Run(() => Probe(address, port, timeout, token), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Probes several addresses in parallel - the network sweep hands over the few
        /// rows that could be the controller, and the first one that answers the status
        /// question is the controller.
        /// </summary>
        public static async Task<IReadOnlyList<TcpControllerDevice>> FindControllersAsync(
            IEnumerable<IPAddress> addresses,
            int port,
            TimeSpan timeout,
            CancellationToken token = default)
        {
            IPAddress[] candidates = addresses?.Distinct().ToArray() ?? Array.Empty<IPAddress>();
            if (candidates.Length == 0 || !LedLimits.IsValidPort(port))
            {
                return Array.Empty<TcpControllerDevice>();
            }

            Task<HandshakeProbe>[] probes = candidates
                .Select(address => ProbeAsync(address, port, timeout, token))
                .ToArray();

            HandshakeProbe[] replies = await Task.WhenAll(probes).ConfigureAwait(false);

            var found = new List<TcpControllerDevice>();
            for (int index = 0; index < candidates.Length; index++)
            {
                HandshakeProbe reply = replies[index];
                if (reply.FirmwareVersion is not null)
                {
                    found.Add(new TcpControllerDevice(
                        candidates[index],
                        port,
                        reply.FirmwareVersion,
                        reply.RawResponse ?? string.Empty));
                }
            }

            return found;
        }

        /// <summary>
        /// Turns a reply into a probe result: the banner when present, and whether the
        /// bytes acknowledge the controller (banner, letter O or ACK frame).
        /// </summary>
        public static HandshakeProbe ParseReply(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return HandshakeProbe.Silent;
            }

            string? version = DeviceDiscovery.ExtractFirmwareVersion(text);
            bool acknowledged = version is not null ||
                LedProtocol.CountTextAcks(Encoding.ASCII.GetBytes(text)) > 0;
            return new HandshakeProbe(true, version, text.Trim(), acknowledged);
        }

        private static string ReadReply(NetworkStream stream)
        {
            var text = new StringBuilder();
            var buffer = new byte[256];

            try
            {
                while (text.Length < 512)
                {
                    int read = stream.Read(buffer, 0, buffer.Length);
                    if (read <= 0)
                    {
                        break;
                    }

                    text.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    if (text.ToString().Contains('\n'))
                    {
                        break;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
            {
                // A read timeout simply means the reply was shorter or absent.
            }

            return text.ToString();
        }
    }
}
