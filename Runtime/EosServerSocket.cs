#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using CodeBoost.CodeAnalysis;
using CodeBoost.Logging;
using CodeBoost.Performance;
using Epic.OnlineServices;
using Epic.OnlineServices.P2P;
using Nucleus.Connections;
using Nucleus.Packets;
using Nucleus.Transports;
using Nucleus.Transports.Sockets;

namespace Nucleus.Integrations.EOS
{
    /// <summary>
    /// The host's side of an <see cref="EosTransport"/>. Listens for connection requests on the socket name, accepts or refuses each, and gives every connected player a Nucleus Connection.
    /// </summary>
    /// <remarks>
    /// Every EOS notification is queued by <see cref="EosP2PSocket"/> during the platform's Tick and applied in <see cref="ReceivePackets"/>, on the network loop thread, so engine events are only ever raised there.
    /// </remarks>
    public class EosServerSocket : CommonSocket
    {
        /// <inheritdoc/>
        public override bool IsServer { get; protected set; } = true;

        /// <inheritdoc/>
        public override bool IsEmulated { get; protected set; } = false;

        /// <summary>
        /// True while the server is listening for connection requests.
        /// </summary>
        internal bool IsListening => State is LocalConnectionState.Connected;

        /// <summary>
        /// Assigns the per-socket ids remote clients are known by.
        /// </summary>
        /// <remarks>Swept once a frame through <see cref="SweepIdPools"/>, so it runs no timer of its own.</remarks>
        [PoolResettableMember]
        private readonly DelayedUIntPool _idBySocketPool = new(isOwnTimerEnabled: false);

        /// <summary>
        /// The EOS side of this socket.
        /// </summary>
        [PoolResettableMember]
        private readonly EosP2PSocket _p2pSocket = new();

        /// <summary>
        /// Maps each connected peer's Product User ID onto the Connection the engine knows it as.
        /// </summary>
        /// <remarks>Held, not owned: the engine returns each Connection to its pool, so this is cleared and never drained.</remarks>
        [PoolResettableMember]
        private readonly Dictionary<ProductUserId, Connection> _connectionsByRemoteUserId = new();

        /// <summary>
        /// The reverse, from each connected peer's Connection.IdBySocket to its Product User ID.
        /// </summary>
        /// <remarks>
        /// Keyed by the per-socket id rather than by Connection.Id, which the engine sets only once it has registered the peer, after this map must already answer.
        /// Changed only in step with <see cref="_connectionsByRemoteUserId"/>.
        /// </remarks>
        [PoolResettableMember]
        private readonly Dictionary<uint, ProductUserId> _remoteUserIdsByIdBySocket = new();

        /// <summary>
        /// The path each connected peer's EOS connection takes, keyed like <see cref="_connectionsByRemoteUserId"/>.
        /// </summary>
        /// <remarks>Set when a peer's connection opens or is restored, and removed in step with <see cref="_connectionsByRemoteUserId"/>. The host's own client never crosses EOS and has no entry.</remarks>
        [PoolResettableMember]
        private readonly Dictionary<ProductUserId, NetworkConnectionType> _networkConnectionTypesByRemoteUserId = new();

        /// <summary>
        /// The peers whose connection request this server accepted and whose connection has not opened yet.
        /// </summary>
        /// <remarks>Counted against ServerConfiguration.MaximumConnections, so accepted requests cannot overfill the server.</remarks>
        [PoolResettableMember]
        private readonly HashSet<ProductUserId> _acceptedRemoteUserIds = new();

        /// <summary>
        /// The kicked peers whose EOS connection is held open so the kick's reason can still arrive, each with the <see cref="Stopwatch"/> timestamp at which it is closed regardless.
        /// </summary>
        /// <remarks>
        /// The engine has already been told these peers are gone, so nothing more is sent to them and what they send is dropped.
        /// Each closes when the peer closes it, which a kicked client does once it has read the reason, or at its deadline.
        /// </remarks>
        [PoolResettableMember]
        private readonly Dictionary<ProductUserId, long> _closeDeadlineTimestampsByKickedRemoteUserId = new();

        /// <summary>
        /// The connection closed notifications of the current receive pass, held until its packets have been read.
        /// </summary>
        /// <remarks>Held so the last messages a departing peer sent reach the game before the engine is told it has gone.</remarks>
        [PoolResettableMember]
        private readonly List<EosP2PSocket.PeerEvent> _closedPeerEvents = new();

        /// <summary>
        /// The kicked peers whose deadline the current receive pass found passed.
        /// </summary>
        /// <remarks>Reused so the sweep creates no list of its own; only ever filled and emptied inside one pass.</remarks>
        [PoolResettableMember]
        private readonly List<ProductUserId> _expiredKickedRemoteUserIds = new();

