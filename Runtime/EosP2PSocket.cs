#nullable enable annotations
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using CodeBoost.Logging;
using CodeBoost.Performance;
using Epic.OnlineServices;
using Epic.OnlineServices.P2P;
using Epic.OnlineServices.Platform;
using Nucleus.Transports;

namespace Nucleus.Integrations.EOS
{
    /// <summary>
    /// The EOS side of one Nucleus socket: one local user listening and connecting on one socket name.
    /// </summary>
    /// <remarks>
    /// Shared by <see cref="EosServerSocket"/> and <see cref="EosClientSocket"/> so every P2P call lives in one place and the sockets deal only in Nucleus state.
    /// It is not pooled itself: each socket owns one instance for its whole life and resets it with <see cref="Close"/>.
    /// </remarks>
    internal sealed class EosP2PSocket
    {
        /// <summary>
        /// The connection notifications EOS raised, awaiting the receive pass that applies them.
        /// </summary>
        /// <remarks>
        /// A plain Queue: EOS raises its notifications inside the platform's Tick, which must run on the thread that runs the network loop (see <see cref="IEosPlatformProvider"/>), so the producer and the consumer share one thread.
        /// </remarks>
        private readonly Queue<PeerEvent> _peerEvents = new();

        /// <summary>
        /// The P2P interface of the open platform, or <see langword="null"/> while this is closed.
        /// </summary>
        private P2PInterface? _p2pInterface;

        /// <summary>
        /// The local user this is open for, or <see langword="null"/> while this is closed.
        /// </summary>
        private ProductUserId? _localUserId;

        /// <summary>
        /// The socket of this side's own session: a client's socket name followed by its session suffix, or the default value on a listening server and while this is closed.
        /// </summary>
        private SocketId _socketId;

        /// <summary>
        /// The base socket name from the settings, which a client session's socket name starts with, or <see langword="null"/> while this is closed.
        /// </summary>
        private string? _baseSocketName;

        /// <summary>
        /// The socket each peer's current session uses, keyed by the native handle of the peer's Product User ID.
        /// </summary>
        /// <remarks>
        /// Set when a connection is accepted or requested, and replaced when the peer's next session asks to connect; removed once the peer's closure is applied.
        /// Sends, closes and queue clears go to the peer's current socket, and the sockets drop notifications from any other socket of the peer, such as a previous session's link EOS still holds (see <see cref="IsCurrentSocket"/>).
        /// </remarks>
        private readonly Dictionary<IntPtr, SocketId> _socketIdsByRemoteUserHandle = new();

        /// <summary>
        /// The id of the connection request notification, or <see cref="Common.INVALID_NOTIFICATIONID"/> when it is not bound.
        /// </summary>
        private ulong _connectionRequestNotificationId = Common.INVALID_NOTIFICATIONID;

        /// <summary>
        /// The id of the connection established notification, or <see cref="Common.INVALID_NOTIFICATIONID"/> when it is not bound.
        /// </summary>
        private ulong _connectionEstablishedNotificationId = Common.INVALID_NOTIFICATIONID;

        /// <summary>
        /// The id of the connection interrupted notification, or <see cref="Common.INVALID_NOTIFICATIONID"/> when it is not bound.
        /// </summary>
        private ulong _connectionInterruptedNotificationId = Common.INVALID_NOTIFICATIONID;

        /// <summary>
        /// The id of the connection closed notification, or <see cref="Common.INVALID_NOTIFICATIONID"/> when it is not bound.
        /// </summary>
        private ulong _connectionClosedNotificationId = Common.INVALID_NOTIFICATIONID;

        /// <summary>
        /// The one buffer every packet passes through: framed into on a reliable send, and received into before its payload is copied out.
        /// </summary>
        /// <remarks>Both uses run on the network loop thread and finish inside the call, since EOS copies a sent packet before SendPacket returns.</remarks>
        private readonly byte[] _packetBuffer = new byte[EosTransportSettings.MaximumTransmissionUnit];

        /// <summary>
        /// The reliable payloads each peer has sent part of, keyed by the native handle of the peer's Product User ID.
        /// </summary>
        /// <remarks>
        /// Keyed by the handle rather than the ProductUserId, because the receive pass reuses one ProductUserId object for every packet and must never store it.
        /// Each array is rented from <see cref="TrackedArrayPool{T0}"/> once, at the length the payload's first piece declares, and returned when the payload completes into a packet the engine returns, or when the peer is released.
        /// </remarks>
        private readonly Dictionary<IntPtr, Reassembly> _reassembliesByRemoteUserHandle = new();

        /// <summary>
        /// The native handles of the peers this socket closed mid-send whose closure the engine has not been told of yet.
        /// </summary>
        /// <remarks>Sends to them fail without reaching EOS, so the rest of the flush that broke the link does not log a refusal per packet.</remarks>
        private readonly HashSet<IntPtr> _closingRemoteUserHandles = new();

        /// <summary>
        /// How many packets EOS has refused for each peer since it last accepted one, keyed by the native handle of the peer's Product User ID.
        /// </summary>
        /// <remarks>
        /// Only a peer's first refusal is logged, so a full queue refusing packet after packet builds one log line rather than one per packet.
        /// The count is reported when EOS accepts a packet for the peer again.
        /// </remarks>
        private readonly Dictionary<IntPtr, uint> _refusedPacketCountsByRemoteUserHandle = new();

        /// <summary>
        /// The native handles of the peers whose malformed reliable packets have already been logged since they connected.
        /// </summary>
        /// <remarks>A peer that keeps sending malformed packets is logged once per connection, so it cannot make this peer build a log line, and decode its Product User ID, for every packet.</remarks>
        private readonly HashSet<IntPtr> _malformedRemoteUserHandles = new();

        /// <summary>
        /// How many receive calls in a row EOS has failed, other than by having nothing waiting.
        /// </summary>
        /// <remarks>Only the first failure is logged, since a failing EOS would otherwise log every tick; the count is reported when a packet is received again.</remarks>
        private uint _receiveFailureCount;

        /// <summary>
        /// The most detailed messages this socket logs, taken from the settings it was last opened with.
        /// </summary>
        /// <remarks>Set at the start of <see cref="TryOpen"/> and deliberately kept across <see cref="Close"/>, so the close and its leftover reports still honor it.</remarks>
        private LoggerLevel _logLevel = LoggerLevel.Information;

        /// <summary>
        /// The ProductUserId EOS writes each received packet's sender into, reused so receiving creates no object per packet.
        /// </summary>
        /// <remarks>Its handle changes with every packet, so it is only ever compared, never kept.</remarks>
        private ProductUserId? _receivedRemoteUserId;

