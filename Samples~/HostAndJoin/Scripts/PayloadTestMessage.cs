using System;
using Nucleus.Managers.Messages;
using Nucleus.Serializers;

namespace Nucleus.Integrations.EOS.Samples.HostAndJoin
{
    /// <summary>
    /// A block of bytes sent on the reliable channel to check that a payload larger than one EOS packet arrives whole.
    /// </summary>
    [NetworkType]
    public struct PayloadTestMessage : IMessage
    {
        /// <summary>
        /// The sender's count of payloads sent, so a gap or a repeat shows in the log.
        /// </summary>
        public uint Sequence;
        /// <summary>
        /// The FNV-1a hash of <see cref="Bytes"/> as the sender computed it.
        /// </summary>
        public uint Checksum;
        /// <summary>
        /// The bytes under test.
        /// </summary>
        public ArraySegment<byte> Bytes;
    }
}
