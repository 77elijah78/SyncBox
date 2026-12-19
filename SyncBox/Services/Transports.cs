using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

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

    public sealed class TcpTransport : ISyncTransport
    {
        private const int ConnectTimeoutMs = 4000;
        private const int IdleReadTimeoutMs = 100;

        private readonly string _address;
        private readonly int _port;
        private readonly LedFrameReader _reader = new();
        private Socket? _socket;
        private NetworkStream? _stream;
        private Thread? _receiver;
        private volatile bool _running;
        private long _receivedReplies;
        private bool _disposed;

        public TcpTransport(string address, int port)
        {
            _address = address?.Trim() ?? string.Empty;
            _port = port;
            _reader.FrameReceived += frame => FrameReceived?.Invoke(frame);
        }

        public event Action<LedFrame>? FrameReceived;

        /// <summary>Raised when the controller answers with the plain letter O instead of a frame.</summary>
        public event Action? TextAckReceived;

        public string Name => $"Telnet {_address}:{_port}";

        public bool IsOpen => _socket is { Connected: true } && _stream is not null;

        public string? LastError { get; private set; }

        public long SentFrames { get; private set; }

        public long FailedFrames { get; private set; }

        /// <summary>Bytes the controller sent back on the Telnet stream.</summary>
        public long ReceivedReplies => Interlocked.Read(ref _receivedReplies);

        /// <summary>Banner the controller sent for the status question, when it answered.</summary>
        public string? ControllerVersion { get; private set; }

        /// <summary>True when the controller answered the status question on this socket.</summary>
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
                LastError = $"{_port} is not a valid Telnet port.";
                throw new ArgumentOutOfRangeException(nameof(_port));
            }

            // A raw socket with BeginConnect/EndConnect: the connect budget is explicit and
            // nothing depends on a Task-based API that changed shape between runtimes.
            Socket? socket = null;
            try
            {
                socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true
                };

                IAsyncResult pending = socket.BeginConnect(address, _port, null, null);
                if (!pending.AsyncWaitHandle.WaitOne(ConnectTimeoutMs))
                {
                    socket.Close();
                    LastError = $"No Telnet service answered on {_address}:{_port} within {ConnectTimeoutMs / 1000} s.";
                    throw new InvalidOperationException(LastError);
                }

                socket.EndConnect(pending);

                var stream = new NetworkStream(socket, ownsSocket: true)
                {
                    ReadTimeout = IdleReadTimeoutMs,
                    WriteTimeout = 500
                };

                _socket = socket;
                _stream = stream;
                socket = null;
                LastError = null;
            }
            catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException)
            {
                Close();
                LastError = $"Could not open {_address}:{_port}: {ex.Message}";
                throw new InvalidOperationException(LastError, ex);
            }
            finally
            {
                socket?.Dispose();
            }
        }

        public void Send(ReadOnlySpan<byte> data)
        {
            NetworkStream? stream = _stream;
            if (stream is null)
            {
                return;
            }

            try
            {
                stream.Write(data);
                SentFrames++;
                LastError = null;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
            {
                FailedFrames++;
                LastError = $"Telnet send failed: {ex.Message}";
            }
        }

        /// <summary>
        /// Sends the <c>AF 05 D1</c> status question on the streaming socket and reads the
        /// answer, exactly like the serial handshake. A Telnet server that is not the
        /// controller either refuses the socket or answers with something else.
        /// </summary>
        public HandshakeProbe Handshake(TimeSpan timeout)
        {
            NetworkStream? stream = _stream;
            if (stream is null)
            {
                return HandshakeProbe.Silent;
            }

            if (timeout <= TimeSpan.Zero)
            {
                timeout = TcpDiscovery.DefaultProbeTimeout;
            }

            try
            {
                stream.ReadTimeout = (int)Math.Clamp(timeout.TotalMilliseconds, 100, 5000);
                stream.Write(DeviceDiscovery.Preamble.Span);

                HandshakeProbe reply = TcpDiscovery.ParseReply(ReadText(stream, timeout));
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
            catch (Exception ex) when (
                ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
            {
                return HandshakeProbe.Silent;
            }
            finally
            {
                try
                {
                    stream.ReadTimeout = IdleReadTimeoutMs;
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        /// <summary>
        /// Sends one dim-white frame, so connecting visibly lights the strip for a moment.
        /// A build that also acknowledges frames will report it through
        /// <see cref="TextAckReceived"/> like any other frame.
        /// </summary>
        public void SendTestFrame(int ledCount)
        {
            ledCount = LedLimits.Clamp(ledCount);
            byte[] pixels = new byte[ledCount * 3];
            pixels.AsSpan().Fill(48);
            Send(LedProtocol.CreateFrame(LedFrameKind.Pixels, ledCount, pixels));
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
                Name = "SyncBox Telnet receiver"
            };
            _receiver.Start();
        }

        private void ReceiveLoop()
        {
            var buffer = new byte[2048];
            while (_running)
            {
                NetworkStream? stream = _stream;
                if (stream is null)
                {
                    return;
                }

                try
                {
                    int read = stream.Read(buffer, 0, buffer.Length);
                    if (read <= 0)
                    {
                        // The controller closed the Telnet session.
                        return;
                    }

                    Interlocked.Add(ref _receivedReplies, read);
                    ReadOnlySpan<byte> chunk = buffer.AsSpan(0, read);
                    int textAcks = LedProtocol.CountTextAcks(chunk);
                    _reader.Append(chunk);

                    for (int index = 0; index < textAcks; index++)
                    {
                        TextAckReceived?.Invoke();
                    }
                }
                catch (IOException)
                {
                    // Read timeout: the controller simply had nothing to say.
                }
                catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or SocketException)
                {
                    return;
                }
            }
        }

        private static string ReadText(NetworkStream stream, TimeSpan timeout)
        {
            var text = new StringBuilder();
            var buffer = new byte[256];
            DateTime deadline = DateTime.UtcNow + timeout;

            while (DateTime.UtcNow < deadline && text.Length < 512)
            {
                try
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
                catch (IOException)
                {
                    break;
                }
            }

            return text.ToString();
        }

        public void Close()
        {
            _running = false;
            _reader.Reset();

            Thread? receiver = _receiver;
            _receiver = null;

            NetworkStream? stream = _stream;
            Socket? socket = _socket;
            _stream = null;
            _socket = null;

            try
            {
                stream?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }

            try
            {
                socket?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }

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