        /// <summary>
        /// The SocketId EOS writes each received packet's socket name into, reused so an unchanged name is not decoded again.
        /// </summary>
        private SocketId _receivedSocketId;

        /// <summary>
        /// The bytes at the head of every reliable packet that say how it frames its payload.
        /// </summary>
        private const int ReliableHeaderLength = 1;

        /// <summary>
        /// The reliable header of a packet that carries a whole payload.
        /// </summary>
        private const byte WholeReliableHeader = 0;

        /// <summary>
        /// The reliable header of a packet that carries a middle piece of a payload, with more pieces to follow.
        /// </summary>
        private const byte PieceReliableHeader = 1;

        /// <summary>
        /// The reliable header of a packet that carries the last piece of a payload.
        /// </summary>
        private const byte LastPieceReliableHeader = 2;

        /// <summary>
        /// The reliable header of a packet that carries the first piece of a payload, followed by the payload's whole length in <see cref="PayloadLengthLength"/> bytes, little endian.
        /// </summary>
        /// <remarks>The length lets the receiver rent the reassembly array once, at its final size, instead of growing it as the pieces arrive.</remarks>
        private const byte FirstPieceReliableHeader = 3;

        /// <summary>
        /// The bytes after <see cref="FirstPieceReliableHeader"/> that hold the payload's whole length.
        /// </summary>
        private const int PayloadLengthLength = 4;

        /// <summary>
        /// The largest reliable payload a peer may send in pieces; a longer one is dropped rather than held in memory.
        /// </summary>
        private const int MaximumReassembledBytes = 16 * 1024 * 1024;

        /// <summary>
        /// The sentence that closes the log line for a peer's first malformed reliable packet.
        /// </summary>
        private const string MalformedPacketsQuietedText = "Any further malformed packets from this peer are dropped without a log line until its connection closes.";

        /// <summary>
        /// Applies the transport's settings to the platform and starts listening for connection notifications.
        /// </summary>
        /// <param name="platformInterface">The EOS platform to open on.</param>
        /// <param name="localUserId">The logged-in local user to open for.</param>
        /// <param name="eosTransportSettings">The settings holding the socket name, the relay mode and the queue sizes.</param>
        /// <param name="isListeningForConnectionRequests">True for a server, which hears every socket and answers connection requests; false for a client, which opens a socket of its own for this session.</param>
        /// <returns>True when every call succeeded; false after logging the failure, with this left closed.</returns>
        /// <remarks>
        /// Any previous opening is closed first.
        /// A client's socket name is the settings' name followed by <see cref="EosTransportSettings.SessionSuffixLength"/> random characters, new on every opening (see <see cref="EosTransportSettings.SocketName"/>).
        /// A server's notifications are not filtered by socket, since each client session has its own; requests on names that are not a session of the settings' name are left to whatever else owns them.
        /// </remarks>
        internal bool TryOpen(PlatformInterface platformInterface, ProductUserId localUserId, EosTransportSettings eosTransportSettings, bool isListeningForConnectionRequests)
        {
            _logLevel = eosTransportSettings.LogLevel;

            Close();

            string socketName = eosTransportSettings.SocketName;

            if (!EosTransportSettings.IsValidSocketName(socketName))
            {
                EosLog.LogError<EosP2PSocket>(_logLevel, $"The EOS socket name [{socketName}] must hold between 1 and [{EosTransportSettings.MaximumSocketNameLength}] letters and digits.");

                return false;
            }

            P2PInterface? p2pInterface = platformInterface.GetP2PInterface();

            if (p2pInterface is null)
            {
                EosLog.LogError<EosP2PSocket>(_logLevel, "The EOS platform returned no P2P interface.");

                return false;
            }

            if (!TryApplySettings(new EosP2PSettingsTarget(p2pInterface), eosTransportSettings))
                return false;

            _p2pInterface = p2pInterface;
            _localUserId = localUserId;
            _baseSocketName = socketName;

            /* A server hears every socket, so its notifications carry no filter; a client hears only its own session's socket. */
            SocketId? notificationSocketId = null;

            if (!isListeningForConnectionRequests)
            {
                _socketId = new() { SocketName = $"{socketName}{Guid.NewGuid().ToString("N").Substring(0, EosTransportSettings.SessionSuffixLength)}" };
                notificationSocketId = _socketId;
            }

            _receivedSocketId = new() { SocketName = isListeningForConnectionRequests ? socketName : _socketId.SocketName };

            if (isListeningForConnectionRequests)
            {
                AddNotifyPeerConnectionRequestOptions addNotifyPeerConnectionRequestOptions = new() { LocalUserId = localUserId, SocketId = null };
                _connectionRequestNotificationId = p2pInterface.AddNotifyPeerConnectionRequest(ref addNotifyPeerConnectionRequestOptions, clientData: null, OnConnectionRequested);
            }

            AddNotifyPeerConnectionEstablishedOptions addNotifyPeerConnectionEstablishedOptions = new() { LocalUserId = localUserId, SocketId = notificationSocketId };
            _connectionEstablishedNotificationId = p2pInterface.AddNotifyPeerConnectionEstablished(ref addNotifyPeerConnectionEstablishedOptions, clientData: null, OnConnectionEstablished);

            AddNotifyPeerConnectionInterruptedOptions addNotifyPeerConnectionInterruptedOptions = new() { LocalUserId = localUserId, SocketId = notificationSocketId };
            _connectionInterruptedNotificationId = p2pInterface.AddNotifyPeerConnectionInterrupted(ref addNotifyPeerConnectionInterruptedOptions, clientData: null, OnConnectionInterrupted);

            AddNotifyPeerConnectionClosedOptions addNotifyPeerConnectionClosedOptions = new() { LocalUserId = localUserId, SocketId = notificationSocketId };
            _connectionClosedNotificationId = p2pInterface.AddNotifyPeerConnectionClosed(ref addNotifyPeerConnectionClosedOptions, clientData: null, OnConnectionClosed);

            bool isRequestNotificationMissing = isListeningForConnectionRequests && _connectionRequestNotificationId is Common.INVALID_NOTIFICATIONID;

            if (isRequestNotificationMissing || _connectionEstablishedNotificationId is Common.INVALID_NOTIFICATIONID || _connectionInterruptedNotificationId is Common.INVALID_NOTIFICATIONID || _connectionClosedNotificationId is Common.INVALID_NOTIFICATIONID)
            {
                EosLog.LogError<EosP2PSocket>(_logLevel, $"EOS refused a connection notification for the socket name [{socketName}].");
                Close();

                return false;
            }

            return true;
        }

