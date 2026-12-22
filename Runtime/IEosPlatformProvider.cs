#nullable enable annotations
using Epic.OnlineServices;
using Epic.OnlineServices.Platform;

namespace Nucleus.Integrations.EOS
{
    /// <summary>
    /// Supplies the EOS platform and the logged-in local user to the transport.
    /// </summary>
    /// <remarks>
    /// The transport never creates the platform, never logs in and never ticks the platform; whoever implements this owns all three.
    /// Tick the platform on the thread that runs the Nucleus network loop (Unity's main thread). The transport calls the P2P interface from that thread and applies the notifications Tick raises on its next receive pass, without locking.
    /// Keep the platform alive until every EosSockets using it has been shut down, or raise <see cref="Releasing"/> before releasing it.
    /// </remarks>
    public interface IEosPlatformProvider
    {
        /// <summary>
        /// The provider has become ready: <see cref="IsReady"/> is now <see langword="true"/>.
        /// </summary>
        /// <remarks>
        /// The event is not raised for a subscriber that arrives after the provider became ready, so read <see cref="IsReady"/> after subscribing.
        /// Raise it on the thread that runs the Nucleus network loop: the transport reads what it records without locking.
        /// </remarks>
        event BecameReadyHandler? BecameReady;

        /// <summary>
        /// The platform is about to be released, so nothing may call into it once the event returns.
        /// </summary>
        /// <remarks>
        /// An EosSockets transport using the provider shuts itself down here, closing its connections while the platform still exists; a call after the release would crash inside the native EOS library.
        /// Raise it on the thread that runs the Nucleus network loop, while the platform is still usable.
        /// </remarks>
        event ReleasingHandler? Releasing;

        /// <summary>
        /// The EOS platform the transport takes its P2P interface from, or <see langword="null"/> until <see cref="IsReady"/>.
        /// </summary>
        PlatformInterface? PlatformInterface { get; }

        /// <summary>
        /// The Product User ID of the local user logged in through the Connect interface, or <see langword="null"/> until <see cref="IsReady"/>.
        /// </summary>
        ProductUserId? LocalUserId { get; }

        /// <summary>
        /// True once <see cref="PlatformInterface"/> exists and <see cref="LocalUserId"/> is logged in.
        /// </summary>
        bool IsReady { get; }
    }

    /// <summary>
    /// Handler for the <see cref="IEosPlatformProvider.BecameReady"/> event.
    /// </summary>
    public delegate void BecameReadyHandler(IEosPlatformProvider eosPlatformProvider);

    /// <summary>
    /// Handler for the <see cref="IEosPlatformProvider.Releasing"/> event.
    /// </summary>
    public delegate void ReleasingHandler(IEosPlatformProvider eosPlatformProvider);
}
