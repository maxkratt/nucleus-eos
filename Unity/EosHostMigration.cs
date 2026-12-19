#nullable enable annotations
using Nucleus.Integrations.Newfarm;
using Nucleus.Integrations.Unity.Transports;
using Nucleus.Transports;
using UnityEngine;

namespace Nucleus.Integrations.EOS.Unity
{
    /// <summary>
    /// Host migration over EOS peer-to-peer sockets: a session survives losing whoever hosts it.
    /// </summary>
    /// <remarks>
    /// Put it beside an <see cref="EosNetworkTransport"/>; having it there is what turns host migration on. A game then starts and joins as it would without it: a server opens a session with the directory once it is running, and every client that authenticates is told which session it is in.
    /// When the host leaves or crashes, a remaining player takes over and publishes its own Product User ID, and the others reconnect to it.
    /// Sessions need Nucleus Pro. This compiles in both editions, but with a Free <c>Nucleus.dll</c> <see cref="Nucleus.Managers.Server.ServerManager.IsHostMigrationAvailableInEdition"/> reads <see langword="false"/> and every session call returns <see langword="false"/>.
    /// </remarks>
    [RequireComponent(typeof(EosNetworkTransport))]
    [HelpURL("https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md#host-migration")]
    public class EosHostMigration : NetworkHostMigration
    {
        /// <inheritdoc/>
        protected override ISessionHost? CreateSessionHost(Transport transport)
        {
            if (transport is EosTransport eosTransport)
                return new EosSessionHost(eosTransport);

            Debug.LogError($"[{nameof(EosHostMigration)}] on [{name}] needs an {nameof(EosNetworkTransport)} beside it and found [{transport.GetType().Name}], so host migration is off.");

            return null;
        }
    }
}