        /// <summary>
        /// Takes the oldest connection notification EOS raised.
        /// </summary>
        /// <param name="peerEvent">The notification taken.</param>
        /// <returns>False when no notification is waiting.</returns>
        internal bool TryDequeuePeerEvent(out PeerEvent peerEvent) => _peerEvents.TryDequeue(out peerEvent);

        /// <summary>
        /// Accepts a connection request a peer made on one of its session sockets, making that socket the peer's current one.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer, an object this may keep.</param>
        /// <param name="socketName">The socket name the request came on.</param>
        /// <returns>True when EOS took the call; false after logging its refusal.</returns>
        /// <remarks>Only called by a server, while this is open. A socket the peer used before stays open until the caller closes it, and is no longer this peer's current one.</remarks>
        internal bool TryAcceptConnection(ProductUserId remoteUserId, string socketName) => TryAcceptConnection(remoteUserId, new SocketId { SocketName = socketName });

        /// <summary>
        /// Requests a connection with a peer on this side's own session socket.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer, an object this may keep.</param>
        /// <returns>True when EOS took the call; false after logging its refusal.</returns>
        /// <remarks>Only called by a client, while this is open.</remarks>
        internal bool TryConnect(ProductUserId remoteUserId) => TryAcceptConnection(remoteUserId, _socketId);

        /// <summary>
        /// Tells whether a socket name is the one a peer's current session uses.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <param name="socketName">The socket name a notification came on.</param>
        /// <returns>True when the peer has a current socket and it has this name.</returns>
        internal bool IsCurrentSocket(ProductUserId remoteUserId, string? socketName) => _socketIdsByRemoteUserHandle.TryGetValue(remoteUserId.InnerHandle, out SocketId socketId) && socketId.SocketName == socketName;