        /// <summary>
        /// The Connection of this peer's own client paired in process, or <see langword="null"/> while it is not paired.
        /// </summary>
        /// <remarks>Borrowed from the client socket, which alone returns it to its pool, so it is released rather than pooled.</remarks>
        [PoolResettableMember]
        private Connection? _loopbackConnection;

        /// <summary>
        /// The socket id this peer's own client was admitted with, or <see cref="Connection.UnsetId"/> while it is not paired.
        /// </summary>
        /// <remarks>Kept apart, because its Connection is the client socket's, which was not initialized with it.</remarks>
        [PoolResettableMember]
        private uint _loopbackIdBySocket = Connection.UnsetId;

        /// <summary>
        /// The most detailed messages the transport logs, read from the transport's settings.
        /// </summary>
        /// <remarks>Read at each log site rather than kept, so a change to the settings applies at once; logs are cold paths.</remarks>
        private LoggerLevel _logLevel => ((EosTransport)Transport).Settings.LogLevel;

        /// <summary>
        /// How long a kicked peer's EOS connection is held open for the kick's reason to arrive, in seconds.
        /// </summary>
        /// <remarks>EOS reports neither delivery nor an acknowledgment, so this is a fixed allowance for a relayed round trip rather than a measured one.</remarks>
        private const long KickCloseDelaySeconds = 3;

        /// <inheritdoc/>
        public override void Initialize(Transport transport)
        {
            base.Initialize(transport);

            InitializeConnection();

            LocalConnectionStateChanged += OnLocalConnectionStateChanged;

            _idBySocketPool.OnRent();
            _idBySocketPool.Initialize(firstRentedValue: Connection.UnsetId + 1);
        }

        /// <summary>
        /// Pairs this peer's own client with the running server, adopting the client socket's Connection as its roster entry.
        /// </summary>
        /// <param name="localUserId">This peer's Product User ID, which is the paired client's address.</param>
        /// <returns><see langword="true"/> when the engine admitted the client.</returns>
        /// <remarks>
        /// The server sees its own client arrive as any other, so authentication and spawning treat it alike. It skips the connection cap and <see cref="EosTransport.ConnectionRequestCheck"/>, since it never crosses EOS.
        /// The pairing is recorded before the engine hears of the client, because admitting it runs its authentication synchronously, and the reply that admits it is sent from there.
        /// </remarks>
        internal bool TryPairLoopbackClient(ProductUserId localUserId)
        {
            if (!_idBySocketPool.EnsureRent(out uint idBySocket))
            {
                EosLog.LogWarning<EosServerSocket>(_logLevel, "The host's own client was refused: the server has no socket id to give it.");

                return false;
            }

            Connection connection = ((EosTransport)Transport).ClientSocket.Connection;
            connection.SetRemoteAddress(localUserId.ToString());

            _loopbackConnection = connection;
            _loopbackIdBySocket = idBySocket;

            ConnectionStateChangeResult connectionStateChangeResult = TransportManager.SetRemoteConnectionStateAsConnected(idBySocket, connection);

            if (connectionStateChangeResult is ConnectionStateChangeResult.Success)
                return true;

            EosLog.LogError<EosServerSocket>(_logLevel, $"The host's own client could not be registered: [{connectionStateChangeResult}].");

            _loopbackConnection = null;
            _loopbackIdBySocket = Connection.UnsetId;
            _idBySocketPool.ReturnUnsafe(idBySocket);

            /* Borrowed from the client socket, which alone returns it to the pool, so it is released rather than pooled. */
            connection.ReleaseServerRole();

            return false;
        }

        /// <summary>
        /// Tells the engine this peer's own client has left the server, if it was paired.
        /// </summary>
        /// <remarks>Called while the client link's Connection still names its roster entry, before the client socket walks its link down. Never raises <see cref="EosTransport.PeerConnectionClosed"/>.</remarks>
        internal void UnpairLoopbackClient()
        {
            if (_loopbackConnection is null)
                return;

            Connection connection = _loopbackConnection;
            uint idBySocket = _loopbackIdBySocket;

            _loopbackConnection = null;
            _loopbackIdBySocket = Connection.UnsetId;

            ClearCollection(IncomingPackets);
            _idBySocketPool.Return(idBySocket, canCheckDelayedValues: false);

            SetRemoteConnectionStateAsDisconnected(connection);
        }

        /// <summary>
        /// Takes a packet this peer's own client sent, for the next receive, as a packet from its roster entry.
        /// </summary>
        /// <param name="outgoingPacket">The client's packet. Its payload is copied, so the caller hands it back to the engine.</param>
        /// <returns><see langword="true"/> when the client is paired and the packet was taken.</returns>
        internal bool TryEnqueueLoopbackPacket(OutgoingPacket outgoingPacket)
        {
            if (_loopbackConnection is null)
                return false;

            IncomingPackets.Enqueue(new(CopyIntoOwnedPayload(outgoingPacket.Payload, out _), outgoingPacket.Channel, _loopbackConnection));

            return true;
        }

