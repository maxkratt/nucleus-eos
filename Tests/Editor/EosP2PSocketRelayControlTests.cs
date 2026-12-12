#nullable enable annotations
using System.Text.RegularExpressions;
using CodeBoost.Logging;
using Epic.OnlineServices;
using Epic.OnlineServices.P2P;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using ILogger = CodeBoost.Logging.ILogger;

namespace Nucleus.Integrations.EOS.Tests
{
    /// <summary>
    /// Checks how <see cref="EosP2PSocket.TryApplySettings{T0}"/> applies the relay control and the packet queue sizes, without the native EOS library.
    /// </summary>
    public class EosP2PSocketRelayControlTests
    {
        /// <summary>
        /// The Nucleus logger that was registered before the test, restored afterwards.
        /// </summary>
        private ILogger? _previousLogger;

        /// <summary>
        /// The incoming queue size the tests apply.
        /// </summary>
        private const ulong IncomingQueueBytes = 1234;

        /// <summary>
        /// The outgoing queue size the tests apply.
        /// </summary>
        private const ulong OutgoingQueueBytes = 5678;

        /// <summary>
        /// Routes Nucleus logging to the Unity console, so <see cref="LogAssert"/> sees what <see cref="EosP2PSocket"/> logs.
        /// </summary>
        /// <remarks>
        /// The Unity logger is otherwise registered only on entering play mode, so without this the logs would reach the console or not depending on whether the editor had played since its last domain reload.
        /// </remarks>
        [SetUp]
        public void SetUp()
        {
            _previousLogger = LoggingService.Logger;
            LoggingService.UseLogger(new ConsoleLogger());
        }

        /// <summary>
        /// Restores the logger the test replaced.
        /// </summary>
        [TearDown]
        public void TearDown() => LoggingService.UseLogger(_previousLogger);

        /// <summary>
        /// Every relay control reaches EOS unchanged and the settings count as applied.
        /// </summary>
        /// <param name="relayControl">The relay control to apply.</param>
        [TestCase(RelayControl.AllowRelays)]
        [TestCase(RelayControl.ForceRelays)]
        [TestCase(RelayControl.NoRelays)]
        public void RelayControlReachesEosUnchanged(RelayControl relayControl)
        {
            FakeTarget fakeTarget = new();

            bool isApplied = EosP2PSocket.TryApplySettings(fakeTarget, NewSettings(relayControl));

            Assert.IsTrue(isApplied);
            Assert.AreEqual(relayControl, fakeTarget.ReceivedRelayControl);
        }

        /// <summary>
        /// A platform that disables the relay control is warned about, and the queue sizes are still applied.
        /// </summary>
        [Test]
        public void DisabledRelayControlWarnsAndStillAppliesQueueSizes()
        {
            FakeTarget fakeTarget = new() { RelayControlResult = Result.Disabled };
            LogAssert.Expect(LogType.Warning, new Regex("does not allow the EOS relay control"));

            bool isApplied = EosP2PSocket.TryApplySettings(fakeTarget, NewSettings(RelayControl.ForceRelays));

            Assert.IsTrue(isApplied);
            Assert.AreEqual(1, fakeTarget.QueueSizeCallCount);
        }

