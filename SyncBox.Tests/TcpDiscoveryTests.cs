using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using SyncBox.Services;
using Xunit;

namespace SyncBox.Tests
{
    public class TcpDiscoveryTests
    {
        [Fact]
        public void TheFirmwareListensOnTelnetPortTwentyThree()
        {
            Assert.Equal(23, TcpDiscovery.DefaultPort);
        }

        [Fact]
        public void TheStatusQuestionFindsTheControllerOnItsTelnetPort()
        {
            using var device = new FakeTelnetServer();

            HandshakeProbe probe = TcpDiscovery.Probe(
                IPAddress.Loopback,
                device.Port,
                TimeSpan.FromSeconds(1));

            Assert.True(probe.Answered);
            Assert.True(probe.Acknowledged);
            Assert.Equal("Sync Box V1.0", probe.FirmwareVersion);
        }

        [Fact]
        public void AClosedPortIsSilentInsteadOfThrowing()
        {
            var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            HandshakeProbe probe = TcpDiscovery.Probe(IPAddress.Loopback, port, TimeSpan.FromSeconds(1));

            Assert.False(probe.Answered);
            Assert.Null(probe.FirmwareVersion);
        }

        [Fact]
        public void AnInvalidAddressOrPortIsRejectedWithoutConnecting()
        {
            Assert.False(TcpDiscovery.Probe(null, 23, TimeSpan.FromMilliseconds(50)).Answered);
            Assert.False(TcpDiscovery.Probe(IPAddress.Loopback, 0, TimeSpan.FromMilliseconds(50)).Answered);
            Assert.False(TcpDiscovery.Probe(IPAddress.Loopback, 70000, TimeSpan.FromMilliseconds(50)).Answered);
        }

        [Fact]
        public void TheBannerAndTheLetterOAreBothAcknowledgements()
        {
            HandshakeProbe banner = TcpDiscovery.ParseReply("Sync Box V1.0\r\n");
            HandshakeProbe letter = TcpDiscovery.ParseReply("O");
            HandshakeProbe other = TcpDiscovery.ParseReply("xyz");

            Assert.True(banner.IsController);
            Assert.True(banner.Acknowledged);
            Assert.Equal("Sync Box V1.0", banner.FirmwareVersion);

            Assert.True(letter.Acknowledged);
            Assert.False(letter.IsController);

            Assert.True(other.Answered);
            Assert.False(other.Acknowledged);
        }

        [Fact]
        public async Task SeveralCandidatesCanBeAskedAtOnce()
        {
            using var device = new FakeTelnetServer();

            IReadOnlyList<TcpControllerDevice> found = await TcpDiscovery.FindControllersAsync(
                new[] { IPAddress.Loopback },
                device.Port,
                TimeSpan.FromSeconds(1));

            TcpControllerDevice controller = Assert.Single(found);
            Assert.Equal("127.0.0.1", controller.AddressText);
            Assert.Equal("Sync Box V1.0", controller.FirmwareVersion);
        }
    }
}
