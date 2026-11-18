using Epic.OnlineServices;
using Epic.OnlineServices.P2P;

namespace Nucleus.Integrations.EOS
{
    /// <summary>
    /// The two EOS P2P settings calls <see cref="EosP2PSocket"/> makes when it opens, so they can be answered without the native EOS library.
    /// </summary>
    /// <remarks>
    /// <see cref="P2PInterface"/> is sealed and cannot implement this, so <see cref="EosP2PSettingsTarget"/> forwards to it.
    /// </remarks>
    internal interface IEosP2PSettingsTarget
    {
        /// <summary>
        /// Sets whether Epic's relay servers may or must carry connections.
        /// </summary>
        /// <param name="options">The relay control to apply.</param>
        /// <returns>The result EOS gave.</returns>
        Result SetRelayControl(ref SetRelayControlOptions options);

        /// <summary>
        /// Sets the sizes of the incoming and outgoing packet queues.
        /// </summary>
        /// <param name="options">The queue sizes to apply.</param>
        /// <returns>The result EOS gave.</returns>
        Result SetPacketQueueSize(ref SetPacketQueueSizeOptions options);
    }

    /// <summary>
    /// Forwards <see cref="IEosP2PSettingsTarget"/> calls to a real <see cref="P2PInterface"/>.
    /// </summary>
    /// <remarks>A struct, so passing it through a generic constraint allocates nothing.</remarks>
    internal readonly struct EosP2PSettingsTarget : IEosP2PSettingsTarget
    {
        /// <summary>
        /// The P2P interface the calls are forwarded to.
        /// </summary>
        private readonly P2PInterface _p2pInterface;

        /// <summary>
        /// Wraps a P2P interface.
        /// </summary>
        /// <param name="p2pInterface">The P2P interface to forward to.</param>
        internal EosP2PSettingsTarget(P2PInterface p2pInterface) => _p2pInterface = p2pInterface;

        /// <inheritdoc/>
        public Result SetRelayControl(ref SetRelayControlOptions options) => _p2pInterface.SetRelayControl(ref options);

        /// <inheritdoc/>
        public Result SetPacketQueueSize(ref SetPacketQueueSizeOptions options) => _p2pInterface.SetPacketQueueSize(ref options);
    }
}
