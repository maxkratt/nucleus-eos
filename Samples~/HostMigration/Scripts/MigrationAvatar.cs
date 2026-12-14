#nullable enable annotations
using Nucleus.Integrations.Unity.Systems;
using Nucleus.Systems;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Nucleus.Integrations.EOS.Samples.HostMigration
{
    /// <summary>
    /// One player's avatar, coloured from its owner's Product User ID and moved only by that player.
    /// </summary>
    /// <remarks>
    /// It stays in the world when its owner leaves, standing still until the owner returns.
    /// A session's host has no client of its own, so it moves its avatar as the server, and every other player moves theirs as the controlling client.
    /// </remarks>
    [HelpURL("https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md#host-migration-sample")]
    public class MigrationAvatar : NucleusBehaviour<MigrationAvatarComponent>
    {
        /// <summary>
        /// The owner's Product User ID, or empty until it has arrived.
        /// </summary>
        public string OwnerUserId => Component?.OwnerUserId.Value ?? "";

        /// <summary>
        /// How fast the avatar moves, in units per second.
        /// </summary>
        [SerializeField]
        [Tooltip("How fast the avatar moves, in units per second.")]
        private float _moveSpeed = 5f;
        /// <summary>
        /// The sample, which knows the local player's Product User ID.
        /// </summary>
        private EosHostMigrationSample? _eosHostMigrationSample;

        /// <summary>
        /// The URP Lit base colour property.
        /// </summary>
        private static readonly int BaseColorPropertyId = Shader.PropertyToID("_BaseColor");

        /// <summary>
        /// Names the avatar's owner, on the host that has just spawned it.
        /// </summary>
        /// <param name="ownerUserId">The owner's Product User ID.</param>
        public void SetOwner(string ownerUserId) => Component.OwnerUserId.Value = ownerUserId;

        /// <inheritdoc/>
        protected override void Awake()
        {
            // Found ahead of the base call, which can link the system before it returns.
            _eosHostMigrationSample = FindAnyObjectByType<EosHostMigrationSample>();

            base.Awake();
        }

        /// <inheritdoc/>
        protected override void OnSystemLinked()
        {
            Component.MembersChanged += ApplyOwnerColor;

            // A received avatar links with its owner already set.
            ApplyOwnerColor();
        }

        /// <inheritdoc/>
        protected override void OnSystemUnlinked() => Component.MembersChanged -= ApplyOwnerColor;

        /// <summary>
        /// Moves the avatar from the local player's keys.
        /// </summary>
        private void Update()
        {
            // The host controls the avatar of every absent player, so control alone does not make this one the local player's.
            if (!IsController(ControllerType.AnyController) || _eosHostMigrationSample == null || OwnerUserId != _eosHostMigrationSample.LocalUserIdText)
                return;

            Vector2 moveDirection = Vector2.ClampMagnitude(ReadMoveKeys(), 1f);
            transform.position += new Vector3(moveDirection.x, 0f, moveDirection.y) * (_moveSpeed * Time.deltaTime);
        }

        /// <summary>
        /// Colours the avatar from its owner's Product User ID, so a player keeps its colour under every host.
        /// </summary>
        private void ApplyOwnerColor()
        {
            uint hash = 0;

            foreach (char character in OwnerUserId)
                hash = hash * 31 + character;

            MaterialPropertyBlock materialPropertyBlock = new();
            materialPropertyBlock.SetColor(BaseColorPropertyId, Color.HSVToRGB(hash % 360 / 360f, 0.7f, 0.9f));
            GetComponent<Renderer>().SetPropertyBlock(materialPropertyBlock);
        }

        /// <summary>
        /// Reads WASD and the arrow keys through whichever input handling the project uses.
        /// </summary>
        /// <returns>The direction held, with each axis from -1 to 1.</returns>
        private static Vector2 ReadMoveKeys()
        {
#if ENABLE_INPUT_SYSTEM
            Keyboard keyboard = Keyboard.current;

            if (keyboard is null)
                return Vector2.zero;

            float right = keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed ? 1f : 0f;
            float left = keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed ? 1f : 0f;
            float up = keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed ? 1f : 0f;
            float down = keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed ? 1f : 0f;

            return new(right - left, up - down);
#else
            return new(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"));
#endif
        }
    }
}
