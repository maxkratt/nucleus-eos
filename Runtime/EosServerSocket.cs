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
        /// How long a kicked peer's EOS connection is held open for the kick's reason to arrive, in seconds.
        /// </summary>
        /// <remarks>EOS reports neither delivery nor an acknowledgment, so this is a fixed allowance for a relayed round trip rather than a measured one.</remarks>
        private const long KickCloseDelaySeconds = 3;

        /// <inheritdoc/>
        public override void Initialize(Transport transport)
        {
            base.Initialize(transport);

            InitializeConnection();

            _idBySocketPool.OnRent();
            _idBySocketPool.Initialize(firstRentedValue: Connection.UnsetId + 1);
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
                Logger<EosServerSocket>.LogError($"The [{nameof(EosTransport)}.{nameof(EosTransport.PlatformProvider)}] must be set and ready before the server starts.");

                return GetResultTask(ConnectionStateChangeResult.UnspecifiedError);
            }

            RecycleConnection();

            if (!_p2pSocket.TryOpen(platformInterface, localUserId, eosTransport.Settings, isListeningForConnectionRequests: true))
                return GetResultTask(ConnectionStateChangeResult.UnspecifiedError);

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
                Logger<EosServerSocket>.LogError($"A reliable payload to [{remoteUserId}] failed part way. Closing its connection.");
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
                switch (peerEvent.Kind)
                {
                    case EosP2PSocket.PeerEventKind.ConnectionRequested:
                        HandleConnectionRequest(peerEvent.RemoteUserId);
                        break;
                    case EosP2PSocket.PeerEventKind.ConnectionEstablished:
                        NotifyConnected(peerEvent.RemoteUserId);
                        break;
                    case EosP2PSocket.PeerEventKind.ConnectionReestablished:
                        Logger<EosServerSocket>.LogInformation($"The EOS connection with [{peerEvent.RemoteUserId}] was restored.");
                        break;
                    case EosP2PSocket.PeerEventKind.ConnectionInterrupted:
                        Logger<EosServerSocket>.LogWarning($"The EOS connection with [{peerEvent.RemoteUserId}] was interrupted; EOS is trying to restore it.");
                        break;
                    case EosP2PSocket.PeerEventKind.ConnectionClosed:
                        _closedPeerEvents.Add(peerEvent);
                        break;
                    default:
                        break;
                }
            }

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
        /// Accepts a connection request, or refuses it when the server is full or <see cref="EosTransport.ConnectionRequestCheck"/> says no.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID asking to connect.</param>
        /// <remarks>A request from a kicked peer whose connection is still held open is ignored; it can ask again once that connection has closed.</remarks>
        private void HandleConnectionRequest(ProductUserId remoteUserId)
        {
            if (_connectionsByRemoteUserId.ContainsKey(remoteUserId) || _acceptedRemoteUserIds.Contains(remoteUserId) || _closeDeadlineTimestampsByKickedRemoteUserId.ContainsKey(remoteUserId))
                return;

            uint maximumConnections = Transport.ServerConfiguration.MaximumConnections;

            if (maximumConnections is not ServerConfiguration.UnsetMaximumConnections && (uint)(_connectionsByRemoteUserId.Count + _acceptedRemoteUserIds.Count) >= maximumConnections)
            {
                Logger<EosServerSocket>.LogInformation($"Refused a connection request from [{remoteUserId}] because the server already holds [{maximumConnections}] connections.");
                _p2pSocket.CloseConnection(remoteUserId);

                return;
            }

            if (((EosTransport)Transport).ConnectionRequestCheck is { } connectionRequestCheck && !connectionRequestCheck(remoteUserId))
            {
                Logger<EosServerSocket>.LogInformation($"Refused a connection request from [{remoteUserId}] because [{nameof(EosTransport)}.{nameof(EosTransport.ConnectionRequestCheck)}] declined it.");
                _p2pSocket.CloseConnection(remoteUserId);

                return;
            }

            if (_p2pSocket.TryAcceptConnection(remoteUserId))
                _acceptedRemoteUserIds.Add(remoteUserId);
        }

        /// <summary>
        /// Registers a peer whose accepted connection has opened.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <remarks>
        /// A connection this server never accepted is ignored, not closed: on a peer that is also a client of another host on the same socket name, it is that client's link.
        /// The peer is mapped before it is registered, so the engine's connect handlers can already send to it.
        /// </remarks>
        private void NotifyConnected(ProductUserId remoteUserId)
        {
            if (!_acceptedRemoteUserIds.Remove(remoteUserId))
                return;

            if (!_idBySocketPool.EnsureRent(out uint idBySocket))
            {
                Logger<EosServerSocket>.LogError($"No id could be rented for [{remoteUserId}]. Closing its connection.");
                _p2pSocket.CloseConnection(remoteUserId);

                return;
            }

            Connection connection = ResettableObjectPool<Connection>.Rent();
            connection.Initialize(idBySocket, isEmulated: false, Transport, remoteAddress: remoteUserId.ToString());

            _connectionsByRemoteUserId[remoteUserId] = connection;
            _remoteUserIdsByIdBySocket[idBySocket] = remoteUserId;

            ConnectionStateChangeResult connectionStateChangeResult = TransportManager.SetRemoteConnectionStateAsConnected(idBySocket, connection);

            if (connectionStateChangeResult is ConnectionStateChangeResult.Success)
                return;

            Logger<EosServerSocket>.LogError($"The connected peer [{remoteUserId}] could not be registered: [{connectionStateChangeResult}].");

            _connectionsByRemoteUserId.Remove(remoteUserId);
            _remoteUserIdsByIdBySocket.Remove(idBySocket);
            _idBySocketPool.ReturnUnsafe(idBySocket);
            ResettableObjectPool<Connection>.Return(connection);

            _p2pSocket.CloseConnection(remoteUserId);
        }

        /// <summary>
        /// Reports a connection EOS closed, then releases the peer.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <param name="connectionClosedReason">Why EOS closed the connection.</param>
        private void HandleConnectionClosed(ProductUserId remoteUserId, ConnectionClosedReason connectionClosedReason)
        {
            _p2pSocket.ReleasePeer(remoteUserId);

            /* A kicked peer was reported gone when it was kicked. */
            if (_closeDeadlineTimestampsByKickedRemoteUserId.Remove(remoteUserId))
                return;

            if (_acceptedRemoteUserIds.Remove(remoteUserId))
            {
                Logger<EosServerSocket>.LogInformation($"The peer [{remoteUserId}] did not finish connecting: [{connectionClosedReason}].");
                ((EosTransport)Transport).NotifyPeerConnectionClosed(connection: null, remoteUserId, connectionClosedReason);

                return;
            }

            if (!_connectionsByRemoteUserId.TryGetValue(remoteUserId, out Connection connection))
                return;

            Logger<EosServerSocket>.LogInformation($"The EOS connection with [{remoteUserId}] closed: [{connectionClosedReason}].");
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

            foreach (Connection departingConnection in departingConnections)
            {
                /* A departure handler that shut the transport down has returned this socket, so there is no engine left to tell. */
                if (TransportManager is null)
                    break;

                SetRemoteConnectionStateAsDisconnected(departingConnection);
            }

            ListPool<Connection>.ReturnAndNullifyReference(ref departingConnections);
        }

        /// <inheritdoc/>
        /// <remarks>
        /// Closes the EOS side as a safety net for a socket returned without disconnecting, and releases the id pool.
        /// The Connections are held, not owned, so the maps are cleared rather than drained. Runs before the base, which clears the manager references.
        /// </remarks>
        public override void OnReturn()
        {
            _p2pSocket.Close();
            _idBySocketPool.OnReturn();

            _connectionsByRemoteUserId.Clear();
            _remoteUserIdsByIdBySocket.Clear();
            _acceptedRemoteUserIds.Clear();
            _closeDeadlineTimestampsByKickedRemoteUserId.Clear();
            _closedPeerEvents.Clear();
            _expiredKickedRemoteUserIds.Clear();

            base.OnReturn();
        }
    }
}
