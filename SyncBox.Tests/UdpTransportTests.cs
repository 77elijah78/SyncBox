using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using SyncBox.Services;
using Xunit;

namespace SyncBox.Tests
{
    public class UdpTransportTests
    {
        [Fact]
        public void TheHandshakeIsAnsweredOnTheStreamingSocketItself()
        {
            using var device = new FakeController();
            using var transport = new UdpTransport("127.0.0.1", device.Port);
            transport.Open();

            UdpProbeResult reply = transport.Handshake(TimeSpan.FromSeconds(1));

            Assert.True(reply.Answered);
            Assert.Equal("Sync Box V1.0", reply.FirmwareVersion);
            Assert.True(transport.HandshakeAnswered);
            Assert.Equal("Sync Box V1.0", transport.ControllerVersion);
            Assert.True(transport.ReceivedReplies >= 1);
        }

        [Fact]
        public void APixelFrameIsVerifiedWhenTheControllerAcknowledgesIt()
        {
            using var device = new FakeController();
            using var transport = new UdpTransport("127.0.0.1", device.Port);
            transport.Open();

            UdpProbeResult reply = transport.VerifyPixels(58, TimeSpan.FromSeconds(1));

            Assert.True(reply.Answered);
            Assert.True(reply.Acknowledged);
        }

        [Fact]
        public void TheReceiverRaisesATextAckWhileStreaming()
        {
            using var device = new FakeController();
            using var ack = new ManualResetEventSlim(false);
            using var transport = new UdpTransport("127.0.0.1", device.Port);
            transport.TextAckReceived += () => ack.Set();

            transport.Open();
            transport.StartListening();
            transport.Send(LedProtocol.CreateFrame(LedFrameKind.Pixels, 4, new byte[12]));

            Assert.True(ack.Wait(TimeSpan.FromSeconds(2)), "No ACK was raised over UDP.");
            Assert.True(transport.ReceivedReplies >= 1);
        }

        [Fact]
        public void AnAddressThatDoesNotAnswerFailsTheHandshakeQuietly()
        {
            int port;
            using (var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
            }

            using var transport = new UdpTransport("127.0.0.1", port);
            transport.Open();

            Assert.False(transport.Handshake(TimeSpan.FromMilliseconds(150)).Answered);
            Assert.False(transport.VerifyPixels(58, TimeSpan.FromMilliseconds(150)).Answered);
        }

        /// <summary>
        /// Answers the handshake with the firmware banner and every pixel frame with the
        /// plain letter O, exactly like the controller does over serial.
        /// </summary>
        private sealed class FakeController : IDisposable
        {
            private readonly UdpClient _client;
            private readonly CancellationTokenSource _stop = new();
            private readonly Thread _worker;

            public FakeController()
            {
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
                            byte[] banner = Encoding.ASCII.GetBytes("Sync Box V1.0\r\n");
                            _client.Send(banner, banner.Length, remote);
                        }
                        else if (LedProtocol.Verify(request))
                        {
                            byte[] ack = Encoding.ASCII.GetBytes("O");
                            _client.Send(ack, ack.Length, remote);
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
