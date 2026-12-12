#nullable enable annotations
using System.Runtime.CompilerServices;
using CodeBoost.Logging;

namespace Nucleus.Integrations.EOS
{
    /// <summary>
    /// Logs the transport's messages through CodeBoost's <see cref="Logger{T0}"/>, filtered first by the transport's own <see cref="EosTransportSettings.LogLevel"/>.
    /// </summary>
    /// <remarks>
    /// CodeBoost only has a game-wide level, which still applies on top of the one passed here.
    /// The message is built before the check, which is acceptable because the transport's repeated warnings are already rate limited.
    /// </remarks>
    internal static class EosLog
    {
        /// <summary>
        /// Checks whether a message of a level is logged under the transport's level.
        /// </summary>
        /// <param name="logLevel">The most detailed messages the transport logs.</param>
        /// <param name="messageLevel">The level of the message.</param>
        /// <returns><see langword="true"/> when <paramref name="logLevel"/> is not <see cref="LoggerLevel.Disabled"/> and <paramref name="messageLevel"/> is no more detailed than it.</returns>
        /// <remarks>An unset level of 0 is below every message level, so it logs nothing.</remarks>
        internal static bool IsEnabled(LoggerLevel logLevel, LoggerLevel messageLevel) => logLevel is not LoggerLevel.Disabled && messageLevel <= logLevel;

        /// <summary>
        /// Logs an error when the transport's level allows it.
        /// </summary>
        /// <typeparam name="T0">The type the message is logged for.</typeparam>
        /// <param name="logLevel">The most detailed messages the transport logs.</param>
        /// <param name="message">The message to log.</param>
        /// <param name="methodName">The calling method, filled in by the compiler.</param>
        internal static void LogError<T0>(LoggerLevel logLevel, string message, [CallerMemberName] string methodName = "")
        {
            if (IsEnabled(logLevel, LoggerLevel.Error))
                Logger<T0>.LogError(message, methodName);
        }

        /// <summary>
        /// Logs a warning when the transport's level allows it.
        /// </summary>
        /// <typeparam name="T0">The type the message is logged for.</typeparam>
        /// <param name="logLevel">The most detailed messages the transport logs.</param>
        /// <param name="message">The message to log.</param>
        /// <param name="methodName">The calling method, filled in by the compiler.</param>
        internal static void LogWarning<T0>(LoggerLevel logLevel, string message, [CallerMemberName] string methodName = "")
        {
            if (IsEnabled(logLevel, LoggerLevel.Warning))
                Logger<T0>.LogWarning(message, methodName);
        }

        /// <summary>
        /// Logs an information message when the transport's level allows it.
        /// </summary>
        /// <typeparam name="T0">The type the message is logged for.</typeparam>
        /// <param name="logLevel">The most detailed messages the transport logs.</param>
        /// <param name="message">The message to log.</param>
        /// <param name="methodName">The calling method, filled in by the compiler.</param>
        internal static void LogInformation<T0>(LoggerLevel logLevel, string message, [CallerMemberName] string methodName = "")
        {
            if (IsEnabled(logLevel, LoggerLevel.Information))
                Logger<T0>.LogInformation(message, methodName);
        }
    }
}
