using Epic.OnlineServices.P2P;
using Nucleus.Transports;

namespace Nucleus.Integrations.EOS
{
    /// <summary>
    /// Maps each Nucleus <see cref="Channel"/> onto an EOS delivery mode and an EOS channel byte.
    /// </summary>
    /// <remarks>
    /// Each <see cref="Channel"/> travels on its own EOS channel byte, so the receiver recovers the <see cref="Channel"/> from the byte alone and the payload carries no header.
    /// <see cref="PacketReliability.ReliableUnordered"/> is unused, because Nucleus has no channel for it.
    /// </remarks>
    public static class EosChannels
    {
        /// <summary>
        /// The EOS channel byte that carries <see cref="Channel.Reliable"/>.
        /// </summary>
        public const byte ReliableChannelByte = 0;
        /// <summary>
        /// The EOS channel byte that carries <see cref="Channel.Unreliable"/>.
        /// </summary>
        public const byte UnreliableChannelByte = 1;

        /// <summary>
        /// Gets the EOS delivery mode and channel byte that carry <paramref name="channel"/>.
        /// </summary>
        /// <param name="channel">The Channel to send on.</param>
        /// <param name="packetReliability">The EOS delivery mode to send with.</param>
        /// <param name="channelByte">The EOS channel byte to send on.</param>
        public static void GetDelivery(Channel channel, out PacketReliability packetReliability, out byte channelByte)
        {
            if (channel is Channel.Reliable)
            {
                packetReliability = PacketReliability.ReliableOrdered;
                channelByte = ReliableChannelByte;
            }
            else
            {
                packetReliability = PacketReliability.UnreliableUnordered;
                channelByte = UnreliableChannelByte;
            }
        }

        /// <summary>
        /// Gets the <see cref="Channel"/> a received EOS channel byte carries.
        /// </summary>
        /// <param name="channelByte">The EOS channel byte the packet arrived on.</param>
        /// <param name="channel">The Channel the packet belongs to.</param>
        /// <returns>False when <paramref name="channelByte"/> is one this transport never sends on, so the packet came from something else and is dropped.</returns>
        public static bool TryGetChannel(byte channelByte, out Channel channel)
        {
            switch (channelByte)
            {
                case ReliableChannelByte:
                    channel = Channel.Reliable;
                    return true;
                case UnreliableChannelByte:
                    channel = Channel.Unreliable;
                    return true;
                default:
                    channel = default;
                    return false;
            }
        }
    }
}
