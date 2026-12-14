using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Nucleus.Integrations.EOS.Samples
{
    /// <summary>
    /// Reads the local player's movement keys for the samples that move an object.
    /// </summary>
    public static class SampleInput
    {
        /// <summary>
        /// Reads WASD and the arrow keys through whichever input handling the project uses.
        /// </summary>
        /// <returns>The direction held, no longer than 1, so a diagonal is not faster than a straight line.</returns>
        public static Vector2 ReadMoveDirection()
        {
#if ENABLE_INPUT_SYSTEM
            Keyboard keyboard = Keyboard.current;

            if (keyboard is null)
                return Vector2.zero;

            float right = keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed ? 1f : 0f;
            float left = keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed ? 1f : 0f;
            float up = keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed ? 1f : 0f;
            float down = keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed ? 1f : 0f;

            return Vector2.ClampMagnitude(new(right - left, up - down), 1f);
#else
            return Vector2.ClampMagnitude(new(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical")), 1f);
#endif
        }
    }
}
