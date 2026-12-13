#nullable enable annotations
using Epic.OnlineServices;

namespace Nucleus.Integrations.EOS.Lobbies
{
    /// <summary>
    /// The answer to looking a join code up with <see cref="EosJoinCodes.FindHostAsync"/>.
    /// </summary>
    public readonly struct EosHostLookup
    {
        /// <summary>
        /// How the lookup ended: <see cref="Epic.OnlineServices.Result.Success"/> when the host was found, <see cref="Epic.OnlineServices.Result.NotFound"/> when no host has the code open, or the EOS result that failed.
        /// </summary>
        public readonly Result Result;
        /// <summary>
        /// The host's Product User ID, to set as <see cref="EosTransport.HostUserId"/>, or <see langword="null"/> unless <see cref="Result"/> is a success.
        /// </summary>
        public readonly ProductUserId? HostUserId;

        /// <summary>
        /// Creates an answer.
        /// </summary>
        /// <param name="result">How the lookup ended.</param>
        /// <param name="hostUserId">The host's Product User ID, or <see langword="null"/> when the lookup failed.</param>
        public EosHostLookup(Result result, ProductUserId? hostUserId)
        {
            Result = result;
            HostUserId = hostUserId;
        }
    }
}
