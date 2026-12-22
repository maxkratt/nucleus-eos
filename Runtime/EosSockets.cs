#nullable enable annotations
using System;
using System.Threading.Tasks;
using Epic.OnlineServices;
using Epic.OnlineServices.P2P;
using Nucleus.Connections;
using Nucleus.Transports;

namespace Nucleus.Integrations.EOS
{
    /// <summary>
    /// A Transport that connects players through Epic Online Services peer-to-peer sockets, with NAT punch-through and Epic's relay as the fallback.
    /// </summary>
    /// <remarks>
    /// The host runs the server half, and players reach it by its Product User ID, which they set as <see cref="RemoteUserId"/> before connecting a client.
    /// Both halves need <see cref="PlatformProvider"/>. The transport never creates, ticks or logs in to the platform.
    /// Reliable payloads larger than one EOS packet are split and rebuilt by the transport; unreliable ones Nucleus already keeps within <see cref="EosTransportSettings.MaximumTransmissionUnit"/>.
    /// The host's own client pairs with its server in process and never crosses EOS. <see cref="RemoteUserId"/> is ignored while this peer's server runs, and <see cref="PeerConnectionClosed"/> is never raised for the host's own client.
    /// </remarks>
    public class EosSockets : SocketPairTransport<EosServerSocket, EosClientSocket>
    {
        /// <summary>
        /// EOS has closed a link, or a client gave up connecting.
        /// </summary>
        /// <remarks>
        /// Raised on the network loop thread just before Nucleus reports the link's Connection disconnected, so the Connection can still be read.
        /// A connect that outlasts Configuration.ConnectingTimeoutSeconds reports <see cref="ConnectionClosedReason.TimedOut"/>.
        /// Disconnects this peer asks for itself, kicks among them, do not raise it.
        /// Handlers may read, but must not shut the transport down. An exception a handler throws is logged.
        /// </remarks>
        public event PeerConnectionClosedHandler? PeerConnectionClosed;
        /// <summary>
        /// Handler for the <see cref="PeerConnectionClosed"/> event.
        /// </summary>
        /// <param name="connection">On a server the remote client's Connection, on a client this client's own Connection, or <see langword="null"/> when the peer never finished connecting.</param>
        /// <param name="remoteUserId">The Product User ID of the peer the link was with.</param>
        /// <param name="connectionClosedReason">Why the link closed.</param>
        public delegate void PeerConnectionClosedHandler(Connection? connection, ProductUserId remoteUserId, ConnectionClosedReason connectionClosedReason);

        /// <summary>
        /// A NAT type query has completed successfully and <see cref="NatType"/> holds its answer.
        /// </summary>
        /// <remarks>
        /// Raised on the thread that ticks the platform, which is the network loop thread.
        /// An exception a handler throws is logged.
        /// </remarks>
        public event NatTypeQueriedHandler? NatTypeQueried;
        /// <summary>
        /// Handler for the <see cref="NatTypeQueried"/> event.
        /// </summary>
        /// <param name="natType">The NAT type EOS found.</param>
        public delegate void NatTypeQueriedHandler(NATType natType);

        /// <summary>
        /// Decides whether the server accepts a connection request.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID asking to connect.</param>
        /// <returns><see langword="true"/> to accept the request; <see langword="false"/> to refuse it.</returns>
        public delegate bool ConnectingClientValidatorHandler(ProductUserId remoteUserId);
        /// <summary>
        /// The former name of <see cref="ConnectingClientValidatorHandler"/>.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID asking to connect.</param>
        /// <returns><see langword="true"/> to accept the request; <see langword="false"/> to refuse it.</returns>
        [Obsolete("ConnectionRequestCheckHandler was renamed to ConnectingClientValidatorHandler; use ConnectingClientValidatorHandler instead.")]
        public delegate bool ConnectionRequestCheckHandler(ProductUserId remoteUserId);