        /// <summary>
        /// Gets the path a connected peer's EOS connection takes.
        /// </summary>
        /// <param name="connection">The Connection of a remote client of this server.</param>
        /// <param name="networkConnectionType">The path the connection takes, or <see cref="NetworkConnectionType.NoConnection"/> when this returns false.</param>
        /// <returns><see langword="false"/> for the host's own client, which never crosses EOS, and for a Connection this server holds no established link for.</returns>
        internal bool TryGetNetworkConnectionType(Connection connection, out NetworkConnectionType networkConnectionType)
        {
            if (connection is not null && !ReferenceEquals(connection, _loopbackConnection) && _remoteUserIdsByIdBySocket.TryGetValue(connection.IdBySocket, out ProductUserId remoteUserId))
                return _networkConnectionTypesByRemoteUserId.TryGetValue(remoteUserId, out networkConnectionType);

            networkConnectionType = NetworkConnectionType.NoConnection;

            return false;
        }

        /// <summary>
        /// Rents a fresh Connection for this socket unless the server is running.
        /// </summary>
        /// <remarks>A pure client attributes inbound packets to this socket's Connection, so a new client link needs it clean too; a running server keeps its own, which still describes the server.</remarks>
        internal void RecycleConnectionUnlessListening()
        {
            if (!IsListening)
                RecycleConnection();
        }

        /// <summary>
        /// Starts listening for connection requests on the socket name.
        /// </summary>
        /// <returns>The result of the state change.</returns>
        /// <remarks>The platform provider must already be ready: the engine does not pump a server socket until it is connected, so a server cannot wait for the login the way a client does.</remarks>
        protected override Task<ConnectionStateChangeResult> ConnectAsync()
        {
            if (State is not LocalConnectionState.Disconnected)
                return GetResultTask(ConnectionStateChangeResult.AlreadyInState);

            EosTransport eosTransport = (EosTransport)Transport;

            if (eosTransport.PlatformProvider is not { IsReady: true, PlatformInterface: { } platformInterface, LocalUserId: { } localUserId })
            {
                EosLog.LogError<EosServerSocket>(_logLevel, $"The [{nameof(EosTransport)}.{nameof(EosTransport.PlatformProvider)}] must be set and ready before the server starts.");

                return GetResultTask(ConnectionStateChangeResult.UnspecifiedError);
            }

            EosClientSocket clientSocket = eosTransport.ClientSocket;

            if (clientSocket.State is not LocalConnectionState.Disconnected)
            {
                EosLog.LogInformation<EosServerSocket>(_logLevel, "Leaving the current host before starting the server, since both would drain the same EOS receive queue.");

                clientSocket.Stop();
            }

            RecycleConnection();

            if (!_p2pSocket.TryOpen(platformInterface, localUserId, eosTransport.Settings, isListeningForConnectionRequests: true))
                return GetResultTask(ConnectionStateChangeResult.UnspecifiedError);

            eosTransport.QueryNatTypeIfUnknown();

            if (!TryDriveLocalStateTo(Invoker.Server, LocalConnectionState.Connected))
            {
                _p2pSocket.Close();
                TransportManager.ChangeLocalConnectionState(Invoker.Server, LocalConnectionState.Disconnected, Connection);

                return GetResultTask(ConnectionStateChangeResult.UnspecifiedError);
            }

            return GetResultTask(ConnectionStateChangeResult.Success);
        }

        /// <summary>
        /// Stops listening, clears every peer's packet queue, closes every connection, and reports every client gone before walking this socket down.
        /// </summary>
        /// <returns>The result of the state change.</returns>
        protected override Task<ConnectionStateChangeResult> DisconnectAsync()
        {
            if (State is LocalConnectionState.Disconnected)
                return GetResultTask(ConnectionStateChangeResult.AlreadyInState);

            /* A host's own client loses its server with it, as it would over a socket. */
            if (_loopbackConnection is not null)
                ((EosTransport)Transport).ClientSocket.TryStopLoopback();

            foreach (ProductUserId remoteUserId in _connectionsByRemoteUserId.Keys)
                _p2pSocket.CloseConnection(remoteUserId);

            foreach (ProductUserId remoteUserId in _acceptedRemoteUserIds)
                _p2pSocket.CloseConnection(remoteUserId);

            foreach (ProductUserId remoteUserId in _closeDeadlineTimestampsByKickedRemoteUserId.Keys)
                _p2pSocket.CloseConnection(remoteUserId);

            _p2pSocket.Close();
            _acceptedRemoteUserIds.Clear();
            _closeDeadlineTimestampsByKickedRemoteUserId.Clear();

            DisconnectRemoteClients();

            /* A departure handler that shut the transport down has returned this socket, which walked it down already. */
            if (TransportManager is null)
                return GetResultTask(ConnectionStateChangeResult.Success);

            return GetResultTask(TryDriveLocalStateTo(Invoker.Server, LocalConnectionState.Disconnected) ? ConnectionStateChangeResult.Success : ConnectionStateChangeResult.UnspecifiedError);
        }

