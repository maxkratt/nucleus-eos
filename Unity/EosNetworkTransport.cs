#nullable enable annotations
using System;
using UnityEngine;

namespace Nucleus.Integrations.EOS.Unity
{
    /// <summary>
    /// The former name of <see cref="EosTransport"/>.
    /// </summary>
    [Obsolete("EosNetworkTransport was renamed to EosTransport; use EosTransport instead.")]
    [AddComponentMenu("")]
    public class EosNetworkTransport : EosTransport
    {
        /// <summary>
        /// The former name of <see cref="EosTransport.EosSockets"/>.
        /// </summary>
        [Obsolete("EosTransport was renamed to EosSockets; use EosSockets instead.")]
        public EOS.EosSockets? EosTransport => EosSockets;
    }
}
