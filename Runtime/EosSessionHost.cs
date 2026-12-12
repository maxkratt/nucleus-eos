#nullable enable annotations
using System.Threading.Tasks;
using Epic.OnlineServices;
using Nucleus.Connections;
using Nucleus.Integrations.Newfarm;
using Nucleus.Transports;

namespace Nucleus.Integrations.EOS
{
    /// <summary>
    /// Carries a host migration session over an <see cref="EosTransport"/> on behalf of a directory: listening, naming where, connecting to somebody else, and leaving.
    /// </summary>
    /// <remarks>
    /// Noticing the host go, electing who takes over, keeping the world and finding where the session moved to all belong to <see cref="NewfarmHostMigration"/>.
    /// The credential is the hosting user's Product User ID, so no peer needs an address, and every peer in a session must be logged in to the same EOS product.
    /// </remarks>
    public sealed class EosSessionHost : ISessionHost
    {
        /// <inheritdoc/>
        public string AdapterTag => EosAdapterTag;

        /// <inheritdoc/>
        /// <remarks>Taken from the logged-in user the first time this is read while hosting, and forgotten once hosting stops.</remarks>
        public string HostedCredential
        {
            get
            {
                if (!IsHostingLinkUp)
                {
                    _hostedCredential = string.Empty;

                    return string.Empty;
                }

                if (_hostedCredential.Length == 0 && _eosTransport.PlatformProvider?.LocalUserId is { } localUserId)
                    _hostedCredential = localUserId.ToString();

                return _hostedCredential;
            }
        }

        /// <inheritdoc/>
        public bool IsHostingLinkUp => IsLinkUp(Invoker.Server);

        /// <inheritdoc/>
        public bool IsJoinedLinkUp => IsLinkUp(Invoker.Client);

        /// <summary>
        /// The tag a session carried over EOS is filed under with a directory.
        /// </summary>
        public const string EosAdapterTag = "eos-puid";

        /// <summary>
        /// The transport this stands a session up on.
        /// </summary>
        private readonly EosTransport _eosTransport;

        /// <summary>
        /// The Product User ID of the session this peer is hosting, set the first time it is asked for while hosting.
        /// </summary>
        private string _hostedCredential = string.Empty;

        /// <summary>
        /// Creates an adapter over an EOS transport.
        /// </summary>
        /// <param name="eosTransport">The transport carrying the session.</param>
        public EosSessionHost(EosTransport eosTransport)
        {
            _eosTransport = eosTransport;
        }

        /// <inheritdoc/>
        /// <remarks>Empty. Both sockets are driven by the engine's own loop, and the platform is ticked by its provider.</remarks>
        public void Poll() { }

        /// <inheritdoc/>
        /// <remarks>Opening the server is immediate once the platform provider is ready: EOS binds its listeners on the spot.</remarks>
        public async Task<SessionHostResult> StartHostingAsync(uint timeoutMilliseconds)
        {
            // Checked before the server starts, so a peer that cannot say who it is never stands up a session nobody can reach.
            if (_eosTransport.PlatformProvider is not { IsReady: true, LocalUserId: { } })
            {
                EosLog.LogError<EosSessionHost>(_eosTransport.Settings.LogLevel, $"This peer cannot host the session, because [{nameof(EosTransport)}.{nameof(EosTransport.PlatformProvider)}] is not set, not ready, or not logged in.");

                return SessionHostResult.LocalFailure;
            }

            _hostedCredential = string.Empty;

            return await _eosTransport.ConnectAsync(Invoker.Server) is ConnectionStateChangeResult.Success ? SessionHostResult.Success : SessionHostResult.LocalFailure;
        }

        /// <inheritdoc/>
        public async Task<SessionHostResult> JoinAsync(string credential, uint timeoutMilliseconds)
        {
            ProductUserId? hostUserId = string.IsNullOrEmpty(credential) ? null : ProductUserId.FromString(credential);

            if (hostUserId is null || !hostUserId.IsValid())
            {
                EosLog.LogError<EosSessionHost>(_eosTransport.Settings.LogLevel, $"[{credential}] is not a Product User ID, which is this peer's own fault rather than the host's.");

                return SessionHostResult.LocalFailure;
            }

            // Whatever this peer was in is left before another is tried, so a retry never builds on the attempt before it.
            await LeaveAsync();

            // A peer whose server started meanwhile would only pair with itself, which is not the session it was sent to.
            if (IsHostingLinkUp)
            {
                EosLog.LogError<EosSessionHost>(_eosTransport.Settings.LogLevel, "A join was asked for while this peer is hosting, so it was not tried.");

                return SessionHostResult.LocalFailure;
            }

            _eosTransport.HostUserId = hostUserId;
            _eosTransport.SetNextClientConnectTimeout(timeoutMilliseconds);

            // The connect returns at once with the client Connecting, and the receive pass settles it.
            if (await _eosTransport.ConnectAsync(Invoker.Client) is not ConnectionStateChangeResult.Success)
                return SessionHostResult.LocalFailure;

            if (await _eosTransport.GetClientConnectOutcomeTask())
                return SessionHostResult.Success;

            /* The host closing the connect is the one thing a directory should hear: the host is not there, or will not have this peer.
             * A host that never answered is left to the directory, which stops hearing its heartbeat anyway, so a peer whose own line
             * dropped never has a healthy host challenged. */
            return _eosTransport.IsLastConnectRefused ? SessionHostResult.CredentialUnreachable : SessionHostResult.LocalFailure;
        }

        /// <inheritdoc/>
        public async Task StopHostingAsync()
        {
            _hostedCredential = string.Empty;

            // A transport that has been shut down holds no sockets, and so nothing to stop.
            if (_eosTransport.TryGetConnection(Invoker.Server, out Connection _))
                await _eosTransport.DisconnectLocalConnectionAsync(Invoker.Server);
        }

        /// <inheritdoc/>
        public async Task LeaveAsync()
        {
            if (_eosTransport.TryGetConnection(Invoker.Client, out Connection _))
                await _eosTransport.DisconnectLocalConnectionAsync(Invoker.Client);
        }

        /// <summary>
        /// Returns whether one side of the transport is connected.
        /// </summary>
        /// <param name="invoker">Which side to ask about.</param>
        /// <returns><see langword="true"/> when that side is connected.</returns>
        private bool IsLinkUp(Invoker invoker) => _eosTransport.TryGetConnection(invoker, out Connection connection) && connection.LocalState is LocalConnectionState.Connected;
    }
}
