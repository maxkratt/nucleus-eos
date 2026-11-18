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
    /// A player's side of an <see cref="EosTransport"/>. Connects to the host named by <see cref="EosTransport.HostUserId"/>, starting only once the platform provider is ready, or pairs in process with this peer's own running server.
    /// </summary>
    /// <remarks>
    /// The connect returns at once with the socket Connecting. The receive pass, which the engine also runs while a client is Connecting, walks it up to Connected when EOS reports the connection open, or down to Disconnected on a refusal or a timeout.
    /// </remarks>
    public class EosClientSocket : CommonSocket
    {
        /// <inheritdoc/>
        public override bool IsServer { get; protected set; } = false;

        /// <inheritdoc/>
        public override bool IsEmulated { get; protected set; } = false;

        /// <summary>
        /// The EOS side of this socket.
        /// </summary>
        [PoolResettableMember]
        private readonly EosP2PSocket _p2pSocket = new();

        /// <summary>
        /// The platform provider of the current connect, or <see langword="null"/> while no connect is under way.
        /// </summary>
        /// <remarks>Held so <see cref="IEosPlatformProvider.Ready"/> is unsubscribed through the instance it was subscribed on.</remarks>
        [PoolResettableMember]
        private IEosPlatformProvider? _platformProvider;

        /// <summary>
        /// The host of the current connect, or <see langword="null"/> while no connect is under way.
        /// </summary>
        [PoolResettableMember]
        private ProductUserId? _hostUserId;

        /// <summary>
        /// Stands in as the sender of every packet the host sends, or <see langword="null"/> while no connect is under way.
        /// </summary>
        /// <remarks>
        /// The engine attributes a packet a client receives through the transport's server side Connection rather than through the sender on the packet, so this is only read to reach the Transport.
        /// It is the server socket's own Connection on this transport, whose reference is fixed for the transport's life; held so the receive pass does not reach for it per packet.
        /// </remarks>
        [PoolResettableMember]
        private Connection? _authorityStandIn;

        /// <summary>
        /// The <see cref="Stopwatch"/> timestamp at which a connect still under way gives up.
        /// <see cref="UnsetConnectDeadlineTimestamp"/> means no deadline.
        /// </summary>
        [PoolResettableMember]
        private long _connectDeadlineTimestamp = UnsetConnectDeadlineTimestamp;

        /// <summary>
        /// True when the platform provider has become ready and the receive pass has yet to open the link.
        /// </summary>
        /// <remarks>Set by <see cref="IEosPlatformProvider.Ready"/> and consumed by the receive pass, so the link opens, and fails, on the network loop thread.</remarks>
        [PoolResettableMember]
        private bool _isPlatformProviderReadyPending;

        /// <summary>
        /// True while the client is paired in process with this peer's own server.
        /// </summary>
        /// <remarks>While set, nothing crosses EOS: packets pass through the server socket's queue instead.</remarks>
        [PoolResettableMember]
        private bool _isLoopback;

        /// <summary>
        /// The value of <see cref="_connectDeadlineTimestamp"/> when no deadline applies.
        /// </summary>
        /// <remarks>The largest timestamp, so the deadline check never fires and needs no branch of its own.</remarks>
        private const long UnsetConnectDeadlineTimestamp = long.MaxValue;

        /// <inheritdoc/>
        public override void Initialize(Transport transport)
        {
            base.Initialize(transport);

            InitializeConnection();
        }

        /// <summary>
        /// Closes the link to the host, or leaves this peer's own server, and walks this socket down.
        /// </summary>
        /// <returns>The result of the state change.</returns>
        /// <remarks>A socket still Connecting goes straight to Disconnected, because the walk down must never pass through Connecting.</remarks>
        internal ConnectionStateChangeResult Stop()
        {
            if (State is LocalConnectionState.Disconnected)
                return ConnectionStateChangeResult.AlreadyInState;

            if (_isLoopback)
                return TryStopLoopback() ? ConnectionStateChangeResult.Success : ConnectionStateChangeResult.UnspecifiedError;

            bool isConnecting = State is LocalConnectionState.Connecting;

            CloseLink();

            if (isConnecting)
            {
                ConnectionStateChangeResult connectionStateChangeResult = TransportManager.ChangeLocalConnectionState(Invoker.Client, LocalConnectionState.Disconnected, Connection);

                return connectionStateChangeResult is ConnectionStateChangeResult.Success ? ConnectionStateChangeResult.Success : ConnectionStateChangeResult.UnspecifiedError;
            }

            return TryDriveLocalStateTo(Invoker.Client, LocalConnectionState.Disconnected) ? ConnectionStateChangeResult.Success : ConnectionStateChangeResult.UnspecifiedError;
        }

        /// <summary>
        /// Leaves this peer's own server and walks the client's state down.
        /// </summary>
        /// <returns><see langword="true"/> when the client reached Disconnected.</returns>
        /// <remarks>A link the engine has yet to walk down, such as one whose server dropped it in process, is walked down here too.</remarks>
        internal bool TryStopLoopback()
        {
            ReleaseLoopback();

            return TryDriveLocalStateTo(Invoker.Client, LocalConnectionState.Disconnected);
        }

        /// <summary>
        /// Ends the in-process pairing from the server's side, which has dropped this peer's own client or heard its link drop.
        /// </summary>
        /// <remarks>The link is dropped once the packets the server already handed over, a kick's reason among them, have dispatched; they stay queued for the next receive.</remarks>
        internal void OnLoopbackDropped()
        {
            if (!_isLoopback)
                return;

            _isLoopback = false;

            if (State is LocalConnectionState.Connected)
                DeferLocalClientLinkDrop();
        }

        /// <summary>
        /// Takes a packet this peer's own server sent its paired client, for the next receive.
        /// </summary>
        /// <param name="incomingPacket">The packet, owning its payload.</param>
        internal void EnqueueLoopbackPacket(IncomingPacket incomingPacket) => IncomingPackets.Enqueue(incomingPacket);

        /// <summary>
        /// Starts connecting to the host, returning at once with this socket Connecting.
        /// </summary>
        /// <returns>The result of the state change.</returns>
        /// <remarks>The connect timeout starts here, so it also bounds the wait for the platform provider to become ready.</remarks>
        protected override Task<ConnectionStateChangeResult> ConnectAsync()
        {
            if (State is not LocalConnectionState.Disconnected)
                return GetResultTask(ConnectionStateChangeResult.AlreadyInState);

            EosTransport eosTransport = (EosTransport)Transport;
            EosServerSocket serverSocket = eosTransport.ServerSocket;

            /* Fresh Connections, so a new link carries none of the last one's ticks or authentication. A pure client still needs the server
             * socket's Connection to attribute inbound packets to, and it has to start clean too; a running server keeps its own. */
            RecycleConnection();
            serverSocket.RecycleConnectionUnlessListening();

            ClearCollection(IncomingPackets);

            /* A peer running its own server only ever joins that server, so a target left over from an earlier join is ignored rather than dialled. */
            if (serverSocket.IsListening)
            {
                if (eosTransport.PlatformProvider?.LocalUserId is not { } localUserId)
                {
                    Logger<EosClientSocket>.LogError($"The [{nameof(EosTransport)}.{nameof(EosTransport.PlatformProvider)}] must be set and logged in before this peer's client joins its own server.");

                    return GetResultTask(ConnectionStateChangeResult.UnspecifiedError);
                }

                if (eosTransport.HostUserId is not null && eosTransport.HostUserId != localUserId)
                    Logger<EosClientSocket>.LogWarning($"Ignoring [{nameof(EosTransport)}.{nameof(EosTransport.HostUserId)}] because this peer is running a server, whose client joins it. Stop the server first to join another host.");

                return GetResultTask(StartLoopback(serverSocket, localUserId));
            }

            if (eosTransport.PlatformProvider is null || eosTransport.HostUserId is null)
            {
                Logger<EosClientSocket>.LogError($"Set [{nameof(EosTransport)}.{nameof(EosTransport.PlatformProvider)}] and [{nameof(EosTransport)}.{nameof(EosTransport.HostUserId)}] before connecting a client.");

                return GetResultTask(ConnectionStateChangeResult.UnspecifiedError);
            }

            _platformProvider = eosTransport.PlatformProvider;
            _hostUserId = eosTransport.HostUserId;
            _authorityStandIn = eosTransport.ServerSocket.Connection;
            _connectDeadlineTimestamp = GetConnectDeadlineTimestamp(eosTransport.Configuration);

            if (TransportManager.ChangeLocalConnectionState(Invoker.Client, LocalConnectionState.Connecting, Connection) is not ConnectionStateChangeResult.Success)
            {
                CloseLink();

                return GetResultTask(ConnectionStateChangeResult.UnspecifiedError);
            }

            /* Subscribed before IsReady is read: Ready is not raised for a subscriber that arrives after the provider became ready. */
            _platformProvider.Ready += OnPlatformProviderReady;

            if (_platformProvider.IsReady && !TryOpenLink())
            {
                FailConnect();

                return GetResultTask(ConnectionStateChangeResult.UnspecifiedError);
            }

            return GetResultTask(ConnectionStateChangeResult.Success);
        }

        /// <inheritdoc cref="Stop"/>
        protected override Task<ConnectionStateChangeResult> DisconnectAsync() => GetResultTask(Stop());

        /// <inheritdoc/>
        /// <remarks>A reliable payload that failed part way closes the link, because the host would otherwise join its first pieces to the next payload.</remarks>
        protected override void SendPacket(OutgoingPacket outgoingPacket)
        {
            if (_isLoopback)
            {
                if (State is LocalConnectionState.Connected && ((EosTransport)Transport).ServerSocket.TryEnqueueLoopbackPacket(outgoingPacket))
                    Managers.Transports.TransportManager.PacketOffloaded(outgoingPacket);
                else
                    Managers.Transports.TransportManager.PacketFailed(outgoingPacket);

                return;
            }

            /* A dropped link stays Connected until its deferred drop runs, with the host already forgotten. */
            if (State is not LocalConnectionState.Connected || _hostUserId is null)
            {
                Managers.Transports.TransportManager.PacketFailed(outgoingPacket);

                return;
            }

            if (_p2pSocket.TrySendPacket(_hostUserId, outgoingPacket.Channel, outgoingPacket.Payload, out bool isReliableStreamBroken))
            {
                Managers.Transports.TransportManager.PacketOffloaded(outgoingPacket);

                return;
            }

            Managers.Transports.TransportManager.PacketFailed(outgoingPacket);

            if (isReliableStreamBroken)
            {
                Logger<EosClientSocket>.LogError("A reliable payload to the host failed part way. Closing the connection.");
                _p2pSocket.CloseConnectionAndReport(_hostUserId, ConnectionClosedReason.ConnectionFailed);
            }
        }

        /// <inheritdoc/>
        /// <remarks>A closure from the host waits until the packets already received are read, so a kick's reason reaches the game before the link drops.</remarks>
        protected override void ReceivePackets(ref List<IncomingPacket> receivedPackets)
        {
            /* Packets this peer's own server handed over in process, still delivered after it dropped the pairing. */
            while (IncomingPackets.TryDequeue(out IncomingPacket incomingPacket))
                receivedPackets.Add(incomingPacket);

            if (_isLoopback)
                return;

            if (_isPlatformProviderReadyPending)
            {
                _isPlatformProviderReadyPending = false;

                if (!TryOpenLink())
                {
                    FailConnect();

                    return;
                }
            }

            bool isHostConnectionClosed = false;
            ConnectionClosedReason hostConnectionClosedReason = ConnectionClosedReason.Unknown;

            while (!isHostConnectionClosed && _p2pSocket.TryDequeuePeerEvent(out EosP2PSocket.PeerEvent peerEvent))
            {
                if (peerEvent.RemoteUserId != _hostUserId)
                    continue;

                switch (peerEvent.Kind)
                {
                    case EosP2PSocket.PeerEventKind.ConnectionEstablished:
                        if (State is not LocalConnectionState.Connecting)
                            break;

                        _connectDeadlineTimestamp = UnsetConnectDeadlineTimestamp;

                        /* One step from Connecting: the state walk assumes it starts Disconnected, so it would pass through Disconnecting and Disconnected first. */
                        if (TransportManager.ChangeLocalConnectionState(Invoker.Client, LocalConnectionState.Connected, Connection) is not ConnectionStateChangeResult.Success)
                        {
                            FailConnect();

                            return;
                        }

                        break;
                    case EosP2PSocket.PeerEventKind.ConnectionReestablished:
                        Logger<EosClientSocket>.LogInformation("The EOS connection to the host was restored.");
                        break;
                    case EosP2PSocket.PeerEventKind.ConnectionInterrupted:
                        Logger<EosClientSocket>.LogWarning("The EOS connection to the host was interrupted; EOS is trying to restore it.");
                        break;
                    case EosP2PSocket.PeerEventKind.ConnectionClosed:
                        isHostConnectionClosed = true;
                        hostConnectionClosedReason = peerEvent.ConnectionClosedReason;

                        break;
                    case EosP2PSocket.PeerEventKind.ConnectionRequested:
                    default:
                        break;
                }
            }

            if (State is LocalConnectionState.Connected)
            {
                while (_p2pSocket.TryReceivePacket(out ProductUserId remoteUserId, out Channel channel, out ArraySegment<byte> payload))
                {
                    if (remoteUserId == _hostUserId)
                        receivedPackets.Add(new(payload, channel, _authorityStandIn!));
                    else
                        TrackedArrayPool<byte>.Return(payload.Array!, clearArray: false);
                }
            }

            if (isHostConnectionClosed)
            {
                DropLink(hostConnectionClosedReason);

                return;
            }

            /* A timeout is the absence of an edge, so no callback can report it. This pass already runs every frame while the socket is Connecting, so one comparison here costs nothing.
             * Once Connected the deadline is unset and this never fires; EOS then times the link out itself and reports it closed. */
            if (Stopwatch.GetTimestamp() >= _connectDeadlineTimestamp)
                DropLink(ConnectionClosedReason.TimedOut);
        }

        /// <summary>
        /// Opens the EOS side and asks the host for a connection, once the platform provider is ready.
        /// </summary>
        /// <returns>True when the request went out; false after logging why it did not.</returns>
        /// <remarks>On false the caller unwinds through <see cref="FailConnect"/>.</remarks>
        private bool TryOpenLink()
        {
            _platformProvider!.Ready -= OnPlatformProviderReady;

            if (_platformProvider is not { PlatformInterface: { } platformInterface, LocalUserId: { } localUserId })
            {
                Logger<EosClientSocket>.LogError("The EOS platform provider reported ready without a platform or a logged-in user.");

                return false;
            }

            if (localUserId == _hostUserId)
            {
                Logger<EosClientSocket>.LogError("A client cannot connect to this peer's own user over EOS. Start this peer's server first, and its client joins it in process.");

                return false;
            }

            if (!_p2pSocket.TryOpen(platformInterface, localUserId, ((EosTransport)Transport).Settings, isListeningForConnectionRequests: false))
                return false;

            return _p2pSocket.TryAcceptConnection(_hostUserId!);
        }

        /// <summary>
        /// Pairs the client with this peer's own running server.
        /// </summary>
        /// <param name="serverSocket">This peer's server socket.</param>
        /// <param name="localUserId">This peer's Product User ID.</param>
        /// <returns>The result of the start.</returns>
        /// <remarks>The pairing is recorded before the server admits the client, because admitting it runs its authentication synchronously, and anything sent from there must find this socket already paired.</remarks>
        private ConnectionStateChangeResult StartLoopback(EosServerSocket serverSocket, ProductUserId localUserId)
        {
            if (!TryDriveLocalStateTo(Invoker.Client, LocalConnectionState.Connected))
            {
                TransportManager.ChangeLocalConnectionState(Invoker.Client, LocalConnectionState.Disconnected, Connection);

                return ConnectionStateChangeResult.UnspecifiedError;
            }

            _isLoopback = true;

            if (serverSocket.TryPairLoopbackClient(localUserId))
                return ConnectionStateChangeResult.Success;

            TryStopLoopback();

            return ConnectionStateChangeResult.UnspecifiedError;
        }

        /// <summary>
        /// Ends the in-process pairing, telling the server its own client left while the client's Connection still names its roster entry.
        /// </summary>
        private void ReleaseLoopback()
        {
            _isLoopback = false;
            ClearCollection(IncomingPackets);

            ((EosTransport)Transport).ServerSocket.UnpairLoopbackClient();
        }

        /// <summary>
        /// Reports a link EOS closed or a connect that timed out, then takes this socket down.
        /// </summary>
        /// <param name="connectionClosedReason">Why the link closed.</param>
        /// <remarks>
        /// A Connected socket defers its drop, so the messages read in the same pass, a kick's reason among them, reach the game first.
        /// A socket still Connecting has delivered nothing and goes straight to Disconnected.
        /// </remarks>
        private void DropLink(ConnectionClosedReason connectionClosedReason)
        {
            bool isConnected = State is LocalConnectionState.Connected;

            Logger<EosClientSocket>.LogInformation($"The connection to the host closed: [{connectionClosedReason}].");
            ((EosTransport)Transport).NotifyPeerConnectionClosed(Connection, _hostUserId!, connectionClosedReason);

            /* A handler that shut the transport down has returned this socket, and one that disconnected this client has already walked it down.
             * Either way the link is closed and Disconnected has been reported. */
            if (TransportManager is null || State is LocalConnectionState.Disconnected)
                return;

            if (isConnected)
            {
                CloseLink();
                DeferLocalClientLinkDrop();
            }
            else
            {
                FailConnect();
            }
        }

        /// <summary>
        /// Closes the link and returns this socket straight to Disconnected.
        /// </summary>
        private void FailConnect()
        {
            CloseLink();

            TransportManager.ChangeLocalConnectionState(Invoker.Client, LocalConnectionState.Disconnected, Connection);
        }

        /// <summary>
        /// Unsubscribes from the platform provider, clears and closes the connection with the host, and forgets the current connect.
        /// </summary>
        /// <remarks>Safe to call when nothing is open.</remarks>
        [PoolResettableMethod]
        private void CloseLink()
        {
            if (_platformProvider is not null)
                _platformProvider.Ready -= OnPlatformProviderReady;

            if (_hostUserId is not null)
                _p2pSocket.CloseConnection(_hostUserId);

            _p2pSocket.Close();

            _platformProvider = null;
            _hostUserId = null;
            _authorityStandIn = null;
            _connectDeadlineTimestamp = UnsetConnectDeadlineTimestamp;
            _isPlatformProviderReadyPending = false;
        }

        /// <summary>
        /// Records that the platform provider has become ready, for the receive pass to open the link.
        /// </summary>
        /// <param name="eosPlatformProvider">The provider that became ready.</param>
        private void OnPlatformProviderReady(IEosPlatformProvider eosPlatformProvider) => _isPlatformProviderReadyPending = true;

        /// <summary>
        /// Gets the <see cref="Stopwatch"/> timestamp at which a connect starting now gives up.
        /// </summary>
        /// <param name="configuration">The transport's configuration.</param>
        /// <returns>The deadline, or <see cref="UnsetConnectDeadlineTimestamp"/> when both timeouts are unset.</returns>
        /// <remarks>An unset Configuration.ConnectingTimeoutSeconds falls back to Configuration.ConnectedTimeoutSeconds, as Nucleus documents.</remarks>
        private static long GetConnectDeadlineTimestamp(Configuration configuration)
        {
            ushort timeoutSeconds = configuration.ConnectingTimeoutSeconds is Transport.UnsetTimeout ? configuration.ConnectedTimeoutSeconds : configuration.ConnectingTimeoutSeconds;

            if (timeoutSeconds is Transport.UnsetTimeout)
                return UnsetConnectDeadlineTimestamp;

            return Stopwatch.GetTimestamp() + timeoutSeconds * Stopwatch.Frequency;
        }

        /// <inheritdoc/>
        /// <remarks>Closes the link as a safety net for a socket returned while connecting or connected. Runs before the base, which clears the manager references.</remarks>
        public override void OnReturn()
        {
            CloseLink();
            ClearCollection(IncomingPackets);

            _isLoopback = false;

            base.OnReturn();
        }
    }
}
