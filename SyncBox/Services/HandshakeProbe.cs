using System;

namespace SyncBox.Services
{
    /// <summary>
    /// Answer to the <c>AF 05 D1</c> status question, whether it came back from the
    /// firmware's Telnet server or - inside a network scan - from a broadcast. Recorded
    /// by the user as <c>Sync Box V1.0</c> on both Telnet and serial.
    /// <see cref="Answered"/> is true when any bytes came back,
    /// <see cref="Acknowledged"/> when they acknowledge the controller itself.
    /// </summary>
    public readonly struct HandshakeProbe
    {
        public static readonly HandshakeProbe Silent = new(false, null, null);

        public HandshakeProbe(bool answered, string? firmwareVersion, string? rawResponse, bool acknowledged = false)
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
        /// True when the reply was the firmware banner, the letter <c>O</c> or an ACK
        /// frame - proof the controller processed the question.
        /// </summary>
        public bool Acknowledged { get; }

        /// <summary>True when the reply carried the <c>Sync Box</c> firmware banner.</summary>
        public bool IsController => FirmwareVersion is not null;
    }
}
