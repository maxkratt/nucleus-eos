#nullable enable annotations
using System;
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
        /// The EOS socket this is open on, or the default value while this is closed.
        /// </summary>
        private SocketId _socketId;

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
        /// Each array is rented from <see cref="TrackedArrayPool{T0}"/> and returned when the payload completes into a packet the engine returns, or when the peer is released.
        /// </remarks>
        private readonly Dictionary<IntPtr, Reassembly> _reassembliesByRemoteUserHandle = new();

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
        /// The reliable header of a packet that carries a piece of a payload, with more pieces to follow.
        /// </summary>
        private const byte PieceReliableHeader = 1;

        /// <summary>
        /// The reliable header of a packet that carries the last piece of a payload.
        /// </summary>
        private const byte LastPieceReliableHeader = 2;

        /// <summary>
        /// The largest reliable payload a peer may send in pieces; a longer one is dropped rather than held in memory.
        /// </summary>
        private const int MaximumReassembledBytes = 16 * 1024 * 1024;

        /// <summary>
        /// Applies the transport's settings to the platform and starts listening for connection notifications on the socket name.
        /// </summary>
        /// <param name="platformInterface">The EOS platform to open on.</param>
        /// <param name="localUserId">The logged-in local user to open for.</param>
        /// <param name="eosTransportSettings">The settings holding the socket name, the relay mode and the queue sizes.</param>
        /// <param name="isListeningForConnectionRequests">True to also hear connection requests, which only a server answers.</param>
        /// <returns>True when every call succeeded; false after logging the failure, with this left closed.</returns>
        /// <remarks>Any previous opening is closed first.</remarks>
        internal bool TryOpen(PlatformInterface platformInterface, ProductUserId localUserId, EosTransportSettings eosTransportSettings, bool isListeningForConnectionRequests)
        {
            Close();

            string socketName = eosTransportSettings.SocketName;

            if (string.IsNullOrEmpty(socketName) || socketName.Length > EosTransportSettings.MaximumSocketNameLength)
            {
                Logger<EosP2PSocket>.LogError($"The EOS socket name [{socketName}] must hold between 1 and [{EosTransportSettings.MaximumSocketNameLength}] characters.");

                return false;
            }

            P2PInterface? p2pInterface = platformInterface.GetP2PInterface();

            if (p2pInterface is null)
            {
                Logger<EosP2PSocket>.LogError("The EOS platform returned no P2P interface.");

                return false;
            }

            if (!TryApplySettings(new EosP2PSettingsTarget(p2pInterface), eosTransportSettings))
                return false;

            _p2pInterface = p2pInterface;
            _localUserId = localUserId;
            _socketId = new() { SocketName = socketName };
            _receivedSocketId = new() { SocketName = socketName };

            if (isListeningForConnectionRequests)
            {
                AddNotifyPeerConnectionRequestOptions addNotifyPeerConnectionRequestOptions = new() { LocalUserId = localUserId, SocketId = _socketId };
                _connectionRequestNotificationId = p2pInterface.AddNotifyPeerConnectionRequest(ref addNotifyPeerConnectionRequestOptions, clientData: null, OnConnectionRequested);
            }

            AddNotifyPeerConnectionEstablishedOptions addNotifyPeerConnectionEstablishedOptions = new() { LocalUserId = localUserId, SocketId = _socketId };
            _connectionEstablishedNotificationId = p2pInterface.AddNotifyPeerConnectionEstablished(ref addNotifyPeerConnectionEstablishedOptions, clientData: null, OnConnectionEstablished);

            AddNotifyPeerConnectionInterruptedOptions addNotifyPeerConnectionInterruptedOptions = new() { LocalUserId = localUserId, SocketId = _socketId };
            _connectionInterruptedNotificationId = p2pInterface.AddNotifyPeerConnectionInterrupted(ref addNotifyPeerConnectionInterruptedOptions, clientData: null, OnConnectionInterrupted);

            AddNotifyPeerConnectionClosedOptions addNotifyPeerConnectionClosedOptions = new() { LocalUserId = localUserId, SocketId = _socketId };
            _connectionClosedNotificationId = p2pInterface.AddNotifyPeerConnectionClosed(ref addNotifyPeerConnectionClosedOptions, clientData: null, OnConnectionClosed);

            bool isRequestNotificationMissing = isListeningForConnectionRequests && _connectionRequestNotificationId is Common.INVALID_NOTIFICATIONID;

            if (isRequestNotificationMissing || _connectionEstablishedNotificationId is Common.INVALID_NOTIFICATIONID || _connectionInterruptedNotificationId is Common.INVALID_NOTIFICATIONID || _connectionClosedNotificationId is Common.INVALID_NOTIFICATIONID)
            {
                Logger<EosP2PSocket>.LogError($"EOS refused a connection notification for the socket name [{socketName}].");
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
        /// Accepts a connection request from a peer, or requests a connection with a peer that has not asked for one.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <returns>True when EOS took the call; false after logging its refusal.</returns>
        /// <remarks>Only called while this is open.</remarks>
        internal bool TryAcceptConnection(ProductUserId remoteUserId)
        {
            AcceptConnectionOptions acceptConnectionOptions = new() { LocalUserId = _localUserId, RemoteUserId = remoteUserId, SocketId = _socketId };
            Result result = _p2pInterface!.AcceptConnection(ref acceptConnectionOptions);

            if (result is Result.Success)
                return true;

            Logger<EosP2PSocket>.LogError($"EOS refused to accept a connection with [{remoteUserId}]: [{result}].");

            return false;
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
        /// A reliable one carries a one byte header and is split into pieces when it does not fit one packet; ReliableOrdered delivery keeps the pieces in order, so the header only has to mark the last.
        /// Only called while this is open.
        /// </remarks>
        internal bool TrySendPacket(ProductUserId remoteUserId, Channel channel, ArraySegment<byte> payload, out bool isReliableStreamBroken)
        {
            isReliableStreamBroken = false;

            EosChannels.GetDelivery(channel, out PacketReliability packetReliability, out byte channelByte);

            if (packetReliability is not PacketReliability.ReliableOrdered)
                return TrySendRawPacket(remoteUserId, channelByte, packetReliability, payload);

            int pieceCapacity = _packetBuffer.Length - ReliableHeaderLength;
            int sentLength = 0;

            /* A do loop, so an empty payload still sends its header. */
            do
            {
                int pieceLength = Math.Min(pieceCapacity, payload.Count - sentLength);
                bool isLastPiece = sentLength + pieceLength == payload.Count;

                _packetBuffer[0] = isLastPiece ? (sentLength == 0 ? WholeReliableHeader : LastPieceReliableHeader) : PieceReliableHeader;
                /* Skipped when empty, since an empty payload may have no array at all. */
                if (pieceLength > 0)
                    Buffer.BlockCopy(payload.Array!, payload.Offset + sentLength, _packetBuffer, ReliableHeaderLength, pieceLength);

                if (!TrySendRawPacket(remoteUserId, channelByte, packetReliability, new(_packetBuffer, 0, ReliableHeaderLength + pieceLength)))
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
        /// Takes the next complete payload any peer sent on the socket name.
        /// </summary>
        /// <param name="remoteUserId">The peer that sent it. The object is reused by the next call, so compare it or look it up, but never keep it.</param>
        /// <param name="channel">The Channel it arrived on.</param>
        /// <param name="payload">The payload, in an array rented from <see cref="TrackedArrayPool{T0}"/> that the engine returns once it has read it.</param>
        /// <returns>False when nothing more is waiting.</returns>
        /// <remarks>
        /// Packets for another socket name, on a channel byte this transport never sends on, or with a malformed reliable header are dropped.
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
                    if (result is not Result.NotFound)
                        Logger<EosP2PSocket>.LogWarning($"EOS could not receive a packet: [{result}].");

                    remoteUserId = default!;
                    channel = default;
                    payload = default;

                    return false;
                }

                if (_receivedSocketId.SocketName != _socketId.SocketName || !EosChannels.TryGetChannel(channelByte, out channel))
                    continue;

                remoteUserId = _receivedRemoteUserId!;

                if (channel is Channel.Unreliable)
                {
                    payload = CopyOfPacketBuffer(offset: 0, (int)bytesWritten);

                    return true;
                }

                if (TryReassemble((int)bytesWritten, out payload))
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
        /// Drops every packet queued with a peer and closes the connection with it, which also refuses a connection request from it.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <remarks>Does nothing while this is closed.</remarks>
        internal void CloseConnection(ProductUserId remoteUserId)
        {
            ReleasePeer(remoteUserId);

            if (_p2pInterface is null)
                return;

            ClearPacketQueueOptions clearPacketQueueOptions = new() { LocalUserId = _localUserId, RemoteUserId = remoteUserId, SocketId = _socketId };
            Result result = _p2pInterface.ClearPacketQueue(ref clearPacketQueueOptions);

            if (result is not Result.Success)
                Logger<EosP2PSocket>.LogWarning($"EOS could not clear the packet queue with [{remoteUserId}]: [{result}].");

            CloseConnectionOptions closeConnectionOptions = new() { LocalUserId = _localUserId, RemoteUserId = remoteUserId, SocketId = _socketId };
            result = _p2pInterface.CloseConnection(ref closeConnectionOptions);

            if (result is not Result.Success)
                Logger<EosP2PSocket>.LogWarning($"EOS could not close the connection with [{remoteUserId}]: [{result}].");
        }

        /// <summary>
        /// Closes the connection with a peer, and queues its closure for the next receive pass as though EOS had reported it.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <param name="connectionClosedReason">The reason the closure reports.</param>
        /// <remarks>For a close found mid-send, where the engine must not be told a peer has gone until the receive pass.</remarks>
        internal void CloseConnectionAndReport(ProductUserId remoteUserId, ConnectionClosedReason connectionClosedReason)
        {
            CloseConnection(remoteUserId);

            _peerEvents.Enqueue(new(PeerEventKind.ConnectionClosed, remoteUserId, connectionClosedReason));
        }

        /// <summary>
        /// Stops listening, closes every connection on the socket name when this was listening for requests, and drops every notification not yet applied and every reliable payload not yet complete.
        /// </summary>
        /// <remarks>
        /// Safe to call when already closed.
        /// The notifications are removed before the connections close, so a close this peer asked for can never reach a socket that has moved on.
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

            if (_p2pInterface is null)
                return;

            /* Only a listening socket owns every connection on the socket name. A client closes its one link through CloseConnection, so a peer that also hosts on this name keeps its own clients. */
            bool isListeningForConnectionRequests = _connectionRequestNotificationId is not Common.INVALID_NOTIFICATIONID;

            /* Each removal is contained on its own: see LogStaleCallbackTable. A throw that ended Close here would leave the socket open on a dead link for good. */
            if (isListeningForConnectionRequests)
            {
                try
                {
                    _p2pInterface.RemoveNotifyPeerConnectionRequest(_connectionRequestNotificationId);
                }
                catch (InvalidOperationException exception)
                {
                    LogStaleCallbackTable(exception);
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
                    LogStaleCallbackTable(exception);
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
                    LogStaleCallbackTable(exception);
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
                    LogStaleCallbackTable(exception);
                }

                _connectionClosedNotificationId = Common.INVALID_NOTIFICATIONID;
            }

            if (isListeningForConnectionRequests)
            {
                CloseConnectionsOptions closeConnectionsOptions = new() { LocalUserId = _localUserId, SocketId = _socketId };
                Result result = _p2pInterface.CloseConnections(ref closeConnectionsOptions);

                if (result is not Result.Success)
                    Logger<EosP2PSocket>.LogWarning($"EOS could not close the connections on the socket name [{_socketId.SocketName}]: [{result}].");
            }

            _p2pInterface = null;
            _localUserId = null;
            _socketId = default;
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
                Logger<EosP2PSocket>.LogWarning($"This platform does not allow the EOS relay control to change, so [{eosTransportSettings.RelayControl}] is not applied.");
            }
            else if (result is not Result.Success)
            {
                Logger<EosP2PSocket>.LogError($"EOS refused the relay control [{eosTransportSettings.RelayControl}]: [{result}].");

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
                Logger<EosP2PSocket>.LogError($"EOS refused the packet queue sizes [{eosTransportSettings.IncomingPacketQueueMaximumBytes}] and [{eosTransportSettings.OutgoingPacketQueueMaximumBytes}]: [{result}].");

                return false;
            }

            return true;
        }

        /// <summary>
        /// Reports that the EOS C# wrapper failed to forget a notification EOS itself has already removed.
        /// </summary>
        /// <param name="exception">What the wrapper threw.</param>
        /// <remarks>
        /// The wrapper removes the native notification first, then looks its own callback up by notification id in a static table, expecting exactly one.
        /// With domain reload off that table outlives the platform while EOS restarts its ids, so an id can match a callback left from an earlier play session and the lookup throws.
        /// The notification is gone either way, and the stale entry is never called, since EOS dispatches by client data, not by id; so the close carries on.
        /// </remarks>
        private static void LogStaleCallbackTable(InvalidOperationException exception) =>
            Logger<EosP2PSocket>.LogWarning($"The EOS C# wrapper failed to forget a removed notification, which happens when its callback table outlives the platform with domain reload off: [{exception.Message}]. EOS removed the notification, so the close continues.");

        /// <summary>
        /// Hands one packet to EOS.
        /// </summary>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <param name="channelByte">The EOS channel byte to send on.</param>
        /// <param name="packetReliability">The EOS delivery mode to send with.</param>
        /// <param name="data">The packet, at most the maximum transmission unit long.</param>
        /// <returns>True when EOS queued the packet; false after logging its refusal.</returns>
        /// <remarks>Never opens a connection: a send to a peer whose connection has closed must fail rather than dial it again.</remarks>
        private bool TrySendRawPacket(ProductUserId remoteUserId, byte channelByte, PacketReliability packetReliability, ArraySegment<byte> data)
        {
            SendPacketOptions sendPacketOptions = new()
            {
                LocalUserId = _localUserId,
                RemoteUserId = remoteUserId,
                SocketId = _socketId,
                Channel = channelByte,
                Data = data,
                AllowDelayedDelivery = false,
                Reliability = packetReliability,
                DisableAutoAcceptConnection = true
            };
            Result result = _p2pInterface!.SendPacket(ref sendPacketOptions);

            if (result is Result.Success)
                return true;

            /* LimitExceeded here means the outgoing queue is full, since no packet is ever longer than the maximum transmission unit. */
            Logger<EosP2PSocket>.LogWarning($"EOS refused a packet of [{data.Count}] bytes for [{remoteUserId}]: [{result}].");

            return false;
        }

        /// <summary>
        /// Adds a received reliable packet to its sender's payload.
        /// </summary>
        /// <param name="packetLength">The bytes EOS wrote into <see cref="_packetBuffer"/>, header included.</param>
        /// <param name="payload">The completed payload.</param>
        /// <returns>True when the packet completed a payload; false when it was a piece with more to come, or was dropped.</returns>
        private bool TryReassemble(int packetLength, out ArraySegment<byte> payload)
        {
            payload = default;

            if (packetLength < ReliableHeaderLength)
            {
                Logger<EosP2PSocket>.LogWarning($"Dropped a reliable packet from [{_receivedRemoteUserId}] that has no header.");

                return false;
            }

            byte header = _packetBuffer[0];
            int pieceLength = packetLength - ReliableHeaderLength;
            IntPtr remoteUserHandle = _receivedRemoteUserId!.InnerHandle;
            bool isReassembling = _reassembliesByRemoteUserHandle.TryGetValue(remoteUserHandle, out Reassembly reassembly);

            switch (header)
            {
                case WholeReliableHeader:
                    if (isReassembling)
                    {
                        Logger<EosP2PSocket>.LogWarning($"Dropped an unfinished reliable payload from [{_receivedRemoteUserId}], which sent a whole one before its last piece.");
                        ReleasePeer(_receivedRemoteUserId);
                    }

                    payload = CopyOfPacketBuffer(ReliableHeaderLength, pieceLength);

                    return true;
                case PieceReliableHeader:
                case LastPieceReliableHeader:
                {
                    bool isLastPiece = header is LastPieceReliableHeader;

                    /* A payload already found too long is skipped up to its last piece, so its tail is not taken for the start of the next. */
                    if (isReassembling && reassembly.Array is null)
                    {
                        if (isLastPiece)
                            _reassembliesByRemoteUserHandle.Remove(remoteUserHandle);

                        return false;
                    }

                    int reassembledLength = reassembly.Length + pieceLength;

                    if (reassembledLength > MaximumReassembledBytes)
                    {
                        Logger<EosP2PSocket>.LogWarning($"Dropped a reliable payload from [{_receivedRemoteUserId}] longer than [{MaximumReassembledBytes}] bytes.");
                        ReleasePeer(_receivedRemoteUserId);

                        if (!isLastPiece)
                            _reassembliesByRemoteUserHandle[remoteUserHandle] = default;

                        return false;
                    }

                    reassembly = EnsureCapacity(reassembly, reassembledLength);
                    Buffer.BlockCopy(_packetBuffer, ReliableHeaderLength, reassembly.Array!, reassembly.Length, pieceLength);
                    reassembly = new(reassembly.Array, reassembledLength);

                    if (!isLastPiece)
                    {
                        _reassembliesByRemoteUserHandle[remoteUserHandle] = reassembly;

                        return false;
                    }

                    /* The array now belongs to the packet, which the engine returns to the pool. */
                    _reassembliesByRemoteUserHandle.Remove(remoteUserHandle);
                    payload = new(reassembly.Array!, 0, reassembly.Length);

                    return true;
                }
                default:
                    Logger<EosP2PSocket>.LogWarning($"Dropped a reliable packet from [{_receivedRemoteUserId}] with the unknown header [{header}].");
                    return false;
            }
        }

        /// <summary>
        /// Copies part of <see cref="_packetBuffer"/> into an array the engine may keep.
        /// </summary>
        /// <param name="offset">Where the copy starts.</param>
        /// <param name="length">How many bytes to copy.</param>
        /// <returns>The copy.</returns>
        /// <remarks>Rented from <see cref="TrackedArrayPool{T0}"/>, because the engine returns the array behind an incoming packet to that pool once it has read it.</remarks>
        private ArraySegment<byte> CopyOfPacketBuffer(int offset, int length)
        {
            /* At least one byte, so an empty payload still owns a real pooled array for the engine to return. */
            byte[] payloadArray = TrackedArrayPool<byte>.Rent(Math.Max(1, length));

            Buffer.BlockCopy(_packetBuffer, offset, payloadArray, 0, length);

            /* The pool may hand back a longer array than asked for, so the segment carries the length written. */
            return new(payloadArray, 0, length);
        }

        /// <summary>
        /// Queues a connection request EOS raised.
        /// </summary>
        /// <param name="onIncomingConnectionRequestInfo">The request.</param>
        private void OnConnectionRequested(ref OnIncomingConnectionRequestInfo onIncomingConnectionRequestInfo) => _peerEvents.Enqueue(new(PeerEventKind.ConnectionRequested, onIncomingConnectionRequestInfo.RemoteUserId, ConnectionClosedReason.Unknown));

        /// <summary>
        /// Queues a connection EOS established, telling a first connection from a restored one.
        /// </summary>
        /// <param name="onPeerConnectionEstablishedInfo">The connection.</param>
        private void OnConnectionEstablished(ref OnPeerConnectionEstablishedInfo onPeerConnectionEstablishedInfo)
        {
            PeerEventKind peerEventKind = onPeerConnectionEstablishedInfo.ConnectionType is ConnectionEstablishedType.Reconnection ? PeerEventKind.ConnectionReestablished : PeerEventKind.ConnectionEstablished;

            _peerEvents.Enqueue(new(peerEventKind, onPeerConnectionEstablishedInfo.RemoteUserId, ConnectionClosedReason.Unknown));
        }

        /// <summary>
        /// Queues a connection EOS reported interrupted.
        /// </summary>
        /// <param name="onPeerConnectionInterruptedInfo">The connection.</param>
        private void OnConnectionInterrupted(ref OnPeerConnectionInterruptedInfo onPeerConnectionInterruptedInfo) => _peerEvents.Enqueue(new(PeerEventKind.ConnectionInterrupted, onPeerConnectionInterruptedInfo.RemoteUserId, ConnectionClosedReason.Unknown));

        /// <summary>
        /// Queues a connection EOS closed, with its reason.
        /// </summary>
        /// <param name="onRemoteConnectionClosedInfo">The connection.</param>
        private void OnConnectionClosed(ref OnRemoteConnectionClosedInfo onRemoteConnectionClosedInfo) => _peerEvents.Enqueue(new(PeerEventKind.ConnectionClosed, onRemoteConnectionClosedInfo.RemoteUserId, onRemoteConnectionClosedInfo.Reason));

        /// <summary>
        /// Gets a reassembly whose array holds at least <paramref name="length"/> bytes, keeping what it already holds.
        /// </summary>
        /// <param name="reassembly">The reassembly to grow, or the default value to start one.</param>
        /// <param name="length">The bytes it must hold.</param>
        /// <returns>The reassembly, with a larger array when the old one was too short.</returns>
        /// <remarks>Grows by doubling, so a payload of many pieces is copied a logarithmic number of times rather than once per piece.</remarks>
        private static Reassembly EnsureCapacity(Reassembly reassembly, int length)
        {
            if (reassembly.Array is not null && reassembly.Array.Length >= length)
                return reassembly;

            int capacity = Math.Max(length, (reassembly.Array?.Length ?? 0) * 2);
            byte[] array = TrackedArrayPool<byte>.Rent(capacity);

            if (reassembly.Array is not null)
            {
                Buffer.BlockCopy(reassembly.Array, 0, array, 0, reassembly.Length);
                TrackedArrayPool<byte>.Return(reassembly.Array, clearArray: false);
            }

            return new(array, reassembly.Length);
        }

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
            /// Why EOS closed the connection, or <see cref="ConnectionClosedReason.Unknown"/> for anything but <see cref="PeerEventKind.ConnectionClosed"/>.
            /// </summary>
            internal readonly ConnectionClosedReason ConnectionClosedReason;

            /// <summary>
            /// Creates a new instance.
            /// </summary>
            /// <param name="kind">What happened to the connection.</param>
            /// <param name="remoteUserId">The Product User ID of the peer the connection is with.</param>
            /// <param name="connectionClosedReason">Why EOS closed the connection.</param>
            internal PeerEvent(PeerEventKind kind, ProductUserId remoteUserId, ConnectionClosedReason connectionClosedReason)
            {
                Kind = kind;
                RemoteUserId = remoteUserId;
                ConnectionClosedReason = connectionClosedReason;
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
            /// How many bytes of <see cref="Array"/> hold the payload.
            /// </summary>
            internal readonly int Length;

            /// <summary>
            /// Creates a new instance.
            /// </summary>
            /// <param name="array">The array the pieces are copied into.</param>
            /// <param name="length">How many bytes of <paramref name="array"/> hold the payload.</param>
            internal Reassembly(byte[]? array, int length)
            {
                Array = array;
                Length = length;
            }
        }
    }
}