        /// <inheritdoc/>
        protected override Task<ConnectionStateChangeResult> DisconnectRemoteClientAsync(Connection connection)
        {
            if (State is not LocalConnectionState.Connected)
                return GetResultTask(ConnectionStateChangeResult.InvalidSocketState);

            if (connection is not null && ReferenceEquals(connection, _loopbackConnection))
            {
                DropLoopbackClient();

                return GetResultTask(ConnectionStateChangeResult.Success);
            }

            if (connection is null || !_remoteUserIdsByIdBySocket.TryGetValue(connection.IdBySocket, out ProductUserId remoteUserId))
                return GetResultTask(ConnectionStateChangeResult.InvalidConnection);

            _p2pSocket.CloseConnection(remoteUserId);
            NotifyDisconnected(connection, remoteUserId);

            return GetResultTask(ConnectionStateChangeResult.Success);
        }

        /// <inheritdoc/>
        /// <remarks>
        /// EOS cannot tell when reliable data has arrived, and closing a connection discards what is still queued, so the engine is told the peer has gone at once while its EOS connection stays open.
        /// It closes when the kicked client closes it after reading the reason, or after <see cref="KickCloseDelaySeconds"/>.
        /// </remarks>
        protected override Task<ConnectionStateChangeResult> DisconnectRemoteClientAfterDeliveryAsync(Connection connection)
        {
            if (State is not LocalConnectionState.Connected)
                return GetResultTask(ConnectionStateChangeResult.InvalidSocketState);

            if (connection is not null && ReferenceEquals(connection, _loopbackConnection))
            {
                DropLoopbackClient();

                return GetResultTask(ConnectionStateChangeResult.Success);
            }

            if (connection is null || !_remoteUserIdsByIdBySocket.TryGetValue(connection.IdBySocket, out ProductUserId remoteUserId))
                return GetResultTask(ConnectionStateChangeResult.InvalidConnection);

            _closeDeadlineTimestampsByKickedRemoteUserId[remoteUserId] = Stopwatch.GetTimestamp() + KickCloseDelaySeconds * Stopwatch.Frequency;
            NotifyDisconnected(connection, remoteUserId);

            return GetResultTask(ConnectionStateChangeResult.Success);
        }

        /// <inheritdoc/>
        /// <remarks>A reliable payload that failed part way closes the peer's connection, because the peer would otherwise join its first pieces to the next payload.</remarks>
        protected override void SendPacket(OutgoingPacket outgoingPacket)
        {
            /* Checked before the id lookup: the borrowed Connection's IdBySocket can collide with a remote peer's. */
            if (State is LocalConnectionState.Connected && _loopbackConnection is not null && ReferenceEquals(outgoingPacket.Receiver, _loopbackConnection))
            {
                ((EosTransport)Transport).ClientSocket.EnqueueLoopbackPacket(new(CopyIntoOwnedPayload(outgoingPacket.Payload, out _), outgoingPacket.Channel, Connection));
                Managers.Transports.TransportManager.PacketOffloaded(outgoingPacket);

                return;
            }

            if (State is not LocalConnectionState.Connected || outgoingPacket.Receiver is null || !_remoteUserIdsByIdBySocket.TryGetValue(outgoingPacket.Receiver.IdBySocket, out ProductUserId remoteUserId))
            {
                Managers.Transports.TransportManager.PacketFailed(outgoingPacket);

                return;
            }

            if (_p2pSocket.TrySendPacket(remoteUserId, outgoingPacket.Channel, outgoingPacket.Payload, out bool isReliableStreamBroken))
            {
                Managers.Transports.TransportManager.PacketOffloaded(outgoingPacket);

                return;
            }

            Managers.Transports.TransportManager.PacketFailed(outgoingPacket);

            if (isReliableStreamBroken)
            {
                EosLog.LogError<EosServerSocket>(_logLevel, $"A reliable payload to [{remoteUserId}] failed part way. Closing its connection.");
                _p2pSocket.CloseConnectionAndReport(remoteUserId, ConnectionClosedReason.ConnectionFailed);
            }
        }

