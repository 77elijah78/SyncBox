using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace SyncBox.Services
{
    public interface ISyncTransport : IDisposable
    {
        string Name { get; }

        bool IsOpen { get; }

        string? LastError { get; }

        void Open();

        void Send(ReadOnlySpan<byte> data);

        void Close();
    }

    public sealed class SerialTransport : ISyncTransport
    {
        private readonly string _portName;
        private readonly int _baudRate;
        private readonly LedFrameReader _reader = new();
        private SerialPort? _port;
        private byte[]? _writeBuffer;
        private bool _disposed;

        public SerialTransport(string portName, int baudRate)
        {
            if (string.IsNullOrWhiteSpace(portName))
            {
                throw new ArgumentException("A serial port name is required.", nameof(portName));
            }

            _portName = portName.Trim();
            _baudRate = LedLimits.ClampBaud(baudRate);
            _reader.FrameReceived += frame => FrameReceived?.Invoke(frame);
        }

        public event Action<LedFrame>? FrameReceived;

        /// <summary>Raised when the device answers with the plain letter O instead of a frame.</summary>
        public event Action? TextAckReceived;

        public string Name => $"Serial {_portName} @ {_baudRate}";

        public bool IsOpen => _port is { IsOpen: true };

        public string? LastError { get; private set; }

        public static IReadOnlyList<string> AvailablePorts()
        {
            try
            {
                return SerialPort.GetPortNames().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        public void Open()
        {
            if (IsOpen)
            {
                return;
            }

            Close();
            _reader.Reset();

            var port = new SerialPort(_portName, _baudRate, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = 200,
                WriteTimeout = 200,
                Handshake = Handshake.None,
                DtrEnable = true,
                RtsEnable = true,
                ReadBufferSize = 8192,
                WriteBufferSize = 8192
            };

            port.DataReceived += OnDataReceived;

            try
            {
                port.Open();
                _port = port;
                LastError = null;
            }
            catch (Exception ex)
            {
                port.DataReceived -= OnDataReceived;
                port.Dispose();
                LastError = $"Could not open {_portName}: {ex.Message}";
                throw new InvalidOperationException(LastError, ex);
            }
        }

        public void Send(ReadOnlySpan<byte> data)
        {
            if (!IsOpen || _port is null)
            {
                return;
            }

            try
            {
                if (_writeBuffer is null || _writeBuffer.Length != data.Length)
                {
                    _writeBuffer = new byte[data.Length];
                }

                data.CopyTo(_writeBuffer);
                _port.Write(_writeBuffer, 0, data.Length);
            }
            catch (TimeoutException)
            {
                LastError = $"Write to {_portName} timed out.";
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
            {
                LastError = $"Write to {_portName} failed: {ex.Message}";
            }
        }

        public void Close()
        {
            SerialPort? port = _port;
            _port = null;
            if (port is null)
            {
                return;
            }

            try
            {
                port.DataReceived -= OnDataReceived;
                if (port.IsOpen)
                {
                    port.Close();
                }
            }
            catch
            {
            }
            finally
            {
                port.Dispose();
            }
        }

        private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            SerialPort? port = sender as SerialPort;
            if (port is null || !port.IsOpen)
            {
                return;
            }

            try
            {
                int available = port.BytesToRead;
                if (available <= 0)
                {
                    return;
                }

                var buffer = new byte[Math.Min(available, 1024)];
                int read = port.Read(buffer, 0, buffer.Length);
                if (read > 0)
                {
                    ReadOnlySpan<byte> chunk = buffer.AsSpan(0, read);
                    int textAcks = LedProtocol.CountTextAcks(chunk);
                    _reader.Append(chunk);

                    // A single letter is enough for the waiting frame loop, the flag is
                    // reused by every acknowledgement in the chunk.
                    for (int index = 0; index < textAcks; index++)
                    {
                        TextAckReceived?.Invoke();
                    }
                }
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException)
            {
                LastError = $"Read from {_portName} failed: {ex.Message}";
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Close();
        }
    }

    public sealed class UdpTransport : ISyncTransport
    {
        private const int MaxReportedFailures = 5;
        private const int IdleReceiveTimeoutMs = 100;

        private readonly string _address;
        private readonly int _port;
        private readonly LedFrameReader _reader = new();
        private UdpClient? _client;
        private IPEndPoint? _endpoint;
        private IPEndPoint _remote = new(IPAddress.Any, 0);
        private Thread? _receiver;
        private volatile bool _running;
        private int _failureCount;
        private long _receivedReplies;
        private bool _disposed;

        public UdpTransport(string address, int port)
        {
            _address = address?.Trim() ?? string.Empty;
            _port = port;
            _reader.FrameReceived += frame => FrameReceived?.Invoke(frame);
        }

        public event Action<LedFrame>? FrameReceived;

        /// <summary>Raised when the controller answers with the plain letter O instead of a frame.</summary>
        public event Action? TextAckReceived;

        public string Name => $"UDP {_address}:{_port}";

        public bool IsOpen => _client is not null && _endpoint is not null;

        public string? LastError { get; private set; }

        public long SentFrames { get; private set; }

        public long FailedFrames { get; private set; }

        /// <summary>Datagrams the controller sent back on this socket.</summary>
        public long ReceivedReplies => Interlocked.Read(ref _receivedReplies);

        /// <summary>Banner the controller sent for the handshake on this socket, when it answered.</summary>
        public string? ControllerVersion { get; private set; }

        /// <summary>True when the controller answered the handshake on this socket.</summary>
        public bool HandshakeAnswered { get; private set; }

        public void Open()
        {
            if (IsOpen)
            {
                return;
            }

            Close();

            if (!IPAddress.TryParse(_address, out IPAddress? address))
            {
                LastError = $"'{_address}' is not a valid IP address.";
                throw new ArgumentException(LastError);
            }

            if (!LedLimits.IsValidPort(_port))
            {
                LastError = $"{_port} is not a valid UDP port.";
                throw new ArgumentOutOfRangeException(nameof(_port));
            }

            try
            {
                _client = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
                _client.EnableBroadcast = true;
                _client.Client.SetSocketOption(SocketOptionLevel.Socket,
                    SocketOptionName.SendTimeout, 200);
                _client.Client.ReceiveTimeout = IdleReceiveTimeoutMs;
                _endpoint = new IPEndPoint(address, _port);
                _remote = new IPEndPoint(IPAddress.Any, 0);
                LastError = null;
            }
            catch (Exception ex)
            {
                Close();
                LastError = "Could not open the UDP socket: " + ex.Message;
                throw new InvalidOperationException(LastError, ex);
            }
        }

        public void Send(ReadOnlySpan<byte> data)
        {
            if (!IsOpen || _client is null || _endpoint is null)
            {
                return;
            }

            try
            {
                _client.Client.SendTo(data, SocketFlags.None, _endpoint);
                SentFrames++;
                LastError = null;
            }
            catch (Exception ex)
            {
                FailedFrames++;
                if (_failureCount++ < MaxReportedFailures)
                {
                    LastError = $"UDP send failed: {ex.Message}";
                }
            }
        }

        /// <summary>
        /// Asks the firmware for its banner on the streaming socket itself, exactly like
        /// the serial handshake. Some controller builds ignore pixel frames until they
        /// have seen <c>AF 05 D1</c> from the sender, so this runs before streaming.
        /// </summary>
        public UdpProbeResult Handshake(TimeSpan timeout)
        {
            if (!IsOpen || _client is null || _endpoint is null)
            {
                return UdpProbeResult.Silent;
            }

            if (timeout <= TimeSpan.Zero)
            {
                timeout = UdpDiscovery.DefaultProbeTimeout;
            }

            try
            {
                _client.Client.ReceiveTimeout = (int)Math.Clamp(timeout.TotalMilliseconds, 50, 5000);
                byte[] preamble = DeviceDiscovery.Preamble.ToArray();
                _client.Send(preamble, preamble.Length, _endpoint);

                UdpProbeResult reply = ReadReply();
                if (reply.Answered)
                {
                    HandshakeAnswered = true;
                    if (reply.FirmwareVersion is not null)
                    {
                        ControllerVersion = reply.FirmwareVersion;
                    }
                }

                return reply;
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                return UdpProbeResult.Silent;
            }
            finally
            {
                RestoreIdleTimeout();
            }
        }

        /// <summary>
        /// Sends one black pixel frame and waits for the controller to acknowledge it.
        /// This is the only proof that the LED path itself works over UDP.
        /// </summary>
        public UdpProbeResult VerifyPixels(int ledCount, TimeSpan timeout)
        {
            if (!IsOpen || _client is null || _endpoint is null)
            {
                return UdpProbeResult.Silent;
            }

            ledCount = LedLimits.Clamp(ledCount);
            if (timeout <= TimeSpan.Zero)
            {
                timeout = UdpDiscovery.DefaultProbeTimeout;
            }

            try
            {
                _client.Client.ReceiveTimeout = (int)Math.Clamp(timeout.TotalMilliseconds, 50, 5000);
                byte[] frame = new byte[LedProtocol.FrameSize(ledCount)];

                // A dim white frame, not black: connecting visibly lights the strip for a
                // moment, so a dropped frame is obvious instead of looking like "off".
                byte[] pixels = new byte[ledCount * 3];
                pixels.AsSpan().Fill(48);
                LedProtocol.WriteFrame(frame, LedFrameKind.Pixels, ledCount, pixels);
                _client.Client.SendTo(frame, SocketFlags.None, _endpoint);

                UdpProbeResult reply = ReadReply();
                if (reply.Answered && ControllerVersion is null)
                {
                    ControllerVersion = reply.FirmwareVersion;
                }

                return reply;
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                return UdpProbeResult.Silent;
            }
            finally
            {
                RestoreIdleTimeout();
            }
        }

        /// <summary>Starts collecting ACK letters and ACK frames in the background.</summary>
        public void StartListening()
        {
            if (!IsOpen || _running)
            {
                return;
            }

            _running = true;
            _receiver = new Thread(ReceiveLoop)
            {
                IsBackground = true,
                Name = "SyncBox UDP receiver"
            };
            _receiver.Start();
        }

        private UdpProbeResult ReadReply()
        {
            if (_client is null)
            {
                return UdpProbeResult.Silent;
            }

            byte[] data = _client.Receive(ref _remote);
            if (data.Length == 0)
            {
                return UdpProbeResult.Silent;
            }

            Interlocked.Increment(ref _receivedReplies);
            return UdpDiscovery.ParseDatagram(data, data.Length);
        }

        private void RestoreIdleTimeout()
        {
            try
            {
                if (_client is not null)
                {
                    _client.Client.ReceiveTimeout = IdleReceiveTimeoutMs;
                }
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private void ReceiveLoop()
        {
            var buffer = new byte[2048];
            while (_running)
            {
                try
                {
                    UdpClient? client = _client;
                    if (client is null)
                    {
                        return;
                    }

                    // ReceiveFrom needs an EndPoint reference; the UdpClient.Receive
                    // overload used by the handshake needs an IPEndPoint one, so the two
                    // paths keep their own endpoint objects.
                    EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                    int read = client.Client.ReceiveFrom(buffer, ref remote);
                    if (read <= 0)
                    {
                        continue;
                    }

                    Interlocked.Increment(ref _receivedReplies);
                    ReadOnlySpan<byte> chunk = buffer.AsSpan(0, read);
                    int textAcks = LedProtocol.CountTextAcks(chunk);
                    _reader.Append(chunk);

                    for (int index = 0; index < textAcks; index++)
                    {
                        TextAckReceived?.Invoke();
                    }
                }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.TimedOut or SocketError.WouldBlock)
                {
                    // Idle socket: nothing arrived in the last 100 ms.
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // ICMP port unreachable from an earlier datagram; keep listening.
                }
                catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or ArgumentException)
                {
                    return;
                }
                catch (SocketException)
                {
                    return;
                }
            }
        }

        public void Close()
        {
            _running = false;
            _reader.Reset();

            Thread? receiver = _receiver;
            _receiver = null;

            UdpClient? client = _client;
            _client = null;
            _endpoint = null;
            client?.Dispose();

            if (receiver is not null && receiver != Thread.CurrentThread)
            {
                receiver.Join(TimeSpan.FromMilliseconds(250));
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Close();
        }
    }
}