        /// <summary>
        /// Supplies the EOS platform and the logged-in local user to both halves.
        /// </summary>
        /// <remarks>
        /// Read when a half connects.
        /// The transport shuts itself down when the provider raises <see cref="IEosPlatformProvider.Releasing"/>, so it never calls into a released platform.
        /// </remarks>
        public IEosPlatformProvider? PlatformProvider
        {
            get => _platformProvider;
            set
            {
                if (ReferenceEquals(value, _platformProvider))
                    return;

                if (_platformProvider is not null)
                {
                    _platformProvider.BecameReady -= OnPlatformProviderReady;
                    _platformProvider.Releasing -= OnPlatformProviderReleasing;
                }

                _platformProvider = value;
                _p2pInterface = null;
                /* A query in flight on the previous provider's platform would complete into the wrong provider, so its answer is dropped. */
                _isNatTypeQueryInFlight = false;
                NatType = NATType.Unknown;

                if (_platformProvider is null)
                    return;

                _platformProvider.BecameReady += OnPlatformProviderReady;
                _platformProvider.Releasing += OnPlatformProviderReleasing;

                /* A provider that became ready before it was assigned raises nothing to subscribe to, so adopt its platform. */
                if (_platformProvider.IsReady)
                    OnPlatformProviderReady(_platformProvider);
            }
        }

        /// <summary>
        /// The NAT type of this peer's network, as the last successful query found it.
        /// </summary>
        /// <remarks>
        /// <see cref="NATType.Unknown"/> until a query completes, and again once the platform provider raises <see cref="IEosPlatformProvider.Releasing"/>.
        /// The sockets query it when they open their EOS side; <see cref="QueryNatType"/> asks again, and <see cref="NatTypeQueried"/> reports each answer.
        /// </remarks>
        public NATType NatType { get; private set; } = NATType.Unknown;

        /// <summary>
        /// The Product User ID of the host a client connects to.
        /// </summary>
        /// <remarks>
        /// Read when the client connects; unused by the server.
        /// While it is <see langword="null"/>, the client parses <see cref="EosTransportSettings.RemoteUserIdText"/> instead.
        /// </remarks>
        public ProductUserId? RemoteUserId;

        /// <summary>
        /// The former name of <see cref="RemoteUserId"/>.
        /// </summary>
        [Obsolete("HostUserId was renamed to RemoteUserId; use RemoteUserId instead.")]
        public ProductUserId? HostUserId { get => RemoteUserId; set => RemoteUserId = value; }

        /// <summary>
        /// The settings of the transport that Nucleus has no field of its own for.
        /// </summary>
        /// <remarks>Read when a half connects.</remarks>
        public EosTransportSettings Settings = EosTransportSettings.Default;

        /// <summary>
        /// Decides whether the server accepts each connection request, after the capacity check, or <see langword="null"/> to accept every request that fits.
        /// </summary>
        /// <remarks>
        /// Called on the network loop thread, before the EOS connection opens.
        /// Nucleus's own IClientAuthenticator can also refuse a player by Product User ID, since each client Connection's RemoteAddress holds it; this check refuses one earlier, before it takes a connection.
        /// </remarks>
        public ConnectingClientValidatorHandler? ConnectingClientValidator;

        /// <summary>
        /// The former name of <see cref="ConnectingClientValidator"/>.
        /// </summary>
        [Obsolete("ConnectionRequestCheck was renamed to ConnectingClientValidator; use ConnectingClientValidator instead.")]
        public ConnectionRequestCheckHandler? ConnectionRequestCheck
        {
            get => ConnectingClientValidator is null ? null : new ConnectionRequestCheckHandler(ConnectingClientValidator);
            set => ConnectingClientValidator = value is null ? null : new ConnectingClientValidatorHandler(value);
        }

        /// <summary>
        /// True when the client's last connect over EOS ended because the host closed it before it opened.
        /// </summary>
        /// <remarks>False when the transport holds no client socket.</remarks>
        internal bool IsLastConnectRefused => ClientSocket is not null && ClientSocket.IsLastConnectRefused;

        /// <summary>
        /// The provider behind <see cref="PlatformProvider"/>, held so its <see cref="IEosPlatformProvider.Releasing"/> subscription moves with it.
        /// </summary>
        private IEosPlatformProvider? _platformProvider;

        /// <summary>
        /// The P2P interface of the provider's platform, or <see langword="null"/> until the provider is ready and again once it raises <see cref="IEosPlatformProvider.Releasing"/>.
        /// </summary>
        /// <remarks>Taken once when the provider becomes ready, because the wrapper's GetP2PInterface creates a new object on every call, which a debug readout polled every frame would turn into garbage.</remarks>
        private P2PInterface? _p2pInterface;

