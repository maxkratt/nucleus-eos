#nullable enable annotations
using Nucleus.Integrations.Unity.Systems;
using Nucleus.Systems;
using UnityEngine;

namespace Nucleus.Integrations.EOS.Samples.HostMigration
{
    /// <summary>
    /// One player's avatar, coloured from its controller's Product User ID and moved only by that player.
    /// </summary>
    /// <remarks>
    /// It stays in the world when its controller leaves, standing still until the controller returns.
    /// A session's host has no client of its own, so it moves its avatar as the server, and every other player moves theirs as the controlling client.
    /// </remarks>
    [HelpURL("https://github.com/maxkratt/nucleus-eos/blob/master/Samples~/HostMigration/README.md")]
    public class MigrationAvatar : NucleusBehaviour<MigrationAvatarComponent>
    {
        /// <summary>
        /// The controller's Product User ID, or empty until it has arrived.
        /// </summary>
        public string ControllerUserId => Component?.ControllerUserId.Value ?? "";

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
        /// Names the avatar's controller, on the host that has just spawned it.
        /// </summary>
        /// <param name="controllerUserId">The controller's Product User ID.</param>
        public void SetControllerUserId(string controllerUserId) => Component.ControllerUserId.Value = controllerUserId;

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
            Component.MembersChanged += ApplyControllerColor;

            // A received avatar links with its controller already set.
            ApplyControllerColor();
        }

        /// <inheritdoc/>
        protected override void OnSystemUnlinked() => Component.MembersChanged -= ApplyControllerColor;

        /// <summary>
        /// Moves the avatar from the local player's keys.
        /// </summary>
        private void Update()
        {
            // The host controls the avatar of every absent player, so control alone does not make this one the local player's.
            if (!IsController(ControllerType.AnyController) || _eosHostMigrationSample == null || ControllerUserId != _eosHostMigrationSample.LocalUserIdText)
                return;

            Vector2 moveDirection = SampleInput.ReadMoveDirection();
            transform.position += new Vector3(moveDirection.x, 0f, moveDirection.y) * (_moveSpeed * Time.deltaTime);
        }

        /// <summary>
        /// Colours the avatar from its controller's Product User ID, so a player keeps its colour under every host.
        /// </summary>
        private void ApplyControllerColor()
        {
            uint hash = 0;

            foreach (char character in ControllerUserId)
                hash = hash * 31 + character;

            MaterialPropertyBlock materialPropertyBlock = new();
            materialPropertyBlock.SetColor(BaseColorPropertyId, Color.HSVToRGB(hash % 360 / 360f, 0.7f, 0.9f));
            GetComponent<Renderer>().SetPropertyBlock(materialPropertyBlock);
        }
    }
}
