using Nucleus.Integrations.Unity.Systems;
using Nucleus.Systems;
using UnityEngine;

namespace Nucleus.Integrations.EOS.Samples.HostMigration
{
    /// <summary>
    /// Circles the middle of the world on whichever peer is hosting, so a handover shows as a pause.
    /// </summary>
    /// <remarks>Each step starts from where the object stands, so a new host carries on from where the last one left it.</remarks>
    [HelpURL("https://github.com/maxkratt/nucleus-eos/blob/master/Documentation~/Setup.md#host-migration-sample")]
    public class MigrationOrbiter : NucleusBehaviour
    {
        /// <summary>
        /// How fast the object circles, in degrees per second.
        /// </summary>
        [SerializeField]
        [Tooltip("How fast the object circles, in degrees per second.")]
        private float _degreesPerSecond = 45f;

        /// <summary>
        /// Moves the object along its circle.
        /// </summary>
        private void Update()
        {
            if (IsController(ControllerType.Server))
                transform.RotateAround(Vector3.zero, Vector3.up, _degreesPerSecond * Time.deltaTime);
        }
    }
}