        /// <summary>
        /// True while a NAT type query has been sent to EOS and has not completed.
        /// </summary>
        /// <remarks>Only one query is in flight at a time. Read and written on the thread that ticks the platform, where EOS raises the completion.</remarks>
        private bool _isNatTypeQueryInFlight;

        /// <summary>
        /// Creates a new instance whose maximum transmission unit is the largest packet EOS sends.
        /// </summary>
        /// <remarks>Set here because the sockets size their Connection buffers from it when they initialize, which comes after construction.</remarks>
        public EosSockets() => Configuration.MaximumTransmissionUnit = (ushort)EosTransportSettings.MaximumTransmissionUnit;

        /// <inheritdoc/>
        /// <remarks>An EOS link always crosses a network, so the security checks stay on.</remarks>
        public override bool IsOfflineTransport() => false;

        /// <inheritdoc/>
        /// <remarks>The server half refuses connection requests past this many connected and accepted peers.</remarks>
        public override void SetMaximumConnections(uint maximumConnections) => ServerConfiguration.MaximumConnections = maximumConnections;

        /// <summary>
        /// Asks EOS for this peer's NAT type, which <see cref="NatType"/> and <see cref="NatTypeQueried"/> report once it answers.
        /// </summary>
        /// <remarks>
        /// Does nothing while <see cref="PlatformProvider"/> is not ready, or while an earlier query has yet to complete.
        /// Call it on the thread that ticks the platform. A failed query is logged as a warning and leaves <see cref="NatType"/> as it was.
        /// </remarks>
        public void QueryNatType()
        {
            if (_isNatTypeQueryInFlight || _p2pInterface is null || _platformProvider is not { IsReady: true })
                return;

            _isNatTypeQueryInFlight = true;

            QueryNATTypeOptions queryNatTypeOptions = new();
            _p2pInterface.QueryNATType(ref queryNatTypeOptions, clientData: null, OnNatTypeQueryCompleted);
        }

        /// <summary>
        /// Gets the path a connection's EOS link takes, direct or relayed.
        /// </summary>
        /// <param name="connection">On a host a remote client's Connection, on a client its own Connection.</param>
        /// <param name="networkConnectionType">The path the link takes, or <see cref="NetworkConnectionType.NoConnection"/> when this returns false.</param>
        /// <returns><see langword="false"/> for the host's own client, which never crosses EOS, and for a connection not yet established.</returns>
        /// <remarks>Call it on the network loop thread, which owns the state it reads.</remarks>
        public bool TryGetNetworkConnectionType(Connection connection, out NetworkConnectionType networkConnectionType)
        {
            if (IsLocalClientConnection(connection))
                return ClientSocket.TryGetNetworkConnectionType(out networkConnectionType);

            return ServerSocket.TryGetNetworkConnectionType(connection, out networkConnectionType);
        }

        /// <summary>
        /// Gets how full EOS's packet queues are.
        /// </summary>
        /// <param name="packetQueueInfo">The queue sizes and packet counts, or the default value when this returns false.</param>
        /// <returns><see langword="true"/> when the platform provider is ready and EOS answered with success.</returns>
        /// <remarks>
        /// The totals cover every peer and socket name of the local user, and are the values EOS has cached rather than a fresh measurement.
        /// Call it on the thread that ticks the platform.
        /// </remarks>
        public bool TryGetPacketQueueInfo(out PacketQueueInfo packetQueueInfo)
        {
            packetQueueInfo = default;

            if (_p2pInterface is null || _platformProvider is not { IsReady: true })
                return false;

            GetPacketQueueInfoOptions getPacketQueueInfoOptions = new();

            return _p2pInterface.GetPacketQueueInfo(ref getPacketQueueInfoOptions, out packetQueueInfo) is Result.Success;
        }

        /// <summary>
        /// Queries the NAT type unless it is already known or a query is in flight.
        /// </summary>
        /// <remarks>Called by the sockets right after their EOS side opens.</remarks>
        internal void QueryNatTypeIfUnknown()
        {
            if (NatType is NATType.Unknown)
                QueryNatType();
        }

        /// <summary>
        /// Gets a task that completes with whether the client's current connect reached Connected.
        /// </summary>
        /// <returns>The connect's outcome, or a completed <see langword="false"/> task when the transport holds no client socket.</returns>
        internal Task<bool> GetClientConnectOutcomeAsync() => ClientSocket is null ? Task.FromResult(false) : ClientSocket.GetConnectOutcomeAsync();

