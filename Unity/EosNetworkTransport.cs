#nullable enable annotations
using System.Threading.Tasks;
using CodeBoost.Logging;
using Epic.OnlineServices.P2P;
using Nucleus.Integrations.Unity.Transports;
using Nucleus.Managers.Core;
using Nucleus.Transports;
using UnityEngine;

namespace Nucleus.Integrations.EOS.Unity
{
    /// <summary>
    /// An Inspector-configurable component that adds an <see cref="EOS.EosTransport"/> to the CoreManager.
    /// </summary>
    /// <remarks>
    /// The platform provider is not serializable, so a game sets it on <see cref="EosTransport"/> in code once the transport manager has added it, before connecting.
    /// The host's Product User ID can be typed here as text, or set in code as <see cref="EOS.EosTransport.HostUserId"/>.
    /// </remarks>
    [DisallowMultipleComponent]
    [HelpURL("https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md#3-the-transport")]
    public class EosNetworkTransport : NetworkTransport
    {
        /// <summary>
        /// The transport this component added, or <see langword="null"/> before the transport manager has added it.
        /// </summary>
        public EosTransport? EosTransport => Transport as EosTransport;

        /// <summary>
        /// The EOS socket name both peers must share: alphanumeric, at most <see cref="EosTransportSettings.MaximumSocketNameLength"/> characters.
        /// </summary>
        [SerializeField]
        [Tooltip("The EOS socket name the host and its players must share: letters and digits, at most 24 characters.")]
        private string _socketName = EosTransportSettings.DefaultSocketName;
        /// <summary>
        /// Whether Epic's relay servers may or must carry the connection; the host and its players must agree.
        /// </summary>
        [SerializeField]
        [Tooltip("Whether Epic's relays may or must carry the connection. The host and its players must use the same value.")]
        private RelayControl _relayControl = RelayControl.AllowRelays;
        /// <summary>
        /// How many clients the server accepts.
        /// </summary>
        [SerializeField]
        [Tooltip("How many clients the server accepts.")]
        private uint _maximumConnections = DefaultMaximumConnections;
        /// <summary>
        /// Seconds a client waits for the host to answer its connect before giving up.
        /// </summary>
        /// <remarks>
        /// Carried to Configuration.ConnectingTimeoutSeconds. Zero falls back to Configuration.ConnectedTimeoutSeconds.
        /// The default is longer than other transports use because EOS's own messaging connection has taken several seconds to come up after login, and the host's answer waits on it.
        /// </remarks>
        [SerializeField]
        [Tooltip("Seconds a client waits for the host to answer its connect before giving up. EOS can take several seconds to start signalling after login.")]
        private ushort _connectingTimeoutSeconds = DefaultConnectingTimeoutSeconds;
        /// <summary>
        /// The most bytes EOS's incoming packet queue may hold.
        /// <see cref="EosTransportSettings.UnsetPacketQueueMaximumBytes"/> removes the limit.
        /// </summary>
        /// <remarks>Carried to <see cref="EosTransportSettings.IncomingPacketQueueMaximumBytes"/>.</remarks>
        [SerializeField]
        [Tooltip("The most bytes EOS may hold of packets received but not yet read. 0 means unlimited.")]
        private ulong _incomingPacketQueueMaximumBytes = EosTransportSettings.UnsetPacketQueueMaximumBytes;
        /// <summary>
        /// The most bytes EOS's outgoing packet queue may hold.
        /// <see cref="EosTransportSettings.UnsetPacketQueueMaximumBytes"/> removes the limit.
        /// </summary>
        /// <remarks>
        /// Carried to <see cref="EosTransportSettings.OutgoingPacketQueueMaximumBytes"/>.
        /// A reliable send that does not fit closes that peer's connection, so a cap smaller than the largest burst the game sends drops players.
        /// </remarks>
        [SerializeField]
        [Tooltip("The most bytes EOS may hold of packets waiting to be sent. 0 means unlimited. A reliable send that does not fit closes that player's connection.")]
        private ulong _outgoingPacketQueueMaximumBytes = EosTransportSettings.UnsetPacketQueueMaximumBytes;
        /// <summary>
        /// The Product User ID of the host this peer's client joins, as text, or empty to set <see cref="EOS.EosTransport.HostUserId"/> in code.
        /// </summary>
        /// <remarks>Carried to <see cref="EosTransportSettings.HostUserIdText"/>. A host set in code wins, and a peer running its own server ignores both.</remarks>
        [SerializeField]
        [Tooltip("The Product User ID of the host a player joins. Leave empty to set it in code. A host ignores it.")]
        private string _hostUserIdText = string.Empty;
        /// <summary>
        /// The most detailed messages the transport logs.
        /// </summary>
        /// <remarks>Carried to <see cref="EosTransportSettings.LogLevel"/>. The game-wide CodeBoost logging level still applies on top.</remarks>
        [SerializeField]
        [Tooltip("The most detailed messages this transport logs. Information logs everything, Disabled logs nothing. The game-wide log level still applies.")]
        private LoggerLevel _logLevel = LoggerLevel.Information;

        /// <summary>
        /// The default value of <see cref="_maximumConnections"/>.
        /// </summary>
        private const uint DefaultMaximumConnections = 16;
        /// <summary>
        /// The default value of <see cref="_connectingTimeoutSeconds"/>.
        /// </summary>
        private const ushort DefaultConnectingTimeoutSeconds = 30;

        /// <inheritdoc/>
        public override async Task<Transport> AddTransportAsync(CoreManager coreManager)
        {
            EosTransport eosTransport = (EosTransport)await coreManager.TransportManager.AddTransportAsync<EosTransport>();

            eosTransport.Settings.SocketName = _socketName;
            eosTransport.Settings.RelayControl = _relayControl;
            eosTransport.Settings.IncomingPacketQueueMaximumBytes = _incomingPacketQueueMaximumBytes;
            eosTransport.Settings.OutgoingPacketQueueMaximumBytes = _outgoingPacketQueueMaximumBytes;
            eosTransport.Settings.HostUserIdText = _hostUserIdText;
            eosTransport.Settings.LogLevel = _logLevel;
            eosTransport.SetMaximumConnections(_maximumConnections);
            eosTransport.Configuration.ConnectingTimeoutSeconds = _connectingTimeoutSeconds;

            return eosTransport;
        }
    }
}