        /// <inheritdoc/>
        /// <remarks>
        /// Connection notifications are applied first, so a peer that has just connected has its first packets read in the same pass.
        /// Closures wait until the packets are read, so a departing peer's last messages reach the game before the engine is told it has gone.
        /// </remarks>
        protected override void ReceivePackets(ref List<IncomingPacket> receivedPackets)
        {
            /* A handler that shuts the transport down returns this socket, whose OnReturn empties every queue and closes the EOS side, so each loop below simply ends. */
            while (_p2pSocket.TryDequeuePeerEvent(out EosP2PSocket.PeerEvent peerEvent))
            {
                /* Notifications from a socket that is not the peer's current session, such as the link a previous session left behind or another feature's socket, are not this transport's. */
                if (peerEvent.Kind is not EosP2PSocket.PeerEventKind.ConnectionRequested && !IsCurrentSessionEvent(peerEvent))
                    continue;

                switch (peerEvent.Kind)
                {
                    case EosP2PSocket.PeerEventKind.ConnectionRequested:
                        HandleConnectionRequest(peerEvent.RemoteUserId, peerEvent.SocketName);
                        break;
                    case EosP2PSocket.PeerEventKind.ConnectionEstablished:
                        NotifyConnected(peerEvent.RemoteUserId, peerEvent.NetworkConnectionType);
                        break;
                    case EosP2PSocket.PeerEventKind.ConnectionReestablished:
                        NotifyReestablished(peerEvent.RemoteUserId, peerEvent.NetworkConnectionType);
                        break;
                    case EosP2PSocket.PeerEventKind.ConnectionInterrupted:
                        EosLog.LogWarning<EosServerSocket>(_logLevel, $"The EOS connection with [{peerEvent.RemoteUserId}] was interrupted; EOS is trying to restore it.");
                        break;
                    case EosP2PSocket.PeerEventKind.ConnectionClosed:
                        _closedPeerEvents.Add(peerEvent);
                        break;
                    default:
                        break;
                }
            }

            /* Packets this peer's own client handed over in process, still delivered after it dropped the pairing. */
            while (IncomingPackets.TryDequeue(out IncomingPacket incomingPacket))
                receivedPackets.Add(incomingPacket);

            while (_p2pSocket.TryReceivePacket(out ProductUserId remoteUserId, out Channel channel, out ArraySegment<byte> payload))
            {
                if (_connectionsByRemoteUserId.TryGetValue(remoteUserId, out Connection connection))
                    receivedPackets.Add(new(payload, channel, connection));
                else
                    TrackedArrayPool<byte>.Return(payload.Array!, clearArray: false);
            }

            /* An index loop, because a handler that shuts the transport down empties this list through OnReturn, which would break a foreach. */
            for (int i = 0; i < _closedPeerEvents.Count; i++)
            {
                if (TransportManager is null)
                    break;

                /* Checked again: a request handled earlier in this pass may have made a new session the peer's current one. */
                if (IsCurrentSessionEvent(_closedPeerEvents[i]))
                    HandleConnectionClosed(_closedPeerEvents[i].RemoteUserId, _closedPeerEvents[i].ConnectionClosedReason);
            }

            _closedPeerEvents.Clear();

            /* The deadline is the absence of an edge, so no callback can report it; this pass already runs every frame, and the check costs nothing while no peer is kicked. */
            if (_closeDeadlineTimestampsByKickedRemoteUserId.Count > 0 && TransportManager is not null)
                CloseExpiredKickedPeers();
        }

        /// <inheritdoc/>
        protected override void SweepIdPools() => _idBySocketPool.Sweep();

        /// <summary>
        /// Tells whether a notification concerns the peer's current session.
        /// </summary>
        /// <param name="peerEvent">The notification.</param>
        /// <returns>True when it came on the peer's current socket, or is a closure with no socket name, which only this transport's own reports can be.</returns>
        private bool IsCurrentSessionEvent(EosP2PSocket.PeerEvent peerEvent) =>
            (peerEvent.Kind is EosP2PSocket.PeerEventKind.ConnectionClosed && peerEvent.SocketName is null) || _p2pSocket.IsCurrentSocket(peerEvent.RemoteUserId, peerEvent.SocketName);