        /// <summary>
        /// Shortens the client's next connect timeout.
        /// </summary>
        /// <param name="timeoutMilliseconds">The longest the next connect may take, used only when shorter than the configured timeout.</param>
        internal void SetNextClientConnectTimeout(uint timeoutMilliseconds) => ClientSocket?.SetNextConnectTimeout(timeoutMilliseconds);

        /// <summary>
        /// Raises <see cref="PeerConnectionClosed"/>, logging rather than throwing what a handler throws.
        /// </summary>
        /// <param name="connection">The link's Connection, or <see langword="null"/> when the peer never finished connecting.</param>
        /// <param name="remoteUserId">The Product User ID of the peer the link was with.</param>
        /// <param name="connectionClosedReason">Why the link closed.</param>
        /// <remarks>Never stringifies <paramref name="remoteUserId"/>, which would call into the native EOS library; the sockets log what they need.</remarks>
        internal void NotifyPeerConnectionClosed(Connection? connection, ProductUserId remoteUserId, ConnectionClosedReason connectionClosedReason)
        {
            try
            {
                PeerConnectionClosed?.Invoke(connection, remoteUserId, connectionClosedReason);
            }
            catch (Exception exception)
            {
                EosLog.LogError<EosSockets>(Settings.LogLevel, $"A [{nameof(PeerConnectionClosed)}] handler threw [{exception}].");
            }
        }

        /// <summary>
        /// Takes the P2P interface of the provider's platform as the provider becomes ready.
        /// </summary>
        /// <param name="eosPlatformProvider">The provider that became ready.</param>
        /// <remarks>Taken again on every BecameReady, since a provider may create a new platform after releasing the old one.</remarks>
        private void OnPlatformProviderReady(IEosPlatformProvider eosPlatformProvider) => _p2pInterface = eosPlatformProvider.PlatformInterface?.GetP2PInterface();

        /// <summary>
        /// Shuts both halves down while the platform still exists, so a later shutdown, such as the CoreManager's own on exit, finds nothing left to close in EOS.
        /// </summary>
        /// <param name="eosPlatformProvider">The provider whose platform is about to be released.</param>
        /// <remarks>
        /// The shutdown's EOS calls all run before its first await, so they finish before the provider releases the platform.
        /// An exception is logged rather than thrown into the provider, which is mid-release.
        /// </remarks>
        private async void OnPlatformProviderReleasing(IEosPlatformProvider eosPlatformProvider)
        {
            /* A query still in flight completes into a released platform, so its answer is dropped. */
            _isNatTypeQueryInFlight = false;
            NatType = NATType.Unknown;
            _p2pInterface = null;

            try
            {
                await DeinitializeAsync();
            }
            catch (Exception exception)
            {
                EosLog.LogError<EosSockets>(Settings.LogLevel, $"Shutting the transport down before the EOS platform is released threw [{exception}].");
            }
        }

        /// <summary>
        /// Records the answer of a NAT type query and raises <see cref="NatTypeQueried"/>, logging rather than throwing what a handler throws.
        /// </summary>
        /// <param name="onQueryNatTypeCompleteInfo">The answer.</param>
        /// <remarks>A completion that arrives when no query is in flight, because the provider released the platform meanwhile, is ignored.</remarks>
        private void OnNatTypeQueryCompleted(ref OnQueryNATTypeCompleteInfo onQueryNatTypeCompleteInfo)
        {
            if (!_isNatTypeQueryInFlight)
                return;

            _isNatTypeQueryInFlight = false;

            if (onQueryNatTypeCompleteInfo.ResultCode is not Result.Success)
            {
                EosLog.LogWarning<EosSockets>(Settings.LogLevel, $"EOS could not query the NAT type: [{onQueryNatTypeCompleteInfo.ResultCode}].");

                return;
            }

            NatType = onQueryNatTypeCompleteInfo.NATType;

            EosLog.LogInformation<EosSockets>(Settings.LogLevel, $"The EOS NAT type is [{NatType}].");

            try
            {
                NatTypeQueried?.Invoke(NatType);
            }
            catch (Exception exception)
            {
                EosLog.LogError<EosSockets>(Settings.LogLevel, $"A [{nameof(NatTypeQueried)}] handler threw [{exception}].");
            }
        }

    }
}
