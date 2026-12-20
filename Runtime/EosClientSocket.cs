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
    /// A player's side of an <see cref="EosTransport"/>. Connects to the host named by <see cref="EosTransport.HostUserId"/>, or by <see cref="EosTransportSettings.HostUserIdText"/> while that is unset, starting only once the platform provider is ready, or pairs in process with this peer's own running server.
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
        /// True when the last connect over EOS ended because the host closed it before it opened, after any redials: the host is not there, or will not have this peer.
        /// </summary>
        /// <remarks>
        /// Also true when the host closed an earlier attempt of the same connect and the connect then timed out during a redial.
        /// False when it ended for want of an answer, or for something on this peer's side. Cleared when a connect starts.
        /// </remarks>
        internal bool IsLastConnectRefused { get; private set; }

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
        /// The <see cref="Stopwatch"/> timestamp at which a connect the host closed before it opened asks again on a fresh socket.
        /// <see cref="UnsetConnectDeadlineTimestamp"/> means no redial is due.
        /// </summary>
        /// <remarks>
        /// A host still holding this user's previous session closes it and refuses the request, so EOS forgets the user; the request made again a moment later is accepted as a first join.
        /// The delay gives both sides' EOS a Tick to drop the old peer connection.
        /// </remarks>
        [PoolResettableMember]
        private long _redialTimestamp = UnsetConnectDeadlineTimestamp;

        /// <summary>
        /// The <see cref="Stopwatch"/> timestamp at which a connect the host has not answered asks again on a fresh socket.
        /// <see cref="UnsetConnectDeadlineTimestamp"/> means no such redial is due.
        /// </summary>
        /// <remarks>
        /// A host still holding this user's lost session, such as after this player's game was killed, closes it and refuses the request, but EOS can fail to deliver that refusal, leaving the request unanswered.
        /// Asking again once the host has dropped the lost session is accepted as a first join, instead of waiting out the whole connect timeout.
        /// </remarks>
        [PoolResettableMember]
        private long _noAnswerRedialTimestamp = UnsetConnectDeadlineTimestamp;

        /// <summary>
        /// How many times the current connect has asked again on a fresh socket.
        /// </summary>
        /// <remarks>Capped at <see cref="MaximumRedialCount"/>, so a host that keeps refusing is not asked again until the connect times out.</remarks>
        [PoolResettableMember]
        private int _redialCount;

        /// <summary>
        /// True once the host has closed an attempt of the current connect before it opened.
        /// </summary>
        /// <remarks>Lets a connect that then times out during a redial still be reported as refused.</remarks>
        [PoolResettableMember]
        private bool _isHostClosureSeen;

        /// <summary>
        /// Completes with whether the current connect over EOS reached Connected, or <see langword="null"/> while no such connect is under way.
        /// </summary>
        /// <remarks>Its continuations run asynchronously, so an awaiting caller never runs inside the receive pass that settled it.</remarks>
        [PoolResettableMember]
        private TaskCompletionSource<bool>? _connectOutcomeTaskCompletionSource;

        /// <summary>
        /// The longest the next connect may take, in milliseconds, when shorter than the configured connect timeout.
        /// <see cref="UnsetConnectTimeoutMilliseconds"/> leaves the configured timeout alone.
        /// </summary>
        /// <remarks>Read and cleared when the next connect starts.</remarks>
        [PoolResettableMember]
        private uint _nextConnectTimeoutMilliseconds = UnsetConnectTimeoutMilliseconds;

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
        private bool _isLocallyPaired;

        /// <summary>
        /// The path the link to the host takes, or <see cref="NetworkConnectionType.NoConnection"/> while the link is not open over EOS.
        /// </summary>
        [PoolResettableMember]
        private NetworkConnectionType _networkConnectionType = NetworkConnectionType.NoConnection;

        /// <summary>
        /// The most detailed messages the transport logs, read from the transport's settings.
        /// </summary>
        /// <remarks>Read at each log site rather than kept, so a change to the settings applies at once; logs are cold paths.</remarks>
        private LoggerLevel _logLevel => ((EosTransport)Transport).Settings.LogLevel;

        /// <summary>
        /// The value of <see cref="_nextConnectTimeoutMilliseconds"/> when the next connect uses the configured timeout.
        /// </summary>
        internal const uint UnsetConnectTimeoutMilliseconds = 0;

        /// <summary>
        /// The value of <see cref="_connectDeadlineTimestamp"/> when no deadline applies.
        /// </summary>
        /// <remarks>The largest timestamp, so the deadline check never fires and needs no branch of its own.</remarks>
        private const long UnsetConnectDeadlineTimestamp = long.MaxValue;

        /// <summary>
        /// How long a connect the host closed before it opened waits before asking again, in milliseconds.
        /// </summary>
        private const long RedialDelayMilliseconds = 1000;

        /// <summary>
        /// How long a request waits for the host's answer before asking again on a fresh socket, in milliseconds.
        /// </summary>
        /// <remarks>Longer than a slow first join's signalling, which took about 10 seconds in one run, so a normal join is rarely asked twice; one that is still joins, through the host's refusal and a second redial.</remarks>
        private const long NoAnswerRedialDelayMilliseconds = 12000;

        /// <summary>
        /// The most times one connect asks again on a fresh socket.
        /// </summary>
        /// <remarks>Two, so a request asked again for want of an answer can still be asked once more after the host refuses it for replacing the first.</remarks>
        private const int MaximumRedialCount = 2;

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

            if (_isLocallyPaired)
                return TryDisconnectLocallyPaired() ? ConnectionStateChangeResult.Success : ConnectionStateChangeResult.UnspecifiedError;

            bool isConnecting = State is LocalConnectionState.Connecting;

            CloseLink();

            if (isConnecting)
            {
                ConnectionStateChangeResult connectionStateChangeResult = TransportManager.SetLocalConnectionState(NetworkRole.Client, LocalConnectionState.Disconnected, Connection);

                return connectionStateChangeResult is ConnectionStateChangeResult.Success ? ConnectionStateChangeResult.Success : ConnectionStateChangeResult.UnspecifiedError;
            }

            return TryDriveLocalStateTo(NetworkRole.Client, LocalConnectionState.Disconnected) ? ConnectionStateChangeResult.Success : ConnectionStateChangeResult.UnspecifiedError;
        }

        /// <summary>
        /// Leaves this peer's own server and walks the client's state down.
        /// </summary>
        /// <returns><see langword="true"/> when the client reached Disconnected.</returns>
        /// <remarks>A link the engine has yet to walk down, such as one whose server dropped it in process, is walked down here too.</remarks>
        internal bool TryDisconnectLocallyPaired()
        {
            DisconnectLocallyPaired();

            return TryDriveLocalStateTo(NetworkRole.Client, LocalConnectionState.Disconnected);
        }

        /// <summary>
        /// Ends the in-process pairing from the server's side, which has dropped this peer's own client or heard its link drop.
        /// </summary>
        /// <remarks>The link is dropped once the packets the server already handed over, a kick's reason among them, have dispatched; they stay queued for the next receive.</remarks>
        internal void NotifyLocalPairingStopped()
        {
            if (!_isLocallyPaired)
                return;

            _isLocallyPaired = false;

            if (State is LocalConnectionState.Connected)
                DeferLocalClientLinkDrop();
        }

        /// <summary>
        /// Takes a packet this peer's own server sent its paired client, for the next receive.
        /// </summary>
        /// <param name="incomingPacket">The packet, owning its payload.</param>
        internal void EnqueueLocalPacket(IncomingPacket incomingPacket) => IncomingPackets.Enqueue(incomingPacket);

        /// <summary>
        /// Gets a task that completes with whether the current connect reached Connected.
        /// </summary>
        /// <returns>The current connect's outcome, or a completed task saying whether this socket is Connected when no connect over EOS is under way.</returns>
        internal Task<bool> GetConnectOutcomeAsync() => _connectOutcomeTaskCompletionSource?.Task ?? Task.FromResult(State is LocalConnectionState.Connected);

        /// <summary>
        /// Shortens the next connect's timeout.
        /// </summary>
        /// <param name="timeoutMilliseconds">The longest the next connect may take, used only when shorter than the configured timeout; <see cref="UnsetConnectTimeoutMilliseconds"/> leaves it alone.</param>
        internal void SetNextConnectTimeout(uint timeoutMilliseconds) => _nextConnectTimeoutMilliseconds = timeoutMilliseconds;

        /// <summary>
        /// Gets the path the link to the host takes.
        /// </summary>
        /// <param name="networkConnectionType">The path the link takes, or <see cref="NetworkConnectionType.NoConnection"/> when this returns false.</param>
        /// <returns><see langword="false"/> while this client is paired in process with its own server, or while no link to the host is open over EOS.</returns>
        internal bool TryGetNetworkConnectionType(out NetworkConnectionType networkConnectionType)
        {
            networkConnectionType = _networkConnectionType;

            return !_isLocallyPaired && _networkConnectionType is not NetworkConnectionType.NoConnection;
        }

        /// <summary>
        /// Starts connecting to the host, returning at once with this socket Connecting.
        /// </summary>
        /// <returns>The result of the state change.</returns>
        /// <remarks>The connect timeout starts here, so it also bounds the wait for the platform provider to become ready.</remarks>
        protected override Task<ConnectionStateChangeResult> ConnectAsync()
        {
            uint nextConnectTimeoutMilliseconds = _nextConnectTimeoutMilliseconds;
            _nextConnectTimeoutMilliseconds = UnsetConnectTimeoutMilliseconds;
            IsLastConnectRefused = false;

            if (State is not LocalConnectionState.Disconnected)
                return GetResultTask(ConnectionStateChangeResult.AlreadyInState);

            EosTransport eosTransport = (EosTransport)Transport;
            EosServerSocket serverSocket = eosTransport.ServerSocket;

            /* Fresh Connections, so a new link carries none of the last one's ticks or authentication. A pure client still needs the server
             * socket's Connection to attribute inbound packets to, and it has to start clean too; a running server keeps its own. */
            RecycleConnection();
            serverSocket.RecycleStandInUnlessHosting();

            ReturnPackets(IncomingPackets);

            /* A peer running its own server only ever joins that server, so a target left over from an earlier join is ignored rather than dialled. */
            if (serverSocket.IsListening)
            {
                if (eosTransport.PlatformProvider?.LocalUserId is not { } localUserId)
                {
                    EosLog.LogError<EosClientSocket>(_logLevel, $"The [{nameof(EosTransport)}.{nameof(EosTransport.PlatformProvider)}] must be set and logged in before this peer's client joins its own server.");

                    return GetResultTask(ConnectionStateChangeResult.UnspecifiedError);
                }

                if (eosTransport.HostUserId is not null && eosTransport.HostUserId != localUserId)
                    EosLog.LogWarning<EosClientSocket>(_logLevel, $"Ignoring [{nameof(EosTransport)}.{nameof(EosTransport.HostUserId)}] because this peer is running a server, whose client joins it. Stop the server first to join another host.");

                return GetResultTask(ConnectLocallyPaired(serverSocket, localUserId));
            }

            if (eosTransport.PlatformProvider is null || (eosTransport.HostUserId is null && string.IsNullOrWhiteSpace(eosTransport.Settings.HostUserIdText)))
            {
                EosLog.LogError<EosClientSocket>(_logLevel, $"Set [{nameof(EosTransport)}.{nameof(EosTransport.PlatformProvider)}], and either [{nameof(EosTransport)}.{nameof(EosTransport.HostUserId)}] or [{nameof(EosTransportSettings)}.{nameof(EosTransportSettings.HostUserIdText)}], before connecting a client.");

                return GetResultTask(ConnectionStateChangeResult.UnspecifiedError);
            }

            _platformProvider = eosTransport.PlatformProvider;
            /* Left null when only the text names the host: parsing it calls into the native EOS library, so it waits for the provider to be ready in TryOpenLink. */
            _hostUserId = eosTransport.HostUserId;
            _authorityStandIn = eosTransport.ServerSocket.Connection;
            _connectDeadlineTimestamp = GetConnectDeadlineTimestamp(eosTransport.Configuration, nextConnectTimeoutMilliseconds);
            _connectOutcomeTaskCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);

            if (TransportManager.SetLocalConnectionState(NetworkRole.Client, LocalConnectionState.Connecting, Connection) is not ConnectionStateChangeResult.Success)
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
            if (_isLocallyPaired)
            {
                if (State is LocalConnectionState.Connected && ((EosTransport)Transport).ServerSocket.TryReceiveLocalPacket(outgoingPacket))
                    Managers.Transports.TransportManager.NotifyPacketOffloaded(outgoingPacket);
                else
                    Managers.Transports.TransportManager.NotifyPacketFailed(outgoingPacket);

                return;
            }

            /* A dropped link stays Connected until its deferred drop runs, with the host already forgotten. */
            if (State is not LocalConnectionState.Connected || _hostUserId is null)
            {
                Managers.Transports.TransportManager.NotifyPacketFailed(outgoingPacket);

                return;
            }

            if (_p2pSocket.TrySendPacket(_hostUserId, outgoingPacket.Channel, outgoingPacket.Payload, out bool isReliableStreamBroken))
            {
                Managers.Transports.TransportManager.NotifyPacketOffloaded(outgoingPacket);

                return;
            }

            Managers.Transports.TransportManager.NotifyPacketFailed(outgoingPacket);

            if (isReliableStreamBroken)
            {
                EosLog.LogError<EosClientSocket>(_logLevel, "A reliable payload to the host failed part way. Closing the connection.");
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

            if (_isLocallyPaired)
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
                        _noAnswerRedialTimestamp = UnsetConnectDeadlineTimestamp;
                        _networkConnectionType = peerEvent.NetworkConnectionType;

                        EosLog.LogInformation<EosClientSocket>(_logLevel, $"The EOS connection to the host opened over a [{_networkConnectionType}] path.");

                        /* One step from Connecting: the state walk assumes it starts Disconnected, so it would pass through Disconnecting and Disconnected first. */
                        if (TransportManager.SetLocalConnectionState(NetworkRole.Client, LocalConnectionState.Connected, Connection) is not ConnectionStateChangeResult.Success)
                        {
                            FailConnect();

                            return;
                        }

                        SettleConnectOutcome(isConnected: true);

                        break;
                    case EosP2PSocket.PeerEventKind.ConnectionReestablished:
                        if (_networkConnectionType is not NetworkConnectionType.NoConnection && _networkConnectionType != peerEvent.NetworkConnectionType)
                            EosLog.LogInformation<EosClientSocket>(_logLevel, $"The EOS connection to the host was restored and moved from [{_networkConnectionType}] to [{peerEvent.NetworkConnectionType}].");
                        else
                            EosLog.LogInformation<EosClientSocket>(_logLevel, "The EOS connection to the host was restored.");

                        /* Only a Connected link records a path, since a restore while Connecting is not a link this socket has reported yet. */
                        if (State is LocalConnectionState.Connected)
                            _networkConnectionType = peerEvent.NetworkConnectionType;

                        break;
                    case EosP2PSocket.PeerEventKind.ConnectionInterrupted:
                        EosLog.LogWarning<EosClientSocket>(_logLevel, "The EOS connection to the host was interrupted; EOS is trying to restore it.");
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
                if (State is LocalConnectionState.Connecting && _redialCount < MaximumRedialCount)
                {
                    EosLog.LogInformation<EosClientSocket>(_logLevel, $"The host closed the connection before it opened: [{hostConnectionClosedReason}]. Asking again on a fresh socket.");
                    _isHostClosureSeen = true;
                    ScheduleRedial();
                }
                else
                {
                    if (State is LocalConnectionState.Connecting)
                        IsLastConnectRefused = true;

                    DropLink(hostConnectionClosedReason);
                }

                return;
            }

            long timestamp = Stopwatch.GetTimestamp();

            /* EOS raises no notification for a request the host never answers, so it is timed here. */
            if (timestamp >= _noAnswerRedialTimestamp)
            {
                EosLog.LogInformation<EosClientSocket>(_logLevel, $"The host has not answered in [{NoAnswerRedialDelayMilliseconds / 1000}] seconds. Asking again on a fresh socket.");
                ScheduleRedial();
            }

            if (timestamp >= _redialTimestamp)
            {
                _redialTimestamp = UnsetConnectDeadlineTimestamp;

                if (!TryOpenLink())
                {
                    FailConnect();

                    return;
                }
            }

            /* EOS raises no notification for a slow connect, so the deadline is checked here, on every pass while Connecting.
             * Once Connected the deadline is unset and this never fires; EOS then times the link out itself and reports it closed. */
            if (timestamp >= _connectDeadlineTimestamp)
            {
                if (State is LocalConnectionState.Connecting && _isHostClosureSeen)
                    IsLastConnectRefused = true;

                DropLink(ConnectionClosedReason.TimedOut);
            }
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
                EosLog.LogError<EosClientSocket>(_logLevel, "The EOS platform provider reported ready without a platform or a logged-in user.");

                return false;
            }

            EosTransport eosTransport = (EosTransport)Transport;
            _hostUserId ??= ParseHostUserIdText(eosTransport.Settings.HostUserIdText, _logLevel);

            if (_hostUserId is null)
                return false;

            if (localUserId == _hostUserId)
            {
                EosLog.LogError<EosClientSocket>(_logLevel, "A client cannot connect to this peer's own user over EOS. Start this peer's server first, and its client joins it in process.");

                return false;
            }

            if (!_p2pSocket.TryOpen(platformInterface, localUserId, eosTransport.Settings, isListeningForConnectionRequests: false))
                return false;

            eosTransport.QueryNatTypeIfUnknown();

            if (!_p2pSocket.TryConnect(_hostUserId))
                return false;

            if (_redialCount < MaximumRedialCount)
                _noAnswerRedialTimestamp = Stopwatch.GetTimestamp() + NoAnswerRedialDelayMilliseconds * Stopwatch.Frequency / 1000;

            return true;
        }

        /// <summary>
        /// Pairs the client with this peer's own running server.
        /// </summary>
        /// <param name="serverSocket">This peer's server socket.</param>
        /// <param name="localUserId">This peer's Product User ID.</param>
        /// <returns>The result of the start.</returns>
        /// <remarks>The pairing is recorded before the server admits the client, because admitting it runs its authentication synchronously, and anything sent from there must find this socket already paired.</remarks>
        private ConnectionStateChangeResult ConnectLocallyPaired(EosServerSocket serverSocket, ProductUserId localUserId)
        {
            if (!TryDriveLocalStateTo(NetworkRole.Client, LocalConnectionState.Connected))
            {
                TransportManager.SetLocalConnectionState(NetworkRole.Client, LocalConnectionState.Disconnected, Connection);

                return ConnectionStateChangeResult.UnspecifiedError;
            }

            _isLocallyPaired = true;

            if (serverSocket.TryPairLocalClient(localUserId))
                return ConnectionStateChangeResult.Success;

            TryDisconnectLocallyPaired();

            return ConnectionStateChangeResult.UnspecifiedError;
        }

        /// <summary>
        /// Ends the in-process pairing, telling the server its own client left while the client's Connection still names its roster entry.
        /// </summary>
        private void DisconnectLocallyPaired()
        {
            _isLocallyPaired = false;
            ReturnPackets(IncomingPackets);

            ((EosTransport)Transport).ServerSocket.UnpairLocalClient();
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

            EosLog.LogInformation<EosClientSocket>(_logLevel, $"The connection to the host closed: [{connectionClosedReason}].");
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
        /// Closes the EOS side of a connect the host refused or has not answered, and schedules the request again on a fresh socket.
        /// </summary>
        /// <remarks>The connect stays Connecting, so its deadline still bounds the redial; nothing is reported to the game unless the connect times out.</remarks>
        private void ScheduleRedial()
        {
            _redialCount++;
            _noAnswerRedialTimestamp = UnsetConnectDeadlineTimestamp;
            _p2pSocket.Close();
            _redialTimestamp = Stopwatch.GetTimestamp() + RedialDelayMilliseconds * Stopwatch.Frequency / 1000;
        }

        /// <summary>
        /// Closes the link and returns this socket straight to Disconnected.
        /// </summary>
        private void FailConnect()
        {
            CloseLink();

            TransportManager.SetLocalConnectionState(NetworkRole.Client, LocalConnectionState.Disconnected, Connection);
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
            _redialTimestamp = UnsetConnectDeadlineTimestamp;
            _noAnswerRedialTimestamp = UnsetConnectDeadlineTimestamp;
            _redialCount = 0;
            _isHostClosureSeen = false;
            _nextConnectTimeoutMilliseconds = UnsetConnectTimeoutMilliseconds;
            _isPlatformProviderReadyPending = false;
            _networkConnectionType = NetworkConnectionType.NoConnection;

            SettleConnectOutcome(isConnected: false);
        }

        /// <summary>
        /// Completes the current connect's outcome, if one is waiting, and forgets it.
        /// </summary>
        /// <param name="isConnected">True when the connect reached Connected.</param>
        /// <remarks>Forgotten before it completes, so nothing an awaiting caller does can see it again.</remarks>
        private void SettleConnectOutcome(bool isConnected)
        {
            TaskCompletionSource<bool>? connectOutcomeTaskCompletionSource = _connectOutcomeTaskCompletionSource;
            _connectOutcomeTaskCompletionSource = null;

            connectOutcomeTaskCompletionSource?.TrySetResult(isConnected);
        }

        /// <summary>
        /// Records that the platform provider has become ready, for the receive pass to open the link.
        /// </summary>
        /// <param name="eosPlatformProvider">The provider that became ready.</param>
        private void OnPlatformProviderReady(IEosPlatformProvider eosPlatformProvider) => _isPlatformProviderReadyPending = true;

        /// <summary>
        /// Turns <see cref="EosTransportSettings.HostUserIdText"/> into the host's Product User ID, logging an error when the text is not one.
        /// </summary>
        /// <param name="hostUserIdText">The host's Product User ID as text.</param>
        /// <param name="logLevel">The most detailed messages the transport logs.</param>
        /// <returns>The host's Product User ID, or <see langword="null"/> when the text is empty or is not a valid ID.</returns>
        /// <remarks>Called from <see cref="TryOpenLink"/>, once the platform provider is ready and so the native EOS library is loaded.</remarks>
        private static ProductUserId? ParseHostUserIdText(string? hostUserIdText, LoggerLevel logLevel)
        {
            if (string.IsNullOrWhiteSpace(hostUserIdText))
                return null;

            ProductUserId? hostUserId = ProductUserId.FromString(hostUserIdText.Trim());

            if (hostUserId is not null && hostUserId.IsValid())
                return hostUserId;

            EosLog.LogError<EosClientSocket>(logLevel, $"[{hostUserIdText}] in [{nameof(EosTransportSettings)}.{nameof(EosTransportSettings.HostUserIdText)}] is not a Product User ID.");

            return null;
        }

        /// <summary>
        /// Gets the <see cref="Stopwatch"/> timestamp at which a connect starting now gives up.
        /// </summary>
        /// <param name="configuration">The transport's configuration.</param>
        /// <param name="timeoutMilliseconds">A shorter limit for this connect, or <see cref="UnsetConnectTimeoutMilliseconds"/> for none.</param>
        /// <returns>The earlier of the two deadlines, or <see cref="UnsetConnectDeadlineTimestamp"/> when every timeout is unset.</returns>
        /// <remarks>An unset Configuration.ConnectingTimeoutSeconds falls back to Configuration.ConnectedTimeoutSeconds, as Nucleus documents.</remarks>
        private static long GetConnectDeadlineTimestamp(Configuration configuration, uint timeoutMilliseconds)
        {
            ushort timeoutSeconds = configuration.ConnectingTimeoutSeconds is Transport.UnsetTimeout ? configuration.ConnectedTimeoutSeconds : configuration.ConnectingTimeoutSeconds;
            long timestamp = Stopwatch.GetTimestamp();
            long deadlineTimestamp = timeoutSeconds is Transport.UnsetTimeout ? UnsetConnectDeadlineTimestamp : timestamp + timeoutSeconds * Stopwatch.Frequency;

            if (timeoutMilliseconds is UnsetConnectTimeoutMilliseconds)
                return deadlineTimestamp;

            return Math.Min(deadlineTimestamp, timestamp + timeoutMilliseconds * Stopwatch.Frequency / 1000);
        }

        /// <inheritdoc/>
        /// <remarks>Closes the link as a safety net for a socket returned while connecting or connected. Runs before the base, which clears the manager references.</remarks>
        public override void OnReturn()
        {
            CloseLink();
            ReturnPackets(IncomingPackets);

            _isLocallyPaired = false;
            IsLastConnectRefused = false;

            base.OnReturn();
        }
    }
}
