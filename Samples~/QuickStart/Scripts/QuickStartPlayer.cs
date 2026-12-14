using Nucleus.Integrations.Unity.Systems;
using Nucleus.Systems;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Nucleus.Integrations.EOS.Samples.QuickStart
{
    /// <summary>
    /// Moves a player's capsule on the peer that controls it.
    /// </summary>
    /// <remarks>The NetworkTransform beside it sends the movement to everyone else. The host trusts where its players say they are; Nucleus's prediction demos show how to check them instead.</remarks>
    [HelpURL("https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md#quick-start-sample")]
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

            Vector2 moveDirection = Vector2.ClampMagnitude(ReadMoveKeys(), 1f);
            transform.position += new Vector3(moveDirection.x, 0f, moveDirection.y) * (_moveSpeed * Time.deltaTime);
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
