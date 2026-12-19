#nullable enable annotations
using Nucleus.Components;

namespace Nucleus.Integrations.EOS.Samples.HostMigration
{
    /// <summary>
    /// Names the player an avatar belongs to.
    /// </summary>
    /// <remarks>A new host receives its connections under new ids, so the avatar carries the one name that survives a handover: its controller's Product User ID.</remarks>
    public partial class MigrationAvatarComponent : NetworkComponent
    {
        /// <summary>
        /// Raised when the controller changed, on the peer that set it and on those that received it.
        /// </summary>
        public event MembersChangedHandler? MembersChanged;
        /// <summary>
        /// Handler for the <see cref="MembersChanged"/> event.
        /// </summary>
        public delegate void MembersChangedHandler();
        /// <summary>
        /// The Product User ID of the player this avatar belongs to, set once by the host that spawned it.
        /// </summary>
        public readonly NetworkMember<string> ControllerUserId = new();

        /// <inheritdoc/>
        public override void OnMembersChanged(ulong memberFlags, MemberChangeDirection memberChangeDirection) => MembersChanged?.Invoke();
    }
}
