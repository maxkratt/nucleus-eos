using Nucleus.Integrations.Unity.Systems;
using Nucleus.Systems;
using UnityEngine;

namespace Nucleus.Integrations.EOS.Samples.QuickStart
{
    /// <summary>
    /// Moves a player's capsule on the peer that controls it.
    /// </summary>
    /// <remarks>The NetworkTransform beside it sends the movement to everyone else. The host trusts where its players say they are; Nucleus's prediction demos show how to check them instead.</remarks>
    [HelpURL("https://github.com/maxkratt/nucleus-eos/blob/master/Samples~/QuickStart/README.md")]
    public class QuickStartPlayer : NucleusBehaviour
    {
        /// <summary>
        /// How fast the capsule moves, in units per second.
        /// </summary>
        [SerializeField]
        [Tooltip("How fast the capsule moves, in units per second.")]
        private float _moveSpeed = 5f;

        /// <summary>
        /// Moves the capsule from the local player's keys.
        /// </summary>
        private void Update()
        {
            if (!IsController(ControllerType.Client))
                return;

            Vector2 moveDirection = SampleInput.ReadMoveDirection();
            transform.position += new Vector3(moveDirection.x, 0f, moveDirection.y) * (_moveSpeed * Time.deltaTime);
        }
    }
}