        /// <summary>
        /// Accepts a connection request made on a client session socket, or refuses it when the server is full or <see cref="EosTransport.ConnectionRequestCheck"/> says no.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID asking to connect.</param>
        /// <param name="socketName">The socket name the request came on.</param>
        /// <remarks>
        /// A request on a name that is not a session of the transport's socket name belongs to something else using EOS, and is left alone.
        /// A request from a user this server already holds, on a new session socket, means the user left and came back: the old link is closed (see <see cref="ReplacePreviousSession"/>) and the request refused, and the client asks again on a fresh socket.
        /// EOS carries every socket with a user over one peer connection; a new socket accepted while the old peer connection was still held came up with EOS dropping each of its packets as an unknown socket mapping, while one accepted after EOS forgot the user works as a first join.
        /// A request from a kicked peer whose connection is still held open is refused, so its client hears of it and can ask again once that connection has closed.
        /// </remarks>
        private void HandleConnectionRequest(ProductUserId remoteUserId, string? socketName)
        {
            if (!_p2pSocket.IsSessionSocketName(socketName))
                return;

            if (_closeDeadlineTimestampsByKickedRemoteUserId.ContainsKey(remoteUserId))
            {
                _p2pSocket.RefuseConnection(remoteUserId, socketName!);

                return;
            }

            if (_connectionsByRemoteUserId.ContainsKey(remoteUserId) || _acceptedRemoteUserIds.Contains(remoteUserId))
            {
                /* The same session asking again. */
                if (_p2pSocket.IsCurrentSocket(remoteUserId, socketName))
                    return;

                /* The new request is refused too, so EOS forgets the user entirely; the client asks again on a fresh socket and is accepted as a first join. See ReplacePreviousSession. */
                if (ReplacePreviousSession(remoteUserId))
                    _p2pSocket.RefuseConnection(remoteUserId, socketName!);

                return;
            }

            uint maximumConnections = Transport.ServerConfiguration.MaximumConnections;

            if (maximumConnections is not ServerConfiguration.UnsetMaximumConnections && (uint)(_connectionsByRemoteUserId.Count + _acceptedRemoteUserIds.Count + (_loopbackConnection is null ? 0 : 1)) >= maximumConnections)
            {
                EosLog.LogInformation<EosServerSocket>(_logLevel, $"Refused a connection request from [{remoteUserId}] because the server already holds [{maximumConnections}] connections.");
                _p2pSocket.RefuseConnection(remoteUserId, socketName!);

                return;
            }

            if (((EosTransport)Transport).ConnectionRequestCheck is { } connectionRequestCheck && !connectionRequestCheck(remoteUserId))
            {
                EosLog.LogInformation<EosServerSocket>(_logLevel, $"Refused a connection request from [{remoteUserId}] because [{nameof(EosTransport)}.{nameof(EosTransport.ConnectionRequestCheck)}] declined it.");
                _p2pSocket.RefuseConnection(remoteUserId, socketName!);

                return;
            }

            if (_p2pSocket.TryAcceptConnection(remoteUserId, socketName!))
                _acceptedRemoteUserIds.Add(remoteUserId);
        }

        /// <summary>
        /// Closes the link a user's previous session left behind and reports that session gone, so its next session can be accepted.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the user.</param>
        /// <returns><see langword="true"/> when the request can go on to be accepted; false when a handler shut the transport down or stopped the server.</returns>
        /// <remarks>
        /// A client that quits, even cleanly, reaches the host as an interruption that EOS holds for 30 seconds, so a player who comes straight back finds the host still holding the old session.
        /// The previous session is reported as closed by the peer.
        /// EOS's own report of the old link closing comes from a socket that is no longer the user's current one, so the receive pass ignores it.
        /// </remarks>
        private bool ReplacePreviousSession(ProductUserId remoteUserId)
        {
            EosLog.LogInformation<EosServerSocket>(_logLevel, $"The peer [{remoteUserId}] asked to connect from a new session, so it left and came back. Closing its previous session.");

            _p2pSocket.CloseConnection(remoteUserId);
            _p2pSocket.ReleaseClosedPeer(remoteUserId);

            if (_acceptedRemoteUserIds.Remove(remoteUserId))
            {
                ((EosTransport)Transport).NotifyPeerConnectionClosed(connection: null, remoteUserId, ConnectionClosedReason.ClosedByPeer);
            }
            else if (_connectionsByRemoteUserId.TryGetValue(remoteUserId, out Connection connection))
            {
                ((EosTransport)Transport).NotifyPeerConnectionClosed(connection, remoteUserId, ConnectionClosedReason.ClosedByPeer);

                /* As in HandleConnectionClosed: a handler may have shut the transport down or released the peer itself. */
                if (TransportManager is not null && _connectionsByRemoteUserId.TryGetValue(remoteUserId, out Connection currentConnection) && currentConnection == connection)
                    NotifyDisconnected(connection, remoteUserId);
            }

            /* A handler may have returned this socket, or stopped the server. */
            return TransportManager is not null && State is LocalConnectionState.Connected;
        }

        /// <summary>
        /// Registers a peer whose accepted connection has opened.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <param name="networkConnectionType">The path the connection takes.</param>
        private void NotifyConnected(ProductUserId remoteUserId, NetworkConnectionType networkConnectionType)
        {
            if (!_acceptedRemoteUserIds.Remove(remoteUserId))
                return;

            EosLog.LogInformation<EosServerSocket>(_logLevel, $"The EOS connection with [{remoteUserId}] opened over a [{networkConnectionType}] path.");

            TryRegisterConnection(remoteUserId, networkConnectionType);
        }

