#nullable enable annotations
using System;
using CodeBoost.Logging;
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
    /// The host runs the server half, and players reach it by its Product User ID, which they set as <see cref="HostUserId"/> before connecting a client.
    /// Both halves need <see cref="PlatformProvider"/>. The transport never creates, ticks or logs in to the platform.
    /// Reliable payloads larger than one EOS packet are split and rebuilt by the transport; unreliable ones Nucleus already keeps within <see cref="EosTransportSettings.MaximumTransmissionUnit"/>.
    /// The host's own client pairs with its server in process and never crosses EOS. <see cref="HostUserId"/> is ignored while this peer's server runs, and <see cref="PeerConnectionClosed"/> is never raised for the host's own client.
    /// </remarks>
    public class EosTransport : SocketPairTransport<EosServerSocket, EosClientSocket>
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
        /// Decides whether the server accepts a connection request.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID asking to connect.</param>
        /// <returns><see langword="true"/> to accept the request; <see langword="false"/> to refuse it.</returns>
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
                    _platformProvider.Releasing -= OnPlatformProviderReleasing;

                _platformProvider = value;

                if (_platformProvider is not null)
                    _platformProvider.Releasing += OnPlatformProviderReleasing;
            }
        }

        /// <summary>
        /// The Product User ID of the host a client connects to.
        /// </summary>
        /// <remarks>Read when the client connects; unused by the server.</remarks>
        public ProductUserId? HostUserId;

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
        public ConnectionRequestCheckHandler? ConnectionRequestCheck;

        /// <summary>
        /// The provider behind <see cref="PlatformProvider"/>, held so its <see cref="IEosPlatformProvider.Releasing"/> subscription moves with it.
        /// </summary>
        private IEosPlatformProvider? _platformProvider;

        /// <summary>
        /// Creates a new instance whose maximum transmission unit is the largest packet EOS sends.
        /// </summary>
        /// <remarks>Set here because the sockets size their Connection buffers from it when they initialize, which comes after construction.</remarks>
        public EosTransport() => Configuration.MaximumTransmissionUnit = (ushort)EosTransportSettings.MaximumTransmissionUnit;

        /// <inheritdoc/>
        /// <remarks>An EOS link always crosses a network, so the security checks stay on.</remarks>
        public override bool IsLocalTransport() => false;

        /// <inheritdoc/>
        /// <remarks>The server half refuses connection requests past this many connected and accepted peers.</remarks>
        public override void SetMaximumConnections(uint maximumConnections) => ServerConfiguration.MaximumConnections = maximumConnections;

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
            try
            {
                await ShutdownAsync();
            }
            catch (Exception exception)
            {
                Logger<EosTransport>.LogError($"Shutting the transport down before the EOS platform is released threw [{exception}].");
            }
        }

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
                Logger<EosTransport>.LogError($"A [{nameof(PeerConnectionClosed)}] handler threw [{exception}].");
            }
        }
    }
}
