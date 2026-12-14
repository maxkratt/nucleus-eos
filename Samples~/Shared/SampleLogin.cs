using System.Threading.Tasks;
using Epic.OnlineServices;
using Nucleus.Integrations.EOS.PlayEveryWare;

namespace Nucleus.Integrations.EOS.Samples
{
    /// <summary>
    /// Logs a sample in to EOS with Dev Auth or a Device ID.
    /// </summary>
    public static class SampleLogin
    {
        /// <summary>
        /// The address the Developer Authentication Tool listens on.
        /// </summary>
        private const string DevAuthHost = "localhost:8888";
        /// <summary>
        /// The name EOS shows for a user logged in with a Device ID.
        /// </summary>
        private const string DisplayName = "Player";

        /// <summary>
        /// Logs in with a Developer Authentication Tool credential, or with this device's Device ID when there is none.
        /// </summary>
        /// <param name="platformProvider">The provider to log in through, which the transport then uses.</param>
        /// <param name="devAuthCredentialName">The credential's name in the Developer Authentication Tool, or empty to use the Device ID.</param>
        /// <returns>The login's result.</returns>
        /// <remarks>Two instances on one machine share a Device ID, so one of them needs a credential.</remarks>
        public static Task<Result> LogInAsync(PlayEveryWarePlatformProvider platformProvider, string devAuthCredentialName) => devAuthCredentialName.Length == 0
            ? platformProvider.LoginWithDeviceIdAsync(DisplayName)
            : platformProvider.LoginWithDevAuthAsync(DevAuthHost, devAuthCredentialName);
    }
}