        /// <summary>
        /// A warning is not logged when the transport's level is <see cref="LoggerLevel.Error"/>, but the settings are still applied.
        /// </summary>
        [Test]
        public void ErrorLogLevelSilencesRelayControlWarning()
        {
            FakeTarget fakeTarget = new() { RelayControlResult = Result.Disabled };
            EosTransportSettings eosTransportSettings = NewSettings(RelayControl.ForceRelays);
            eosTransportSettings.LogLevel = LoggerLevel.Error;

            bool isApplied = EosP2PSocket.TryApplySettings(fakeTarget, eosTransportSettings);

            Assert.IsTrue(isApplied);
            Assert.AreEqual(1, fakeTarget.QueueSizeCallCount);
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>
        /// An error is still logged when the transport's level is <see cref="LoggerLevel.Error"/>.
        /// </summary>
        [Test]
        public void ErrorLogLevelStillLogsErrors()
        {
            FakeTarget fakeTarget = new() { RelayControlResult = Result.InvalidParameters };
            EosTransportSettings eosTransportSettings = NewSettings(RelayControl.NoRelays);
            eosTransportSettings.LogLevel = LoggerLevel.Error;
            LogAssert.Expect(LogType.Error, new Regex("EOS refused the relay control"));

            Assert.IsFalse(EosP2PSocket.TryApplySettings(fakeTarget, eosTransportSettings));
        }

        /// <summary>
        /// An error is not logged when the transport's level is <see cref="LoggerLevel.Disabled"/>, but it still fails the settings.
        /// </summary>
        [Test]
        public void DisabledLogLevelSilencesErrors()
        {
            FakeTarget fakeTarget = new() { RelayControlResult = Result.InvalidParameters };
            EosTransportSettings eosTransportSettings = NewSettings(RelayControl.NoRelays);
            eosTransportSettings.LogLevel = LoggerLevel.Disabled;

            Assert.IsFalse(EosP2PSocket.TryApplySettings(fakeTarget, eosTransportSettings));
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>
        /// A message is logged only when the transport's level is not disabled and is at least as detailed as the message.
        /// </summary>
        /// <param name="logLevel">The transport's level.</param>
        /// <param name="messageLevel">The level of the message.</param>
        /// <param name="isExpected">Whether the message is logged.</param>
        [TestCase(LoggerLevel.Information, LoggerLevel.Information, true)]
        [TestCase(LoggerLevel.Information, LoggerLevel.Error, true)]
        [TestCase(LoggerLevel.Warning, LoggerLevel.Information, false)]
        [TestCase(LoggerLevel.Warning, LoggerLevel.Warning, true)]
        [TestCase(LoggerLevel.Error, LoggerLevel.Warning, false)]
        [TestCase(LoggerLevel.Disabled, LoggerLevel.Error, false)]
        [TestCase((LoggerLevel)0, LoggerLevel.Error, false)]
        public void IsEnabledFiltersByLevel(LoggerLevel logLevel, LoggerLevel messageLevel, bool isExpected) =>
            Assert.AreEqual(isExpected, EosLog.IsEnabled(logLevel, messageLevel));

        /// <summary>
        /// Any other relay control failure is logged as an error, fails the settings and never reaches the queue sizes.
        /// </summary>
        [Test]
        public void RefusedRelayControlLogsErrorAndSkipsQueueSizes()
        {
            FakeTarget fakeTarget = new() { RelayControlResult = Result.InvalidParameters };
            LogAssert.Expect(LogType.Error, new Regex("EOS refused the relay control"));

            bool isApplied = EosP2PSocket.TryApplySettings(fakeTarget, NewSettings(RelayControl.NoRelays));

            Assert.IsFalse(isApplied);
            Assert.AreEqual(0, fakeTarget.QueueSizeCallCount);
        }

        /// <summary>
        /// The queue sizes in the settings reach EOS.
        /// </summary>
        [Test]
        public void QueueSizesReachEos()
        {
            FakeTarget fakeTarget = new();

            bool isApplied = EosP2PSocket.TryApplySettings(fakeTarget, NewSettings(RelayControl.AllowRelays));

            Assert.IsTrue(isApplied);
            Assert.AreEqual(IncomingQueueBytes, fakeTarget.ReceivedIncomingQueueBytes);
            Assert.AreEqual(OutgoingQueueBytes, fakeTarget.ReceivedOutgoingQueueBytes);
        }

        /// <summary>
        /// A queue size failure is logged as an error and fails the settings.
        /// </summary>
        [Test]
        public void RefusedQueueSizeLogsErrorAndFails()
        {
            FakeTarget fakeTarget = new() { QueueSizeResult = Result.InvalidParameters };
            LogAssert.Expect(LogType.Error, new Regex("EOS refused the packet queue sizes"));

            Assert.IsFalse(EosP2PSocket.TryApplySettings(fakeTarget, NewSettings(RelayControl.AllowRelays)));
        }

        /// <summary>
        /// Builds settings with the given relay control and the queue sizes the tests expect.
        /// </summary>
        /// <param name="relayControl">The relay control to set.</param>
        /// <returns>The settings.</returns>
        private static EosTransportSettings NewSettings(RelayControl relayControl)
        {
            EosTransportSettings eosTransportSettings = EosTransportSettings.Default;
            eosTransportSettings.RelayControl = relayControl;
            eosTransportSettings.IncomingPacketQueueMaximumBytes = IncomingQueueBytes;
            eosTransportSettings.OutgoingPacketQueueMaximumBytes = OutgoingQueueBytes;

            return eosTransportSettings;
        }

        /// <summary>
        /// An <see cref="IEosP2PSettingsTarget"/> that records what it received and answers with the configured results.
        /// </summary>
        private sealed class FakeTarget : IEosP2PSettingsTarget
        {
            /// <summary>
            /// The result <see cref="SetRelayControl"/> returns.
            /// </summary>
            public Result RelayControlResult = Result.Success;

            /// <summary>
            /// The result <see cref="SetPacketQueueSize"/> returns.
            /// </summary>
            public Result QueueSizeResult = Result.Success;

            /// <summary>
            /// The relay control the last <see cref="SetRelayControl"/> call carried.
            /// </summary>
            public RelayControl ReceivedRelayControl;

            /// <summary>
            /// The incoming queue size the last <see cref="SetPacketQueueSize"/> call carried.
            /// </summary>
            public ulong ReceivedIncomingQueueBytes;

            /// <summary>
            /// The outgoing queue size the last <see cref="SetPacketQueueSize"/> call carried.
            /// </summary>
            public ulong ReceivedOutgoingQueueBytes;

            /// <summary>
            /// How many times <see cref="SetPacketQueueSize"/> was called.
            /// </summary>
            public int QueueSizeCallCount;

            /// <inheritdoc/>
            public Result SetRelayControl(ref SetRelayControlOptions options)
            {
                ReceivedRelayControl = options.RelayControl;

                return RelayControlResult;
            }

            /// <inheritdoc/>
            public Result SetPacketQueueSize(ref SetPacketQueueSizeOptions options)
            {
                QueueSizeCallCount++;
                ReceivedIncomingQueueBytes = options.IncomingPacketQueueMaxSizeBytes;
                ReceivedOutgoingQueueBytes = options.OutgoingPacketQueueMaxSizeBytes;

                return QueueSizeResult;
            }
        }

        /// <summary>
        /// A Nucleus logger that writes to the Unity console, like the Unity integration's own logger.
        /// </summary>
        /// <remarks>Declared here because this assembly does not reference the Unity integration.</remarks>
        private sealed class ConsoleLogger : ILogger
        {
            /// <inheritdoc/>
            public LoggerSetting GetLoggerSetting() => LoggerSetting.LoggerServiceSetting;

            /// <inheritdoc/>
            public bool DisableUnconditionalDevelopmentStacktrace() => true;

            /// <inheritdoc/>
            public void LogInformation(string message) => Debug.Log(message);

            /// <inheritdoc/>
            public void LogWarning(string message) => Debug.LogWarning(message);

            /// <inheritdoc/>
            public void LogError(string message) => Debug.LogError(message);
        }
    }
}
