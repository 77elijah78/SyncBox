using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using SyncBox.Services;
using Xunit;

namespace SyncBox.Tests
{
    public class UdpDiscoveryTests
    {
        [Theory]
        [InlineData("Sync Box V1.0", true)]
        [InlineData("sync box v1.0\r\n", true)]
        [InlineData("hello", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void TheFirmwareBannerIsTheOnlyThingThatCountsAsAVerifiedReply(string? reply, bool expected)
        {
            Assert.Equal(expected, UdpDiscovery.IsControllerReply(reply));
        }

        [Fact]
        public void ABannerIsAlsoAnAcknowledgement()
        {
            UdpProbeResult result = UdpDiscovery.ParseDatagram(
                Encoding.ASCII.GetBytes("Sync Box V1.0\r\n"), 15);

            Assert.True(result.Answered);
            Assert.True(result.Acknowledged);
            Assert.True(result.IsController);
        }

        [Fact]
        public void ThePlainLetterOAcknowledgesWithoutABanner()
        {
            UdpProbeResult result = UdpDiscovery.ParseDatagram(Encoding.ASCII.GetBytes("O"), 1);

            Assert.True(result.Answered);
            Assert.True(result.Acknowledged);
            Assert.False(result.IsController);
            Assert.Null(result.FirmwareVersion);
        }

        [Fact]
        public void UnrelatedBytesAreAReplyButNeverAnAcknowledgement()
        {
            UdpProbeResult result = UdpDiscovery.ParseDatagram(Encoding.ASCII.GetBytes("xyz"), 3);

            Assert.True(result.Answered);
            Assert.False(result.Acknowledged);
            Assert.False(result.IsController);
        }

        [Fact]
        public void PortCandidatesStartAtTheDefaultAndHaveNoDuplicates()
        {
            Assert.Equal(1234, UdpDiscovery.DefaultPortCandidates[0]);
            Assert.Equal(
                UdpDiscovery.DefaultPortCandidates.Count,
                UdpDiscovery.DefaultPortCandidates.Distinct().Count());
        }

        [Fact]
        public void ThePortSweepFindsAControllerOnAnUnusualPort()
        {
            using var device = new FakeController();

            IReadOnlyList<int> ports = UdpDiscovery.SweepPorts(
                IPAddress.Loopback,
                Math.Max(1, device.Port - 8),
                Math.Min(65535, device.Port + 8),
                TimeSpan.FromMilliseconds(200),
                chunkSize: 32);

            Assert.Contains(device.Port, ports);
        }

        [Fact]
        public void AnEmptyPortRangeIsRejectedWithoutScanning()
        {
            Assert.Empty(UdpDiscovery.SweepPorts(IPAddress.Loopback, 0, 10, TimeSpan.FromMilliseconds(20)));
            Assert.Empty(UdpDiscovery.SweepPorts(null, 1, 10, TimeSpan.FromMilliseconds(20)));
            Assert.Empty(UdpDiscovery.SweepPorts(IPAddress.Loopback, 500, 100, TimeSpan.FromMilliseconds(20)));
        }

        [Fact]
        public void APixelFrameProbeIsAcknowledgedByAControllerThatDrawsIt()
        {
            using var device = new FakeController(acknowledgePixels: true);

            UdpProbeResult result = UdpDiscovery.ProbePixels(
                IPAddress.Loopback,
                device.Port,
                58,
                TimeSpan.FromMilliseconds(1500));

            Assert.True(result.Answered);
            Assert.True(result.Acknowledged);
        }

        [Fact]
        public void AProbeResultKnowsTheDifferenceBetweenAReplyAndTheBanner()
        {
            var banner = new UdpProbeResult(true, "Sync Box V1.0", "Sync Box V1.0");
            var other = new UdpProbeResult(true, null, "OK");
            var silent = UdpProbeResult.Silent;

            Assert.True(banner.IsController);
            Assert.True(other.Answered);
            Assert.False(other.IsController);
            Assert.False(silent.Answered);
            Assert.False(silent.IsController);
        }

        [Fact]
        public void BroadcastTargetsAskEverySubnetPlusTheLimitedBroadcastAddress()
        {
            IReadOnlyList<IPAddress> targets = UdpDiscovery.BroadcastTargets(new[]
            {
                IPAddress.Parse("192.168.1.255"),
                IPAddress.Parse("10.0.0.255")
            });

            Assert.Contains(IPAddress.Parse("192.168.1.255"), targets);
            Assert.Contains(IPAddress.Parse("10.0.0.255"), targets);
            Assert.Contains(IPAddress.Broadcast, targets);
        }

        [Fact]
        public void BroadcastTargetsNeverDuplicateAnAddress()
        {
            IReadOnlyList<IPAddress> targets = UdpDiscovery.BroadcastTargets(new[]
            {
                IPAddress.Parse("192.168.1.255"),
                IPAddress.Parse("192.168.1.255"),
                IPAddress.Broadcast
            });

            Assert.Equal(targets.Count, targets.Distinct().Count());
            Assert.Equal(2, targets.Count);
        }

        [Fact]
        public void BroadcastTargetsStillIncludeTheLimitedBroadcastWhenNothingIsPassed()
        {
            IReadOnlyList<IPAddress> targets = UdpDiscovery.BroadcastTargets(null);

            Assert.Equal(new[] { IPAddress.Broadcast }, targets);
        }

        [Fact]
        public void AControllerListeningOnUdpAnswersTheHandshakeProbe()
        {
            if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
            {
                return;
            }

            using var device = new FakeController();
            UdpProbeResult result = UdpDiscovery.Probe(
                IPAddress.Loopback,
                device.Port,
                TimeSpan.FromMilliseconds(1500));

            Assert.True(result.Answered);
            Assert.True(result.IsController);
            Assert.Contains("Sync Box V1.0", result.FirmwareVersion, StringComparison.Ordinal);
        }

        [Fact]
        public void AnAddressWithNothingListeningStaysSilentInsteadOfThrowing()
        {
            int port;
            using (var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
            }

            UdpProbeResult result = UdpDiscovery.Probe(
                IPAddress.Loopback,
                port,
                TimeSpan.FromMilliseconds(250));

            Assert.False(result.Answered);
            Assert.Null(result.FirmwareVersion);
        }

        [Fact]
        public void AnInvalidPortIsRejectedWithoutTouchingTheNetwork()
        {
            Assert.False(UdpDiscovery.Probe(IPAddress.Loopback, 0, TimeSpan.FromMilliseconds(50)).Answered);
            Assert.False(UdpDiscovery.Probe(IPAddress.Loopback, 70000, TimeSpan.FromMilliseconds(50)).Answered);
            Assert.False(UdpDiscovery.Probe(null, 1234, TimeSpan.FromMilliseconds(50)).Answered);
        }

        /// <summary>
        /// Answers the serial preamble the way the ESP firmware does: one plain text line.
        /// </summary>
        private sealed class FakeController : IDisposable
        {
            private readonly UdpClient _client;
            private readonly CancellationTokenSource _stop = new();
            private readonly Thread _worker;

            private readonly bool _acknowledgePixels;

            public FakeController(bool acknowledgePixels = false)
            {
                _acknowledgePixels = acknowledgePixels;
                _client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                Port = ((IPEndPoint)_client.Client.LocalEndPoint!).Port;
                _worker = new Thread(Serve) { IsBackground = true };
                _worker.Start();
            }

            public int Port { get; }

            private void Serve()
            {
                var remote = new IPEndPoint(IPAddress.Any, 0);
                while (!_stop.IsCancellationRequested)
                {
                    try
                    {
                        byte[] request = _client.Receive(ref remote);
                        if (request.Length >= 3 && request[0] == 0xAF && request[1] == 0x05 && request[2] == 0xD1)
                        {
                            byte[] reply = Encoding.ASCII.GetBytes("Sync Box V1.0\r\n");
                            _client.Send(reply, reply.Length, remote);
                        }
                        else if (_acknowledgePixels && LedProtocol.Verify(request))
                        {
                            byte[] reply = Encoding.ASCII.GetBytes("O");
                            _client.Send(reply, reply.Length, remote);
                        }
                    }
                    catch (Exception)
                    {
                        return;
                    }
                }
            }

            public void Dispose()
            {
                _stop.Cancel();
                _client.Dispose();
                _worker.Join(TimeSpan.FromSeconds(1));
                _stop.Dispose();
            }
        }
    }
}
