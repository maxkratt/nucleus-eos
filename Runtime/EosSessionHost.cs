#nullable enable annotations
using System;
using System.Threading.Tasks;
using Epic.OnlineServices;
using Nucleus.Connections;
using Nucleus.Integrations.Newfarm;
using Nucleus.Transports;

namespace Nucleus.Integrations.EOS
{
    /// <summary>
    /// Carries a host migration session over an <see cref="EosSockets"/> on behalf of a directory: listening, naming where, connecting to somebody else, and leaving.
    /// </summary>
    /// <remarks>
    /// Noticing the host go, electing who takes over, keeping the world and finding where the session moved to all belong to <see cref="NewfarmHostMigration"/>.
    /// The credential is the hosting user's Product User ID, so no peer needs an address, and every peer in a session must be logged in to the same EOS product.
    /// </remarks>
    public sealed class EosSessionHost : ISessionHost
    {
        /// <inheritdoc/>
        public string AdapterTag => ProductUserIdAdapterTag;

        /// <inheritdoc/>
        /// <remarks>Taken from the logged-in user the first time this is read while hosting, and forgotten once hosting stops.</remarks>
        public string HostedCredential
        {
            get
            {
                if (!IsHosting)
                {
                    _hostedCredential = string.Empty;

                    return string.Empty;
                }

                if (_hostedCredential.Length == 0 && _eosSockets.PlatformProvider?.LocalUserId is { } localUserId)
                    _hostedCredential = localUserId.ToString();

                return _hostedCredential;
            }
        }

        /// <inheritdoc/>
        public bool IsHosting => IsLocalStateConnected(NetworkRole.Server);

        /// <inheritdoc/>
        public bool IsJoined => IsLocalStateConnected(NetworkRole.Client);

        /// <summary>
        /// Renamed to <see cref="IsHosting"/>.
        /// </summary>
        [Obsolete("IsHostingLinkUp was renamed to IsHosting; use IsHosting instead.")]
        public bool IsHostingLinkUp => IsHosting;

        /// <summary>
        /// Renamed to <see cref="IsJoined"/>.
        /// </summary>
        [Obsolete("IsJoinedLinkUp was renamed to IsJoined; use IsJoined instead.")]
        public bool IsJoinedLinkUp => IsJoined;

        /// <summary>
        /// The tag a session carried over EOS is filed under with a directory.
        /// </summary>
        public const string ProductUserIdAdapterTag = "eos-puid";

        /// <summary>
        /// The former name of <see cref="ProductUserIdAdapterTag"/>.
        /// </summary>
        [Obsolete("EosAdapterTag was renamed to ProductUserIdAdapterTag; use ProductUserIdAdapterTag instead.")]
        public const string EosAdapterTag = ProductUserIdAdapterTag;

        /// <summary>
        /// The transport this stands a session up on.
        /// </summary>
        private readonly EosSockets _eosSockets;

        /// <summary>
        /// The Product User ID of the session this peer is hosting, set the first time it is asked for while hosting.
        /// </summary>
        private string _hostedCredential = string.Empty;

        /// <summary>
        /// Creates an adapter over an EOS transport.
        /// </summary>
        /// <param name="eosSockets">The transport carrying the session.</param>
        public EosSessionHost(EosSockets eosSockets)
        {
            _eosSockets = eosSockets;
        }

        /// <inheritdoc/>
        /// <remarks>Empty. Both sockets are driven by the engine's own loop, and the platform is ticked by its provider.</remarks>
        public void Poll() { }

        /// <inheritdoc/>
        /// <remarks>The server opens at once when the platform provider is ready, so the timeout is unused.</remarks>
        public async Task<SessionHostResult> StartHostingAsync(uint timeoutMilliseconds)
        {
            // Without a Product User ID there is no credential to publish, so nobody could join.
            if (_eosSockets.PlatformProvider is not { IsReady: true, LocalUserId: { } })
            {
                EosLog.LogError<EosSessionHost>(_eosSockets.Settings.LogLevel, $"This peer cannot host the session, because [{nameof(EosSockets)}.{nameof(EosSockets.PlatformProvider)}] is not set, not ready, or not logged in.");

                return SessionHostResult.LocalFailure;
            }

            _hostedCredential = string.Empty;

            return await _eosSockets.ConnectAsync(NetworkRole.Server) is ConnectionStateChangeResult.Success ? SessionHostResult.Success : SessionHostResult.LocalFailure;
        }

        /// <inheritdoc/>
        public async Task<SessionHostResult> JoinAsync(string credential, uint timeoutMilliseconds)
        {
            ProductUserId? hostUserId = string.IsNullOrEmpty(credential) ? null : ProductUserId.FromString(credential);

            if (hostUserId is null || !hostUserId.IsValid())
            {
                EosLog.LogError<EosSessionHost>(_eosSockets.Settings.LogLevel, $"[{credential}] is not a Product User ID, so the join was not tried.");

                return SessionHostResult.LocalFailure;
            }

            // Leave any current session or earlier attempt first.
            await LeaveAsync();

            // While this peer's server runs, its client would pair with that server instead of the host it was sent to.
            if (IsHosting)
            {
                EosLog.LogError<EosSessionHost>(_eosSockets.Settings.LogLevel, "A join was asked for while this peer is hosting, so it was not tried.");

                return SessionHostResult.LocalFailure;
            }

            _eosSockets.RemoteUserId = hostUserId;
            _eosSockets.SetNextClientConnectTimeout(timeoutMilliseconds);

            // The connect returns at once with the client Connecting, and the receive pass settles it.
            if (await _eosSockets.ConnectAsync(NetworkRole.Client) is not ConnectionStateChangeResult.Success)
                return SessionHostResult.LocalFailure;

            if (await _eosSockets.GetClientConnectOutcomeAsync())
                return SessionHostResult.Success;

            /* Only a refusal is reported against the host. No answer may be this peer's own network failing, and the directory
             * notices a dead host by its missing heartbeat. */
            return _eosSockets.IsLastConnectRefused ? SessionHostResult.CredentialRefused : SessionHostResult.LocalFailure;
        }

        /// <inheritdoc/>
        public async Task StopHostingAsync()
        {
            _hostedCredential = string.Empty;

            // A transport that has been shut down holds no sockets, and so nothing to stop.
            if (_eosSockets.TryGetLocalConnection(NetworkRole.Server, out Connection _))
                await _eosSockets.DisconnectAsync(NetworkRole.Server);
        }

        /// <inheritdoc/>
        public async Task LeaveAsync()
        {
            if (_eosSockets.TryGetLocalConnection(NetworkRole.Client, out Connection _))
                await _eosSockets.DisconnectAsync(NetworkRole.Client);
        }

        /// <summary>
        /// Returns whether one side of the transport is connected.
        /// </summary>
        /// <param name="networkRole">Which side to ask about.</param>
        /// <returns><see langword="true"/> when that side is connected.</returns>
        private bool IsLocalStateConnected(NetworkRole networkRole) => _eosSockets.TryGetLocalConnection(networkRole, out Connection connection) && connection.LocalState is LocalConnectionState.Connected;
    }
}