        /// <summary>
        /// Tells whether a socket name is a client session of the settings' socket name: that name followed by exactly <see cref="EosTransportSettings.SessionSuffixLength"/> lowercase hexadecimal characters.
        /// </summary>
        /// <param name="socketName">The socket name a connection request came on.</param>
        /// <returns>True for a session of this transport's socket name.</returns>
        /// <remarks>The suffix is checked as hexadecimal so another game's name that only starts with this one is not taken for a session of it.</remarks>
        internal bool IsSessionSocketName(string? socketName)
        {
            if (socketName is null || _baseSocketName is null || socketName.Length != _baseSocketName.Length + EosTransportSettings.SessionSuffixLength || !socketName.StartsWith(_baseSocketName, StringComparison.Ordinal))
                return false;

            for (int i = _baseSocketName.Length; i < socketName.Length; i++)
            {
                char character = socketName[i];

                if (character is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Sends a payload to a connected peer on the EOS channel that carries <paramref name="channel"/>.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <param name="channel">The Channel to send on.</param>
        /// <param name="payload">The bytes to send. EOS copies them before this returns.</param>
        /// <param name="isReliableStreamBroken">True when a reliable payload failed after some of its pieces went out, so the peer would rebuild it wrongly and the connection must close.</param>
        /// <returns>True when EOS queued every packet; false after logging its refusal.</returns>
        /// <remarks>
        /// An unreliable payload goes out as it is, since Nucleus keeps those within the maximum transmission unit.
        /// A reliable one carries a one byte header and is split into pieces when it does not fit one packet; ReliableOrdered delivery keeps the pieces in order.
        /// The first piece's header is followed by the payload's whole length, so the receiver can rent its array once; the others only mark whether they are the last.
        /// Only called while this is open.
        /// </remarks>
        internal bool TrySendPacket(ProductUserId remoteUserId, Channel channel, ArraySegment<byte> payload, out bool isReliableStreamBroken)
        {
            isReliableStreamBroken = false;

            if (_closingRemoteUserHandles.Contains(remoteUserId.InnerHandle))
                return false;

            EosChannels.GetDelivery(channel, out PacketReliability packetReliability, out byte channelByte);

            if (packetReliability is not PacketReliability.ReliableOrdered)
                return TrySendRawPacket(remoteUserId, channelByte, packetReliability, payload);

            int sentLength = 0;

            /* A do loop, so an empty payload still sends its header. */
            do
            {
                int packetLength = WriteReliablePiece(_packetBuffer, payload, sentLength, out int pieceLength);

                if (!TrySendRawPacket(remoteUserId, channelByte, packetReliability, new(_packetBuffer, 0, packetLength)))
                {
                    isReliableStreamBroken = sentLength > 0;

                    return false;
                }

                sentLength += pieceLength;
            }
            while (sentLength < payload.Count);

            return true;
        }

        /// <summary>
        /// Takes the next complete payload any peer sent on its current socket.
        /// </summary>
        /// <param name="remoteUserId">The peer that sent it. The object is reused by the next call, so compare it or look it up, but never keep it.</param>
        /// <param name="channel">The Channel it arrived on.</param>
        /// <param name="payload">The payload, in an array rented from <see cref="TrackedArrayPool{T0}"/> that the engine returns once it has read it.</param>
        /// <returns>False when nothing more is waiting.</returns>
        /// <remarks>
        /// Packets from a peer with no current socket, on a channel byte this transport never sends on, or with a malformed reliable header are dropped.
        /// Packets are not told apart by socket name, so other EOS P2P traffic between the same users must use other channel numbers than <see cref="EosChannels"/>.
        /// A reliable piece is held until its payload's last piece arrives, so one call may read several packets.
        /// Only called while this is open.
        /// </remarks>
        internal bool TryReceivePacket(out ProductUserId remoteUserId, out Channel channel, out ArraySegment<byte> payload)
        {
            /* A connection handler earlier in the same receive pass may have shut the transport down. */
            if (_p2pInterface is null)
            {
                remoteUserId = default!;
                channel = default;
                payload = default;

                return false;
            }

            ReceivePacketOptions receivePacketOptions = new() { LocalUserId = _localUserId, MaxDataSizeBytes = (uint)_packetBuffer.Length, RequestedChannel = null };

            while (true)
            {
                Result result = _p2pInterface!.ReceivePacket(ref receivePacketOptions, ref _receivedRemoteUserId, ref _receivedSocketId, out byte channelByte, new(_packetBuffer), out uint bytesWritten);

                if (result is not Result.Success)
                {
                    if (result is not Result.NotFound && ++_receiveFailureCount == 1)
                        EosLog.LogWarning<EosP2PSocket>(_logLevel, $"EOS could not receive a packet: [{result}]. Further failures are counted, not logged, until a packet arrives.");

                    remoteUserId = default!;
                    channel = default;
                    payload = default;

                    return false;
                }

                if (_receiveFailureCount > 0)
                {
                    EosLog.LogInformation<EosP2PSocket>(_logLevel, $"EOS received a packet again after [{_receiveFailureCount}] failed receives.");
                    _receiveFailureCount = 0;
                }

                /* Attributed by sender rather than by socket name: the wrapper decodes a new string whenever the name differs from the last packet's, which on a host with several clients would allocate on almost every packet.
                 * A previous session's link is closed with its queue cleared as soon as the next session is accepted, so it has nothing left to deliver. */
                if (!_socketIdsByRemoteUserHandle.ContainsKey(_receivedRemoteUserId!.InnerHandle) || !EosChannels.TryGetChannel(channelByte, out channel))
                    continue;

                remoteUserId = _receivedRemoteUserId!;

                if (channel is Channel.Unreliable)
                {
                    payload = CopyOfPacketBuffer(_packetBuffer, offset: 0, (int)bytesWritten);

                    return true;
                }

                if (TryReassemble(_receivedRemoteUserId, _packetBuffer, (int)bytesWritten, out payload))
                    return true;
            }
        }

        /// <summary>
        /// Drops the part of a reliable payload a peer had sent, returning its array to the pool.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <remarks>Called whenever a peer's connection closes, so a later connection from it starts with nothing half built.</remarks>
        internal void ReleasePeer(ProductUserId remoteUserId)
        {
            if (!_reassembliesByRemoteUserHandle.TryGetValue(remoteUserId.InnerHandle, out Reassembly reassembly))
                return;

            _reassembliesByRemoteUserHandle.Remove(remoteUserId.InnerHandle);

            if (reassembly.Array is not null)
                TrackedArrayPool<byte>.Return(reassembly.Array, clearArray: false);
        }

        /// <summary>
        /// Releases a peer whose closure is being applied, forgetting its current socket, so sends to it reach EOS again if it reconnects.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <remarks>Kept apart from <see cref="ReleasePeer"/>, which a dropped reassembly also calls while the peer may still be closing.</remarks>
        internal void ReleaseClosedPeer(ProductUserId remoteUserId)
        {
            _socketIdsByRemoteUserHandle.Remove(remoteUserId.InnerHandle);
            _closingRemoteUserHandles.Remove(remoteUserId.InnerHandle);
            _malformedRemoteUserHandles.Remove(remoteUserId.InnerHandle);

            if (_refusedPacketCountsByRemoteUserHandle.Remove(remoteUserId.InnerHandle, out uint refusedPacketCount))
                EosLog.LogInformation<EosP2PSocket>(_logLevel, $"EOS refused [{refusedPacketCount}] packets for [{remoteUserId}] before its connection closed.");

            ReleasePeer(remoteUserId);
        }

        /// <summary>
        /// Drops every packet queued with a peer on its current socket and closes the connection there.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <remarks>
        /// Does nothing while this is closed, or for a peer with no current socket.
        /// The socket stays the peer's current one until the closure is applied (see <see cref="ReleaseClosedPeer"/>) or its next session is accepted, so the closure EOS reports is still recognised.
        /// </remarks>
        internal void CloseConnection(ProductUserId remoteUserId)
        {
            ReleasePeer(remoteUserId);

            if (_p2pInterface is null || !_socketIdsByRemoteUserHandle.TryGetValue(remoteUserId.InnerHandle, out SocketId socketId))
                return;

            CloseConnection(remoteUserId, socketId);
        }

        /// <summary>
        /// Refuses a connection request a peer made on a socket that is not, and will not become, its current one.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <param name="socketName">The socket name the request came on.</param>
        /// <remarks>Does nothing while this is closed.</remarks>
        internal void RefuseConnection(ProductUserId remoteUserId, string socketName)
        {
            if (_p2pInterface is null)
                return;

            CloseConnectionOptions closeConnectionOptions = new() { LocalUserId = _localUserId, RemoteUserId = remoteUserId, SocketId = new SocketId { SocketName = socketName } };
            Result result = _p2pInterface.CloseConnection(ref closeConnectionOptions);

            if (result is not Result.Success)
                EosLog.LogWarning<EosP2PSocket>(_logLevel, $"EOS could not refuse the connection request from [{remoteUserId}]: [{result}].");
        }

        /// <summary>
        /// Drops every packet queued with a peer on one socket and closes the connection there.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <param name="socketId">The socket to close.</param>
        private void CloseConnection(ProductUserId remoteUserId, SocketId socketId)
        {
            ClearPacketQueueOptions clearPacketQueueOptions = new() { LocalUserId = _localUserId, RemoteUserId = remoteUserId, SocketId = socketId };
            Result result = _p2pInterface!.ClearPacketQueue(ref clearPacketQueueOptions);

            if (result is not Result.Success)
                EosLog.LogWarning<EosP2PSocket>(_logLevel, $"EOS could not clear the packet queue with [{remoteUserId}]: [{result}].");

            CloseConnectionOptions closeConnectionOptions = new() { LocalUserId = _localUserId, RemoteUserId = remoteUserId, SocketId = socketId };
            result = _p2pInterface.CloseConnection(ref closeConnectionOptions);

            if (result is not Result.Success)
                EosLog.LogWarning<EosP2PSocket>(_logLevel, $"EOS could not close the connection with [{remoteUserId}]: [{result}].");
        }

        /// <summary>
        /// Closes the connection with a peer, and queues its closure for the next receive pass as though EOS had reported it.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <param name="connectionClosedReason">The reason the closure reports.</param>
        /// <remarks>
        /// For a close found mid-send, where the engine must not be told a peer has gone until the receive pass.
        /// The closure is queued before EOS is asked to close, because EOS reports its own closure, as closed by the local user, from inside that call, and the first one queued is the one the engine hears.
        /// Sends to the peer fail quietly from here until the closure is applied.
        /// </remarks>
        internal void CloseConnectionAndReport(ProductUserId remoteUserId, ConnectionClosedReason connectionClosedReason)
        {
            string? socketName = _socketIdsByRemoteUserHandle.TryGetValue(remoteUserId.InnerHandle, out SocketId socketId) ? socketId.SocketName : null;
            _peerEvents.Enqueue(new(PeerEventKind.ConnectionClosed, remoteUserId, socketName, connectionClosedReason, NetworkConnectionType.NoConnection));

            CloseConnection(remoteUserId);
            _closingRemoteUserHandles.Add(remoteUserId.InnerHandle);
        }

        /// <summary>
        /// Stops listening, closes every peer's current socket when this was listening for requests, and drops every notification not yet applied and every reliable payload not yet complete.
        /// </summary>
        /// <remarks>
        /// Safe to call when already closed.
        /// The notifications are removed before the connections close, so a closure this peer asked for is not reported to a socket that has already been reset.
        /// </remarks>
        internal void Close()
        {
            _peerEvents.Clear();

            foreach (Reassembly reassembly in _reassembliesByRemoteUserHandle.Values)
            {
                if (reassembly.Array is not null)
                    TrackedArrayPool<byte>.Return(reassembly.Array, clearArray: false);
            }

            _reassembliesByRemoteUserHandle.Clear();
            _closingRemoteUserHandles.Clear();

            foreach (uint refusedPacketCount in _refusedPacketCountsByRemoteUserHandle.Values)
                EosLog.LogInformation<EosP2PSocket>(_logLevel, $"EOS refused [{refusedPacketCount}] packets for a peer before this socket closed.");

            _refusedPacketCountsByRemoteUserHandle.Clear();
            _malformedRemoteUserHandles.Clear();
            _receiveFailureCount = 0;

            if (_p2pInterface is null)
                return;

            /* Only a listening socket owns every connection on the socket name. A client closes its one link through CloseConnection, so a peer that also hosts on this name keeps its own clients. */
            bool isListeningForConnectionRequests = _connectionRequestNotificationId is not Common.INVALID_NOTIFICATIONID;

            /* Each removal is contained on its own: see LogStaleCallbackTable. A throw that ended Close here would leave the socket open on a dead link. */
            if (isListeningForConnectionRequests)
            {
                try
                {
                    _p2pInterface.RemoveNotifyPeerConnectionRequest(_connectionRequestNotificationId);
                }
                catch (InvalidOperationException exception)
                {
                    LogStaleCallbackTable(_logLevel, exception);
                }

                _connectionRequestNotificationId = Common.INVALID_NOTIFICATIONID;
            }

            if (_connectionEstablishedNotificationId is not Common.INVALID_NOTIFICATIONID)
            {
                try
                {
                    _p2pInterface.RemoveNotifyPeerConnectionEstablished(_connectionEstablishedNotificationId);
                }
                catch (InvalidOperationException exception)
                {
                    LogStaleCallbackTable(_logLevel, exception);
                }

                _connectionEstablishedNotificationId = Common.INVALID_NOTIFICATIONID;
            }

            if (_connectionInterruptedNotificationId is not Common.INVALID_NOTIFICATIONID)
            {
                try
                {
                    _p2pInterface.RemoveNotifyPeerConnectionInterrupted(_connectionInterruptedNotificationId);
                }
                catch (InvalidOperationException exception)
                {
                    LogStaleCallbackTable(_logLevel, exception);
                }

                _connectionInterruptedNotificationId = Common.INVALID_NOTIFICATIONID;
            }

            if (_connectionClosedNotificationId is not Common.INVALID_NOTIFICATIONID)
            {
                try
                {
                    _p2pInterface.RemoveNotifyPeerConnectionClosed(_connectionClosedNotificationId);
                }
                catch (InvalidOperationException exception)
                {
                    LogStaleCallbackTable(_logLevel, exception);
                }

                _connectionClosedNotificationId = Common.INVALID_NOTIFICATIONID;
            }

            /* Each client session has a socket of its own, so closing every current socket closes every connection this server holds. */
            if (isListeningForConnectionRequests)
            {
                foreach (SocketId socketId in _socketIdsByRemoteUserHandle.Values)
                {
                    CloseConnectionsOptions closeConnectionsOptions = new() { LocalUserId = _localUserId, SocketId = socketId };
                    Result result = _p2pInterface.CloseConnections(ref closeConnectionsOptions);

                    if (result is not Result.Success)
                        EosLog.LogWarning<EosP2PSocket>(_logLevel, $"EOS could not close the connections on the socket name [{socketId.SocketName}]: [{result}].");
                }
            }

            _socketIdsByRemoteUserHandle.Clear();
            _p2pInterface = null;
            _localUserId = null;
            _baseSocketName = null;
            _socketId = default;
        }

        /// <summary>
        /// Adds a received reliable packet to its sender's payload.
        /// </summary>
        /// <param name="remoteUserId">The peer that sent the packet. Read only for its handle, and for a log line when the packet is malformed.</param>
        /// <param name="packetBuffer">The array EOS wrote the packet into, from its first byte.</param>
        /// <param name="packetLength">The bytes EOS wrote into <paramref name="packetBuffer"/>, header included.</param>
        /// <param name="payload">The completed payload.</param>
        /// <returns>True when the packet completed a payload; false when it was a piece with more to come, or was dropped.</returns>
        internal bool TryReassemble(ProductUserId remoteUserId, byte[] packetBuffer, int packetLength, out ArraySegment<byte> payload)
        {
            payload = default;

            IntPtr remoteUserHandle = remoteUserId.InnerHandle;

            if (packetLength < ReliableHeaderLength)
            {
                if (_malformedRemoteUserHandles.Add(remoteUserHandle))
                    EosLog.LogWarning<EosP2PSocket>(_logLevel, $"Dropped a reliable packet from [{remoteUserId}] that has no header. {MalformedPacketsQuietedText}");

                return false;
            }

            byte header = packetBuffer[0];
            int pieceLength = packetLength - ReliableHeaderLength;
            bool isReassembling = _reassembliesByRemoteUserHandle.TryGetValue(remoteUserHandle, out Reassembly reassembly);

            switch (header)
            {
                case WholeReliableHeader:
                    if (isReassembling)
                    {
                        if (_malformedRemoteUserHandles.Add(remoteUserHandle))
                            EosLog.LogWarning<EosP2PSocket>(_logLevel, $"Dropped an unfinished reliable payload from [{remoteUserId}], which sent a whole one before its last piece. {MalformedPacketsQuietedText}");

                        ReleasePeer(remoteUserId);
                    }

                    payload = CopyOfPacketBuffer(packetBuffer, ReliableHeaderLength, pieceLength);

                    return true;
                case FirstPieceReliableHeader:
                {
                    if (isReassembling)
                    {
                        if (_malformedRemoteUserHandles.Add(remoteUserHandle))
                            EosLog.LogWarning<EosP2PSocket>(_logLevel, $"Dropped an unfinished reliable payload from [{remoteUserId}], which started another before its last piece. {MalformedPacketsQuietedText}");

                        ReleasePeer(remoteUserId);
                    }

                    int firstPieceLength = pieceLength - PayloadLengthLength;

                    if (firstPieceLength < 0)
                    {
                        if (_malformedRemoteUserHandles.Add(remoteUserHandle))
                            EosLog.LogWarning<EosP2PSocket>(_logLevel, $"Dropped a reliable packet from [{remoteUserId}] whose first piece is too short to hold the payload's length. {MalformedPacketsQuietedText}");

                        return false;
                    }

                    int payloadLength = BinaryPrimitives.ReadInt32LittleEndian(packetBuffer.AsSpan(ReliableHeaderLength, PayloadLengthLength));

                    /* A payload that would not need splitting, or would end inside this packet, cannot be framed this way. */
                    if (payloadLength <= firstPieceLength || payloadLength > MaximumReassembledBytes)
                    {
                        if (_malformedRemoteUserHandles.Add(remoteUserHandle))
                            EosLog.LogWarning<EosP2PSocket>(_logLevel, $"Dropped a reliable payload from [{remoteUserId}] that declares [{payloadLength}] bytes, which is not between [{firstPieceLength + 1}] and [{MaximumReassembledBytes}]. {MalformedPacketsQuietedText}");

                        /* Its remaining pieces are skipped up to its last, so its tail is not taken for the start of the next payload. */
                        _reassembliesByRemoteUserHandle[remoteUserHandle] = default;

                        return false;
                    }

                    byte[] array = TrackedArrayPool<byte>.Rent(payloadLength);

                    Buffer.BlockCopy(packetBuffer, ReliableHeaderLength + PayloadLengthLength, array, 0, firstPieceLength);
                    _reassembliesByRemoteUserHandle[remoteUserHandle] = new(array, firstPieceLength, payloadLength);

                    return false;
                }
                case PieceReliableHeader:
                case LastPieceReliableHeader:
                {
                    bool isLastPiece = header is LastPieceReliableHeader;

                    if (!isReassembling)
                    {
                        if (_malformedRemoteUserHandles.Add(remoteUserHandle))
                            EosLog.LogWarning<EosP2PSocket>(_logLevel, $"Dropped a reliable piece from [{remoteUserId}] that no first piece started. {MalformedPacketsQuietedText}");

                        return false;
                    }

                    /* A payload already found malformed is skipped up to its last piece, so its tail is not taken for the start of the next. */
                    if (reassembly.Array is null)
                    {
                        if (isLastPiece)
                            _reassembliesByRemoteUserHandle.Remove(remoteUserHandle);

                        return false;
                    }

                    int reassembledLength = reassembly.Length + pieceLength;

                    /* Pieces that overrun the declared length, or a last piece that falls short of it, mean the stream is broken. */
                    if (reassembledLength > reassembly.PayloadLength || (isLastPiece && reassembledLength != reassembly.PayloadLength))
                    {
                        if (_malformedRemoteUserHandles.Add(remoteUserHandle))
                            EosLog.LogWarning<EosP2PSocket>(_logLevel, $"Dropped a reliable payload from [{remoteUserId}] whose pieces do not add up to the [{reassembly.PayloadLength}] bytes it declared. {MalformedPacketsQuietedText}");

                        ReleasePeer(remoteUserId);

                        if (!isLastPiece)
                            _reassembliesByRemoteUserHandle[remoteUserHandle] = default;

                        return false;
                    }

                    Buffer.BlockCopy(packetBuffer, ReliableHeaderLength, reassembly.Array, reassembly.Length, pieceLength);

                    if (!isLastPiece)
                    {
                        _reassembliesByRemoteUserHandle[remoteUserHandle] = new(reassembly.Array, reassembledLength, reassembly.PayloadLength);

                        return false;
                    }

                    /* The array now belongs to the packet, which the engine returns to the pool. */
                    _reassembliesByRemoteUserHandle.Remove(remoteUserHandle);
                    payload = new(reassembly.Array, 0, reassembledLength);

                    return true;
                }
                default:
                    if (_malformedRemoteUserHandles.Add(remoteUserHandle))
                        EosLog.LogWarning<EosP2PSocket>(_logLevel, $"Dropped a reliable packet from [{remoteUserId}] with the unknown header [{header}]. {MalformedPacketsQuietedText}");

                    return false;
            }
        }

        /// <summary>
        /// Writes the next packet of a reliable payload, its header and its piece, into <paramref name="packetBuffer"/>.
        /// </summary>
        /// <param name="packetBuffer">The array to write the packet into, as long as the maximum transmission unit.</param>
        /// <param name="payload">The whole payload.</param>
        /// <param name="sentLength">How many bytes of <paramref name="payload"/> earlier packets carried.</param>
        /// <param name="pieceLength">How many bytes of <paramref name="payload"/> this packet carries.</param>
        /// <returns>The length of the packet, header included.</returns>
        /// <remarks>A payload that fits one packet goes out whole; a longer one is split, and only its first piece carries the payload's length.</remarks>
        internal static int WriteReliablePiece(byte[] packetBuffer, ArraySegment<byte> payload, int sentLength, out int pieceLength)
        {
            bool isFirstPiece = sentLength == 0;
            bool isWhole = isFirstPiece && payload.Count <= packetBuffer.Length - ReliableHeaderLength;
            int headerLength = isFirstPiece && !isWhole ? ReliableHeaderLength + PayloadLengthLength : ReliableHeaderLength;

            pieceLength = Math.Min(packetBuffer.Length - headerLength, payload.Count - sentLength);

            if (isWhole)
            {
                packetBuffer[0] = WholeReliableHeader;
            }
            else if (isFirstPiece)
            {
                packetBuffer[0] = FirstPieceReliableHeader;
                BinaryPrimitives.WriteInt32LittleEndian(packetBuffer.AsSpan(ReliableHeaderLength, PayloadLengthLength), payload.Count);
            }
            else
            {
                packetBuffer[0] = sentLength + pieceLength == payload.Count ? LastPieceReliableHeader : PieceReliableHeader;
            }

            /* Skipped when empty, since an empty payload may have no array at all. */
            if (pieceLength > 0)
                Buffer.BlockCopy(payload.Array!, payload.Offset + sentLength, packetBuffer, headerLength, pieceLength);

            return headerLength + pieceLength;
        }

        /// <summary>
        /// Applies the relay control and the packet queue sizes to a P2P settings target.
        /// </summary>
        /// <typeparam name="T0">The target type, a struct in production so no allocation is made.</typeparam>
        /// <param name="target">The target to apply the settings to.</param>
        /// <param name="eosTransportSettings">The settings holding the relay mode and the queue sizes.</param>
        /// <returns>True when the settings were applied, or the relay control was disabled by the platform; false after logging a refusal.</returns>
        /// <remarks>A platform that does not allow the relay control to change is only warned about, and the queue sizes are still applied.</remarks>
        internal static bool TryApplySettings<T0>(T0 target, EosTransportSettings eosTransportSettings) where T0 : IEosP2PSettingsTarget
        {
            SetRelayControlOptions setRelayControlOptions = new() { RelayControl = eosTransportSettings.RelayControl };
            Result result = target.SetRelayControl(ref setRelayControlOptions);

            if (result is Result.Disabled)
            {
                EosLog.LogWarning<EosP2PSocket>(eosTransportSettings.LogLevel, $"This platform does not allow the EOS relay control to change, so [{eosTransportSettings.RelayControl}] is not applied.");
            }
            else if (result is not Result.Success)
            {
                EosLog.LogError<EosP2PSocket>(eosTransportSettings.LogLevel, $"EOS refused the relay control [{eosTransportSettings.RelayControl}]: [{result}].");

                return false;
            }

            SetPacketQueueSizeOptions setPacketQueueSizeOptions = new()
            {
                IncomingPacketQueueMaxSizeBytes = eosTransportSettings.IncomingPacketQueueMaximumBytes,
                OutgoingPacketQueueMaxSizeBytes = eosTransportSettings.OutgoingPacketQueueMaximumBytes
            };
            result = target.SetPacketQueueSize(ref setPacketQueueSizeOptions);

            if (result is not Result.Success)
            {
                EosLog.LogError<EosP2PSocket>(eosTransportSettings.LogLevel, $"EOS refused the packet queue sizes [{eosTransportSettings.IncomingPacketQueueMaximumBytes}] and [{eosTransportSettings.OutgoingPacketQueueMaximumBytes}]: [{result}].");

                return false;
            }

            return true;
        }

        /// <summary>
        /// Reports that the EOS C# wrapper failed to forget a notification EOS itself has already removed.
        /// </summary>
        /// <param name="logLevel">The most detailed messages the transport logs.</param>
        /// <param name="exception">What the wrapper threw.</param>
        /// <remarks>
        /// The wrapper removes the native notification first, then looks its own callback up by notification id in a static table, expecting exactly one.
        /// With domain reload off that table outlives the platform while EOS restarts its ids, so an id can match a callback left from an earlier play session and the lookup throws.
        /// The notification is gone either way, and the stale entry is never called, since EOS dispatches by client data, not by id, so the close continues.
        /// </remarks>
        private static void LogStaleCallbackTable(LoggerLevel logLevel, InvalidOperationException exception) =>
            EosLog.LogWarning<EosP2PSocket>(logLevel, $"The EOS C# wrapper failed to forget a removed notification, which happens when its callback table outlives the platform with domain reload off: [{exception.Message}]. EOS removed the notification, so the close continues.");

        /// <summary>
        /// Accepts or requests a connection with a peer on a socket, making it the peer's current one.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer, an object this may keep.</param>
        /// <param name="socketId">The socket to connect on.</param>
        /// <returns>True when EOS took the call; false after logging its refusal.</returns>
        private bool TryAcceptConnection(ProductUserId remoteUserId, SocketId socketId)
        {
            AcceptConnectionOptions acceptConnectionOptions = new() { LocalUserId = _localUserId, RemoteUserId = remoteUserId, SocketId = socketId };
            Result result = _p2pInterface!.AcceptConnection(ref acceptConnectionOptions);

            if (result is Result.Success)
            {
                _socketIdsByRemoteUserHandle[remoteUserId.InnerHandle] = socketId;

                return true;
            }

            EosLog.LogError<EosP2PSocket>(_logLevel, $"EOS refused to accept a connection with [{remoteUserId}]: [{result}].");

            return false;
        }

        /// <summary>
        /// Hands one packet to EOS.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <param name="channelByte">The EOS channel byte to send on.</param>
        /// <param name="packetReliability">The EOS delivery mode to send with.</param>
        /// <param name="data">The packet, at most the maximum transmission unit long.</param>
        /// <returns>True when EOS queued the packet; false after logging its refusal.</returns>
        /// <remarks>
        /// Sent on the peer's current socket; a peer with none, whose closure has been applied, fails without reaching EOS.
        /// Never opens a connection: a send to a peer whose connection has closed must fail rather than dial it again.
        /// </remarks>
        private bool TrySendRawPacket(ProductUserId remoteUserId, byte channelByte, PacketReliability packetReliability, ArraySegment<byte> data)
        {
            if (!_socketIdsByRemoteUserHandle.TryGetValue(remoteUserId.InnerHandle, out SocketId socketId))
                return false;

            SendPacketOptions sendPacketOptions = new()
            {
                LocalUserId = _localUserId,
                RemoteUserId = remoteUserId,
                SocketId = socketId,
                Channel = channelByte,
                Data = data,
                AllowDelayedDelivery = false,
                Reliability = packetReliability,
                DisableAutoAcceptConnection = true
            };
            Result result = _p2pInterface!.SendPacket(ref sendPacketOptions);
            IntPtr remoteUserHandle = remoteUserId.InnerHandle;

            if (result is Result.Success)
            {
                /* The count check keeps the common case to one field read. */
                if (_refusedPacketCountsByRemoteUserHandle.Count > 0 && _refusedPacketCountsByRemoteUserHandle.Remove(remoteUserHandle, out uint refusedPacketCount))
                    EosLog.LogInformation<EosP2PSocket>(_logLevel, $"EOS accepted a packet for [{remoteUserId}] again after refusing [{refusedPacketCount}].");

                return true;
            }

            _refusedPacketCountsByRemoteUserHandle.TryGetValue(remoteUserHandle, out uint previousRefusedPacketCount);
            _refusedPacketCountsByRemoteUserHandle[remoteUserHandle] = previousRefusedPacketCount + 1;

            /* LimitExceeded here means the outgoing queue is full, since no packet is ever longer than the maximum transmission unit. */
            if (previousRefusedPacketCount == 0)
                EosLog.LogWarning<EosP2PSocket>(_logLevel, $"EOS refused a packet of [{data.Count}] bytes for [{remoteUserId}]: [{result}]. Further refusals for this peer are counted, not logged, until EOS accepts one.");

            return false;
        }

        /// <summary>
        /// Copies part of a received packet into an array the engine may keep.
        /// </summary>
        /// <param name="packetBuffer">The array EOS wrote the packet into.</param>
        /// <param name="offset">Where the copy starts.</param>
        /// <param name="length">How many bytes to copy.</param>
        /// <returns>The copy.</returns>
        /// <remarks>Rented from <see cref="TrackedArrayPool{T0}"/>, because the engine returns the array behind an incoming packet to that pool once it has read it.</remarks>
        private static ArraySegment<byte> CopyOfPacketBuffer(byte[] packetBuffer, int offset, int length)
        {
            /* At least one byte, so an empty payload still owns a real pooled array for the engine to return. */
            byte[] payloadArray = TrackedArrayPool<byte>.Rent(Math.Max(1, length));

            Buffer.BlockCopy(packetBuffer, offset, payloadArray, 0, length);

            /* The pool may hand back a longer array than asked for, so the segment carries the length written. */
            return new(payloadArray, 0, length);
        }

        /// <summary>
        /// Queues a connection request EOS raised.
        /// </summary>
        /// <param name="onIncomingConnectionRequestInfo">The request.</param>
        private void OnConnectionRequested(ref OnIncomingConnectionRequestInfo onIncomingConnectionRequestInfo) => _peerEvents.Enqueue(new(PeerEventKind.ConnectionRequested, onIncomingConnectionRequestInfo.RemoteUserId, onIncomingConnectionRequestInfo.SocketId?.SocketName, ConnectionClosedReason.Unknown, NetworkConnectionType.NoConnection));

        /// <summary>
        /// Queues a connection EOS established, telling a first connection from a restored one.
        /// </summary>
        /// <param name="onPeerConnectionEstablishedInfo">The connection.</param>
        /// <remarks>The notification carries the path the connection takes, direct or relayed, which the receive pass reads from the queued event.</remarks>
        private void OnConnectionEstablished(ref OnPeerConnectionEstablishedInfo onPeerConnectionEstablishedInfo)
        {
            PeerEventKind peerEventKind = onPeerConnectionEstablishedInfo.ConnectionType is ConnectionEstablishedType.Reconnection ? PeerEventKind.ConnectionReestablished : PeerEventKind.ConnectionEstablished;

            _peerEvents.Enqueue(new(peerEventKind, onPeerConnectionEstablishedInfo.RemoteUserId, onPeerConnectionEstablishedInfo.SocketId?.SocketName, ConnectionClosedReason.Unknown, onPeerConnectionEstablishedInfo.NetworkType));
        }

        /// <summary>
        /// Queues a connection EOS reported interrupted.
        /// </summary>
        /// <param name="onPeerConnectionInterruptedInfo">The connection.</param>
        private void OnConnectionInterrupted(ref OnPeerConnectionInterruptedInfo onPeerConnectionInterruptedInfo) => _peerEvents.Enqueue(new(PeerEventKind.ConnectionInterrupted, onPeerConnectionInterruptedInfo.RemoteUserId, onPeerConnectionInterruptedInfo.SocketId?.SocketName, ConnectionClosedReason.Unknown, NetworkConnectionType.NoConnection));

        /// <summary>
        /// Queues a connection EOS closed, with its reason.
        /// </summary>
        /// <param name="onRemoteConnectionClosedInfo">The connection.</param>
        private void OnConnectionClosed(ref OnRemoteConnectionClosedInfo onRemoteConnectionClosedInfo) => _peerEvents.Enqueue(new(PeerEventKind.ConnectionClosed, onRemoteConnectionClosedInfo.RemoteUserId, onRemoteConnectionClosedInfo.SocketId?.SocketName, onRemoteConnectionClosedInfo.Reason, NetworkConnectionType.NoConnection));

        /// <summary>
        /// One connection notification EOS raised, awaiting the receive pass.
        /// </summary>
        internal readonly struct PeerEvent
        {
            /// <summary>
            /// What happened to the connection.
            /// </summary>
            internal readonly PeerEventKind Kind;

            /// <summary>
            /// The Product User ID of the peer the connection is with.
            /// </summary>
            internal readonly ProductUserId RemoteUserId;

            /// <summary>
            /// The socket name the connection is on, or <see langword="null"/> when EOS did not report one.
            /// </summary>
            internal readonly string? SocketName;

            /// <summary>
            /// Why EOS closed the connection, or <see cref="ConnectionClosedReason.Unknown"/> for anything but <see cref="PeerEventKind.ConnectionClosed"/>.
            /// </summary>
            internal readonly ConnectionClosedReason ConnectionClosedReason;

            /// <summary>
            /// The path the connection takes, or <see cref="NetworkConnectionType.NoConnection"/> for anything but <see cref="PeerEventKind.ConnectionEstablished"/> and <see cref="PeerEventKind.ConnectionReestablished"/>.
            /// </summary>
            internal readonly NetworkConnectionType NetworkConnectionType;

            /// <summary>
            /// Creates a new instance.
            /// </summary>
            /// <param name="kind">What happened to the connection.</param>
            /// <param name="remoteUserId">The Product User ID of the peer the connection is with.</param>
            /// <param name="socketName">The socket name the connection is on.</param>
            /// <param name="connectionClosedReason">Why EOS closed the connection.</param>
            /// <param name="networkConnectionType">The path the connection takes.</param>
            internal PeerEvent(PeerEventKind kind, ProductUserId remoteUserId, string? socketName, ConnectionClosedReason connectionClosedReason, NetworkConnectionType networkConnectionType)
            {
                Kind = kind;
                RemoteUserId = remoteUserId;
                SocketName = socketName;
                ConnectionClosedReason = connectionClosedReason;
                NetworkConnectionType = networkConnectionType;
            }
        }

        /// <summary>
        /// The kinds of connection notification EOS raises.
        /// </summary>
        internal enum PeerEventKind : byte
        {
            /// <summary>
            /// A peer asked to connect.
            /// </summary>
            ConnectionRequested,
            /// <summary>
            /// A connection opened for the first time.
            /// </summary>
            ConnectionEstablished,
            /// <summary>
            /// A connection came back after an interruption, or moved between a direct and a relayed path.
            /// </summary>
            ConnectionReestablished,
            /// <summary>
            /// A connection was interrupted, and EOS is trying to restore it.
            /// </summary>
            ConnectionInterrupted,
            /// <summary>
            /// A connection, open or still pending, closed.
            /// </summary>
            ConnectionClosed
        }

        /// <summary>
        /// The part of a reliable payload one peer has sent so far.
        /// </summary>
        private readonly struct Reassembly
        {
            /// <summary>
            /// The array the pieces are copied into, rented from <see cref="TrackedArrayPool{T0}"/>, or <see langword="null"/> while a payload found too long is being skipped.
            /// </summary>
            internal readonly byte[]? Array;

            /// <summary>
            /// How many bytes of the payload <see cref="Array"/> holds so far.
            /// </summary>
            internal readonly int Length;

            /// <summary>
            /// The payload's whole length, as its first piece declared it.
            /// </summary>
            internal readonly int PayloadLength;

            /// <summary>
            /// Creates a new instance.
            /// </summary>
            /// <param name="array">The array the pieces are copied into, at least <paramref name="payloadLength"/> bytes long.</param>
            /// <param name="length">How many bytes of the payload <paramref name="array"/> holds so far.</param>
            /// <param name="payloadLength">The payload's whole length, as its first piece declared it.</param>
            internal Reassembly(byte[]? array, int length, int payloadLength)
            {
                Array = array;
                Length = length;
                PayloadLength = payloadLength;
            }
        }
    }
}