        /// <summary>
        /// Gives a peer whose EOS link is open a new Connection and registers it with the engine.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer, an object the maps may keep.</param>
        /// <param name="networkConnectionType">The path the link takes.</param>
        /// <returns><see langword="true"/> when the engine registered the peer; false after logging why and closing its EOS link.</returns>
        /// <remarks>The peer is mapped before it is registered, so the engine's connect handlers can already send to it.</remarks>
        private bool TryRegisterConnection(ProductUserId remoteUserId, NetworkConnectionType networkConnectionType)
        {
            if (!_idBySocketPool.EnsureRent(out uint idBySocket))
            {
                EosLog.LogError<EosServerSocket>(_logLevel, $"No id could be rented for [{remoteUserId}]. Closing its connection.");
                _p2pSocket.CloseConnection(remoteUserId);

                return false;
            }

            Connection connection = ResettableObjectPool<Connection>.Rent();
            connection.Initialize(idBySocket, isEmulated: false, Transport, remoteAddress: remoteUserId.ToString());

            _connectionsByRemoteUserId[remoteUserId] = connection;
            _remoteUserIdsByIdBySocket[idBySocket] = remoteUserId;
            _networkConnectionTypesByRemoteUserId[remoteUserId] = networkConnectionType;

            ConnectionStateChangeResult connectionStateChangeResult = TransportManager.SetRemoteConnectionStateAsConnected(idBySocket, connection);

            if (connectionStateChangeResult is ConnectionStateChangeResult.Success)
                return true;

            EosLog.LogError<EosServerSocket>(_logLevel, $"The connected peer [{remoteUserId}] could not be registered: [{connectionStateChangeResult}].");

            _connectionsByRemoteUserId.Remove(remoteUserId);
            _remoteUserIdsByIdBySocket.Remove(idBySocket);
            _networkConnectionTypesByRemoteUserId.Remove(remoteUserId);
            _idBySocketPool.ReturnUnsafe(idBySocket);
            ResettableObjectPool<Connection>.Return(connection);

            _p2pSocket.CloseConnection(remoteUserId);

            return false;
        }

        /// <summary>
        /// Logs a connection EOS restored, and records the path it now takes.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <param name="networkConnectionType">The path the restored connection takes.</param>
        /// <remarks>A connection this server holds no entry for is ignored, as <see cref="NotifyConnected"/> ignores it.</remarks>
        private void NotifyReestablished(ProductUserId remoteUserId, NetworkConnectionType networkConnectionType)
        {
            if (!_connectionsByRemoteUserId.ContainsKey(remoteUserId))
                return;

            if (_networkConnectionTypesByRemoteUserId.TryGetValue(remoteUserId, out NetworkConnectionType previousNetworkConnectionType) && previousNetworkConnectionType != networkConnectionType)
                EosLog.LogInformation<EosServerSocket>(_logLevel, $"The EOS connection with [{remoteUserId}] was restored and moved from [{previousNetworkConnectionType}] to [{networkConnectionType}].");
            else
                EosLog.LogInformation<EosServerSocket>(_logLevel, $"The EOS connection with [{remoteUserId}] was restored.");

            _networkConnectionTypesByRemoteUserId[remoteUserId] = networkConnectionType;
        }

        /// <summary>
        /// Reports a connection EOS closed, then releases the peer.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <param name="connectionClosedReason">Why EOS closed the connection.</param>
        private void HandleConnectionClosed(ProductUserId remoteUserId, ConnectionClosedReason connectionClosedReason)
        {
            _p2pSocket.ReleaseClosedPeer(remoteUserId);

            /* A kicked peer was reported gone when it was kicked. */
            if (_closeDeadlineTimestampsByKickedRemoteUserId.Remove(remoteUserId))
                return;

            if (_acceptedRemoteUserIds.Remove(remoteUserId))
            {
                EosLog.LogInformation<EosServerSocket>(_logLevel, $"The peer [{remoteUserId}] did not finish connecting: [{connectionClosedReason}].");
                ((EosTransport)Transport).NotifyPeerConnectionClosed(connection: null, remoteUserId, connectionClosedReason);

                return;
            }

            if (!_connectionsByRemoteUserId.TryGetValue(remoteUserId, out Connection connection))
                return;

            EosLog.LogInformation<EosServerSocket>(_logLevel, $"The EOS connection with [{remoteUserId}] closed: [{connectionClosedReason}].");
            ((EosTransport)Transport).NotifyPeerConnectionClosed(connection, remoteUserId, connectionClosedReason);

            /* A handler that shut the transport down has returned this socket, and one that disconnected the peer or the server has already released it.
             * Either way the Connection is back in its pool, so it is released here only while it is still this peer's entry. */
            if (TransportManager is null || !_connectionsByRemoteUserId.TryGetValue(remoteUserId, out Connection currentConnection) || currentConnection != connection)
                return;

            NotifyDisconnected(connection, remoteUserId);
        }

        /// <summary>
        /// Forgets a departed peer, holds its id back, and tells the engine it has gone.
        /// </summary>
        /// <param name="connection">The peer's Connection.</param>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <remarks>The engine is told last: it returns the Connection to its pool, and a departure handler can return this socket.</remarks>
        private void NotifyDisconnected(Connection connection, ProductUserId remoteUserId)
        {
            uint idBySocket = connection.IdBySocket;

            _connectionsByRemoteUserId.Remove(remoteUserId);
            _remoteUserIdsByIdBySocket.Remove(idBySocket);
            _networkConnectionTypesByRemoteUserId.Remove(remoteUserId);
            _idBySocketPool.Return(idBySocket, canCheckDelayedValues: false);

            SetRemoteConnectionStateAsDisconnected(connection);
        }

