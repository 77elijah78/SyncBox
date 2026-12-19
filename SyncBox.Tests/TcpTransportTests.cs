using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using SyncBox.Services;
using Xunit;

namespace SyncBox.Tests
{
    public class TcpTransportTests
    {
        [Fact]
        public void OpeningTheTransportConnectsToTheTelnetPort()
        {
            using var device = new FakeTelnetServer();
            using var transport = new TcpTransport("127.0.0.1", device.Port);

            transport.Open();

            Assert.True(transport.IsOpen);
            Assert.Contains(device.Port.ToString(), transport.Name, StringComparison.Ordinal);
        }

        [Fact]
        public void TheHandshakeReadsTheBannerOnTheStreamingSocket()
        {
            using var device = new FakeTelnetServer();
            using var transport = new TcpTransport("127.0.0.1", device.Port);
            transport.Open();

            HandshakeProbe reply = transport.Handshake(TimeSpan.FromSeconds(1));

            Assert.True(reply.Answered);
            Assert.Equal("Sync Box V1.0", reply.FirmwareVersion);
            Assert.True(transport.HandshakeAnswered);
            Assert.Equal("Sync Box V1.0", transport.ControllerVersion);
        }

        [Fact]
        public void APixelFrameIsAcknowledgedOnTheTelnetStream()
        {
            using var device = new FakeTelnetServer();
            using var ack = new ManualResetEventSlim(false);
            using var transport = new TcpTransport("127.0.0.1", device.Port);
            transport.TextAckReceived += () => ack.Set();

            transport.Open();
            transport.StartListening();
            transport.Send(LedProtocol.CreateFrame(LedFrameKind.Pixels, 4, new byte[12]));

            Assert.True(ack.Wait(TimeSpan.FromSeconds(2)), "No ACK was raised over Telnet.");
            Assert.True(transport.ReceivedReplies >= 1);
        }

        [Fact]
        public void ASilentTelnetServerDoesNotClaimTheHandshake()
        {
            using var device = new FakeTelnetServer(answerStatus: false);
            using var transport = new TcpTransport("127.0.0.1", device.Port);
            transport.Open();

            Assert.False(transport.Handshake(TimeSpan.FromMilliseconds(300)).Answered);
            Assert.False(transport.HandshakeAnswered);
        }

        [Fact]
        public void AClosedPortFailsToOpenWithAReadableMessage()
        {
            int port;
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            using var transport = new TcpTransport("127.0.0.1", port);

            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => transport.Open());
            Assert.Contains(port.ToString(), error.Message, StringComparison.Ordinal);
            Assert.False(transport.IsOpen);
        }

        [Fact]
        public void TheTestFrameIsAFullValidPixelFrame()
        {
            using var device = new FakeTelnetServer();
            using var transport = new TcpTransport("127.0.0.1", device.Port);
            transport.Open();

            transport.SendTestFrame(58);

            Assert.Equal(1, transport.SentFrames);
        }
    }

    /// <summary>
    /// Minimal stand-in for the controller's Telnet server: answers the AF 05 D1 status
    /// question with the firmware banner and every pixel frame with the letter O.
    /// </summary>
    internal sealed class FakeTelnetServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly Thread _worker;
        private readonly bool _answerStatus;

        public FakeTelnetServer(bool answerStatus = true)
        {
            _answerStatus = answerStatus;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _worker = new Thread(Serve) { IsBackground = true };
            _worker.Start();
        }

        public int Port { get; }

        private void Serve()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (Exception)
                {
                    return;
                }

                ThreadPool.QueueUserWorkItem(_ => Handle(client));
            }
        }

        private void Handle(TcpClient client)
        {
            try
            {
                using (client)
                using (NetworkStream stream = client.GetStream())
                {
                    var buffer = new byte[1024];
                    while (!_stop.IsCancellationRequested)
                    {
                        int read = stream.Read(buffer, 0, buffer.Length);
                        if (read <= 0)
                        {
                            return;
                        }

                        if (read >= 3 && buffer[0] == 0xAF && buffer[1] == 0x05 && buffer[2] == 0xD1)
                        {
                            if (_answerStatus)
                            {
                                byte[] banner = Encoding.ASCII.GetBytes("Sync Box V1.0\r\n");
                                stream.Write(banner, 0, banner.Length);
                            }
                        }
                        else if (LedProtocol.Verify(buffer.AsSpan(0, read)))
                        {
                            byte[] ack = { (byte)'O' };
                            stream.Write(ack, 0, ack.Length);
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            _worker.Join(TimeSpan.FromSeconds(1));
            _stop.Dispose();
        }
    }
}
