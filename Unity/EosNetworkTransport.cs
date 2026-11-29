#nullable enable annotations
using System.Threading.Tasks;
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
    /// The platform provider and the host's Product User ID are not serializable, so a game sets them on <see cref="EosTransport"/> in code once the transport manager has added it, before connecting.
    /// </remarks>
    [DisallowMultipleComponent]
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
        /// The default value of <see cref="_maximumConnections"/>.
        /// </summary>
        private const uint DefaultMaximumConnections = 16;
        /// <summary>
        /// The default value of <see cref="_connectingTimeoutSeconds"/>.
        /// </summary>
        private const ushort DefaultConnectingTimeoutSeconds = 30;

        /// <inheritdoc/>
        public override async Task<Transport> AddToAsync(CoreManager coreManager)
        {
            EosTransport eosTransport = (EosTransport)await coreManager.TransportManager.AddTransportAsync<EosTransport>();

            eosTransport.Settings.SocketName = _socketName;
            eosTransport.Settings.RelayControl = _relayControl;
            eosTransport.SetMaximumConnections(_maximumConnections);
            eosTransport.Configuration.ConnectingTimeoutSeconds = _connectingTimeoutSeconds;

            return eosTransport;
        }
    }
}
