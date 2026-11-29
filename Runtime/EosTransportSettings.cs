using Epic.OnlineServices.P2P;

namespace Nucleus.Integrations.EOS
{
    /// <summary>
    /// The settings of the EOS transport that Nucleus has no field of its own for.
    /// </summary>
    /// <remarks>
    /// The maximum number of clients and the timeouts are not here: they are the transport's ServerConfiguration.MaximumConnections, Configuration.ConnectingTimeoutSeconds and Configuration.ConnectedTimeoutSeconds, as on every Nucleus transport.
    /// A default-constructed value is not usable, because C# 9 structs carry no field defaults; start from <see cref="Default"/>.
    /// </remarks>
    public struct EosTransportSettings
    {
        /// <summary>
        /// The EOS socket name both peers must share: alphanumeric, at most <see cref="MaximumSocketNameLength"/> characters.
        /// </summary>
        /// <remarks>
        /// Each client session connects on this name followed by <see cref="SessionSuffixLength"/> random characters, and the host accepts any such name.
        /// A fresh name per session keeps EOS from swapping a returning player's new session into the link its previous session left behind, which EOS does without telling the host.
        /// </remarks>
        public string SocketName;
        /// <summary>
        /// Whether Epic's relay servers may or must carry the connection.
        /// </summary>
        /// <remarks>
        /// The host and its players must set the same value, because <see cref="RelayControl.NoRelays"/> and <see cref="RelayControl.ForceRelays"/> cannot connect to each other.
        /// </remarks>
        public RelayControl RelayControl;
        /// <summary>
        /// The most bytes the EOS incoming packet queue may hold.
        /// <see cref="UnsetPacketQueueMaximumBytes"/> removes the limit.
        /// </summary>
        public ulong IncomingPacketQueueMaximumBytes;
        /// <summary>
        /// The most bytes the EOS outgoing packet queue may hold.
        /// <see cref="UnsetPacketQueueMaximumBytes"/> removes the limit.
        /// </summary>
        public ulong OutgoingPacketQueueMaximumBytes;
        /// <summary>
        /// The settings a transport starts with: the default socket name, relays allowed and unlimited queues.
        /// </summary>
        public static EosTransportSettings Default => new()
        {
            SocketName = DefaultSocketName,
            RelayControl = RelayControl.AllowRelays,
            IncomingPacketQueueMaximumBytes = UnsetPacketQueueMaximumBytes,
            OutgoingPacketQueueMaximumBytes = UnsetPacketQueueMaximumBytes
        };
        /// <summary>
        /// The socket name used when none is chosen.
        /// </summary>
        public const string DefaultSocketName = "Nucleus";
        /// <summary>
        /// The longest <see cref="SocketName"/>, in characters: the longest name EOS accepts, less <see cref="SessionSuffixLength"/>.
        /// </summary>
        public const int MaximumSocketNameLength = P2PInterface.SOCKETID_SOCKETNAME_SIZE - 1 - SessionSuffixLength;
        /// <summary>
        /// How many random characters a client session adds to <see cref="SocketName"/> to name its own EOS socket.
        /// </summary>
        public const int SessionSuffixLength = 8;
        /// <summary>
        /// The largest packet EOS sends, in bytes, which is the transport's maximum transmission unit.
        /// </summary>
        public const uint MaximumTransmissionUnit = P2PInterface.MAX_PACKET_SIZE;
        /// <summary>
        /// A packet queue size that removes the limit.
        /// </summary>
        public const ulong UnsetPacketQueueMaximumBytes = P2PInterface.MAX_QUEUE_SIZE_UNLIMITED;
    }
}