        /// <summary>
        /// Closes the held connection of every kicked peer whose deadline has passed.
        /// </summary>
        private void CloseExpiredKickedPeers()
        {
            long timestamp = Stopwatch.GetTimestamp();

            foreach (KeyValuePair<ProductUserId, long> closeDeadlineTimestampByKickedRemoteUserId in _closeDeadlineTimestampsByKickedRemoteUserId)
            {
                if (timestamp >= closeDeadlineTimestampByKickedRemoteUserId.Value)
                    _expiredKickedRemoteUserIds.Add(closeDeadlineTimestampByKickedRemoteUserId.Key);
            }

            foreach (ProductUserId expiredKickedRemoteUserId in _expiredKickedRemoteUserIds)
            {
                _closeDeadlineTimestampsByKickedRemoteUserId.Remove(expiredKickedRemoteUserId);
                _p2pSocket.CloseConnection(expiredKickedRemoteUserId);
            }

            _expiredKickedRemoteUserIds.Clear();
        }

        /// <summary>
        /// Reports every connected client gone, so none stays registered into the next session.
        /// </summary>
        /// <remarks>Runs on the caller's thread rather than through the event queue, because a stopping socket is drained no further.</remarks>
        private void DisconnectRemoteClients()
        {
            if (_connectionsByRemoteUserId.Count == 0)
                return;

            List<Connection> departingConnections = ListPool<Connection>.Rent();

            foreach (KeyValuePair<ProductUserId, Connection> connectionByRemoteUserId in _connectionsByRemoteUserId)
            {
                departingConnections.Add(connectionByRemoteUserId.Value);
                _idBySocketPool.Return(connectionByRemoteUserId.Value.IdBySocket, canCheckDelayedValues: false);
            }

            _connectionsByRemoteUserId.Clear();
            _remoteUserIdsByIdBySocket.Clear();
            _networkConnectionTypesByRemoteUserId.Clear();

            foreach (Connection departingConnection in departingConnections)
            {
                /* A departure handler that shut the transport down has returned this socket, so there is no engine left to tell. */
                if (TransportManager is null)
                    break;

                SetRemoteConnectionStateAsDisconnected(departingConnection);
            }

            ListPool<Connection>.ReturnAndNullifyReference(ref departingConnections);
        }

        /// <summary>
        /// Drops this peer's own client from the server, telling the client its server dropped it.
        /// </summary>
        /// <remarks>The client's link is dropped once the packets the server already handed over, a kick's reason among them, have dispatched.</remarks>
        private void DropLoopbackClient()
        {
            ((EosTransport)Transport).ClientSocket.OnLoopbackDropped();
            UnpairLoopbackClient();
        }

        /// <summary>
        /// Unpairs this peer's own client when its link drops by any path other than this transport's own, such as the engine walking it down.
        /// </summary>
        /// <param name="connectionStateChange">The change.</param>
        /// <param name="localConnectionState">The state the role moved to.</param>
        /// <param name="isServerStarted">True when this peer's server is running.</param>
        /// <remarks>Heard while the client link's Connection still names its roster entry, so the server can still release it. A drop this transport makes itself has already unpaired, and finds nothing here.</remarks>
        private void OnLocalConnectionStateChanged(ConnectionStateChange connectionStateChange, LocalConnectionState localConnectionState, bool isServerStarted)
        {
            if (connectionStateChange.Invoker is not Invoker.Client || localConnectionState is not LocalConnectionState.Disconnected)
                return;

            if (_loopbackConnection is null || !ReferenceEquals(connectionStateChange.Connection, _loopbackConnection))
                return;

            DropLoopbackClient();
        }

        /// <inheritdoc/>
        /// <remarks>
        /// Closes the EOS side as a safety net for a socket returned without disconnecting, and releases the id pool.
        /// The Connections are held, not owned, so the maps are cleared rather than drained. Runs before the base, which clears the manager references.
        /// </remarks>
        public override void OnReturn()
        {
            if (TransportManager is not null)
                LocalConnectionStateChanged -= OnLocalConnectionStateChanged;

            _p2pSocket.Close();
            _idBySocketPool.OnReturn();

            _connectionsByRemoteUserId.Clear();
            _remoteUserIdsByIdBySocket.Clear();
            _networkConnectionTypesByRemoteUserId.Clear();
            _acceptedRemoteUserIds.Clear();
            _closeDeadlineTimestampsByKickedRemoteUserId.Clear();
            _closedPeerEvents.Clear();
            _expiredKickedRemoteUserIds.Clear();
            ClearCollection(IncomingPackets);

            _loopbackConnection = null;
            _loopbackIdBySocket = Connection.UnsetId;

            base.OnReturn();
        }
    }
}
