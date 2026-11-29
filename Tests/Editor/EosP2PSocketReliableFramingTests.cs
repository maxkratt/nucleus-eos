#nullable enable annotations
using System;
using System.Collections.Generic;
using CodeBoost.Performance;
using Epic.OnlineServices;
using NUnit.Framework;

namespace Nucleus.Integrations.EOS.Tests
{
    /// <summary>
    /// Checks that <see cref="EosP2PSocket.WriteReliablePiece"/> and <see cref="EosP2PSocket.TryReassemble"/> carry reliable payloads of every size intact, without the native EOS library.
    /// </summary>
    /// <remarks>
    /// Only well formed streams are covered: a malformed packet is logged with the sender's Product User ID, whose text comes from the native library.
    /// </remarks>
    public class EosP2PSocketReliableFramingTests
    {
        /// <summary>
        /// The packet size the transport sends at.
        /// </summary>
        private const int PacketLength = (int)EosTransportSettings.MaximumTransmissionUnit;

        /// <summary>
        /// A payload of each length arrives intact, completing only on its last packet.
        /// </summary>
        /// <param name="payloadLength">The length of the payload sent.</param>
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(PacketLength - 1)]
        [TestCase(PacketLength)]
        [TestCase(PacketLength * 3)]
        [TestCase(64 * 1024 + 7)]
        public void PayloadArrivesIntact(int payloadLength)
        {
            EosP2PSocket eosP2PSocket = new();
            ProductUserId remoteUserId = new(new IntPtr(1));
            byte[] payload = NewPayload(payloadLength, seed: 3);

            List<byte[]> packets = SplitIntoPackets(payload);
            ArraySegment<byte> received = ReceiveAll(eosP2PSocket, remoteUserId, packets);

            CollectionAssert.AreEqual(payload, received);
            TrackedArrayPool<byte>.Return(received.Array!, clearArray: false);
        }

        /// <summary>
        /// A payload that fills one packet goes out whole, and one byte more splits it in two, since the first piece also carries the payload's length.
        /// </summary>
        /// <param name="payloadLength">The length of the payload sent.</param>
        /// <param name="expectedPacketCount">How many packets it should take.</param>
        [TestCase(PacketLength - 1, 1)]
        [TestCase(PacketLength, 2)]
        [TestCase(PacketLength * 2 - 6, 2)]
        [TestCase(PacketLength * 2 - 5, 3)]
        public void PayloadTakesExpectedPacketCount(int payloadLength, int expectedPacketCount)
        {
            List<byte[]> packets = SplitIntoPackets(NewPayload(payloadLength, seed: 5));

            Assert.AreEqual(expectedPacketCount, packets.Count);
        }

        /// <summary>
        /// Pieces from two peers interleaved on one socket each rebuild their own payload.
        /// </summary>
        [Test]
        public void InterleavedPeersRebuildTheirOwnPayloads()
        {
            EosP2PSocket eosP2PSocket = new();
            ProductUserId firstRemoteUserId = new(new IntPtr(1));
            ProductUserId secondRemoteUserId = new(new IntPtr(2));
            byte[] firstPayload = NewPayload(PacketLength * 4, seed: 7);
            byte[] secondPayload = NewPayload(PacketLength * 3 + 11, seed: 11);
            List<byte[]> firstPackets = SplitIntoPackets(firstPayload);
            List<byte[]> secondPackets = SplitIntoPackets(secondPayload);
            ArraySegment<byte> firstReceived = default;
            ArraySegment<byte> secondReceived = default;

            for (int i = 0; i < Math.Max(firstPackets.Count, secondPackets.Count); i++)
            {
                if (i < firstPackets.Count && eosP2PSocket.TryReassemble(firstRemoteUserId, firstPackets[i], firstPackets[i].Length, out ArraySegment<byte> firstPayloadSegment))
                    firstReceived = firstPayloadSegment;

                if (i < secondPackets.Count && eosP2PSocket.TryReassemble(secondRemoteUserId, secondPackets[i], secondPackets[i].Length, out ArraySegment<byte> secondPayloadSegment))
                    secondReceived = secondPayloadSegment;
            }

            CollectionAssert.AreEqual(firstPayload, firstReceived);
            CollectionAssert.AreEqual(secondPayload, secondReceived);
            TrackedArrayPool<byte>.Return(firstReceived.Array!, clearArray: false);
            TrackedArrayPool<byte>.Return(secondReceived.Array!, clearArray: false);
        }

        /// <summary>
        /// Writes a payload into the packets the transport would send for it.
        /// </summary>
        /// <param name="payload">The payload to split.</param>
        /// <returns>Each packet, header included, trimmed to its length.</returns>
        private static List<byte[]> SplitIntoPackets(byte[] payload)
        {
            List<byte[]> packets = new();
            byte[] packetBuffer = new byte[PacketLength];
            int sentLength = 0;

            do
            {
                int packetLength = EosP2PSocket.WriteReliablePiece(packetBuffer, new(payload), sentLength, out int pieceLength);
                byte[] packet = new byte[packetLength];

                Buffer.BlockCopy(packetBuffer, 0, packet, 0, packetLength);
                packets.Add(packet);
                sentLength += pieceLength;
            }
            while (sentLength < payload.Length);

            return packets;
        }

        /// <summary>
        /// Feeds packets from one peer to the socket, checking that only the last completes the payload.
        /// </summary>
        /// <param name="eosP2PSocket">The receiving socket.</param>
        /// <param name="remoteUserId">The peer that sent the packets.</param>
        /// <param name="packets">The packets, in order.</param>
        /// <returns>The completed payload, in an array rented from <see cref="TrackedArrayPool{T0}"/>.</returns>
        private static ArraySegment<byte> ReceiveAll(EosP2PSocket eosP2PSocket, ProductUserId remoteUserId, List<byte[]> packets)
        {
            for (int i = 0; i < packets.Count - 1; i++)
                Assert.IsFalse(eosP2PSocket.TryReassemble(remoteUserId, packets[i], packets[i].Length, out _), $"Packet [{i}] of [{packets.Count}] completed the payload early.");

            byte[] lastPacket = packets[packets.Count - 1];

            Assert.IsTrue(eosP2PSocket.TryReassemble(remoteUserId, lastPacket, lastPacket.Length, out ArraySegment<byte> payload), "The last packet did not complete the payload.");

            return payload;
        }

        /// <summary>
        /// Creates a payload whose bytes differ from position to position, so a piece copied to the wrong place shows.
        /// </summary>
        /// <param name="length">The payload's length.</param>
        /// <param name="seed">A value mixed into every byte, so two payloads differ.</param>
        /// <returns>The payload.</returns>
        private static byte[] NewPayload(int length, int seed)
        {
            byte[] payload = new byte[length];

            for (int i = 0; i < length; i++)
                payload[i] = (byte)(i * 31 + seed);

            return payload;
        }
    }
}
