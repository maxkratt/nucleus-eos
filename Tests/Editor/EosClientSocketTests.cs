#nullable enable annotations
using System.Collections;
using System.Diagnostics;
using System.Threading.Tasks;
using Epic.OnlineServices;
using Epic.OnlineServices.P2P;
using Epic.OnlineServices.Platform;
using NUnit.Framework;
using UnityEngine.TestTools;
using Nucleus.Connections;
using Nucleus.Managers.Core;
using Nucleus.Managers.NetworkLoop;
using Nucleus.Transports;

namespace Nucleus.Integrations.EOS.Tests
{
    /// <summary>
    /// Checks the <see cref="EosClientSocket"/> connect path that needs no EOS account and makes no native EOS call.
    /// </summary>
    public class EosClientSocketTests
    {
        /// <summary>
        /// How many times <see cref="EosTransport.PeerConnectionClosed"/> was raised.
        /// </summary>
        private uint _peerConnectionClosedCount;

        /// <summary>
        /// The reason the last <see cref="EosTransport.PeerConnectionClosed"/> carried.
        /// </summary>
        private ConnectionClosedReason _lastConnectionClosedReason;

        /// <summary>
        /// True when the last <see cref="EosTransport.PeerConnectionClosed"/> carried a Connection.
        /// </summary>
        private bool _hasLastClosedConnection;

        /// <summary>
        /// The longest each wait in the test runs, in milliseconds of real time.
        /// </summary>
        private const long WaitLimitMilliseconds = 3000;

        /// <summary>
        /// The tick rate of the test's CoreManager.
        /// </summary>
        private const uint TickRate = 30;

        /// <summary>
        /// The time each manual frame advances the loop by, which is one tick.
        /// </summary>
        private const float TickIntervalMilliseconds = 1000f / TickRate;

        /// <summary>
        /// A client whose platform provider never becomes ready sits in Connecting, then times out to Disconnected, reports <see cref="ConnectionClosedReason.TimedOut"/> and lets go of the provider.
        /// </summary>
        /// <returns>The test's frames.</returns>
        [UnityTest]
        public IEnumerator ClientWithUnreadyProviderTimesOut()
        {
            _peerConnectionClosedCount = 0;
            _hasLastClosedConnection = false;

            ManualLoopStepProvider manualLoopStepProvider = new();
            CoreManager coreManager = new(tickRate: TickRate, networkLoopStepProvider: manualLoopStepProvider);
            NeverReadyPlatformProvider neverReadyPlatformProvider = new();

            /* A managed ProductUserId with no native handle: nothing on this path calls into the native EOS library. */
            EosTransport eosTransport = new()
            {
                PlatformProvider = neverReadyPlatformProvider,
                HostUserId = new ProductUserId()
            };
            /* The transport itself listens for the provider becoming ready, so only the client socket's subscription is counted. */
            uint transportReadySubscriberCount = neverReadyPlatformProvider.ReadySubscriberCount;
            eosTransport.Configuration.ConnectingTimeoutSeconds = 1;
            eosTransport.PeerConnectionClosed += OnPeerConnectionClosed;

            try
            {
                Stopwatch waitStopwatch = Stopwatch.StartNew();
                Task<bool> addTask = coreManager.TransportManager.TryAddTransportAsync(eosTransport);

                while (!addTask.IsCompleted && waitStopwatch.ElapsedMilliseconds < WaitLimitMilliseconds)
                {
                    manualLoopStepProvider.AdvanceFrame();

                    yield return null;
                }

                Assert.That(addTask.IsCompleted && addTask.Result, Is.True, "The transport was not added.");

                waitStopwatch.Restart();
                Task<ConnectionStateChangeResult> connectTask = eosTransport.ConnectAsync(NetworkRole.Client);

                while (!connectTask.IsCompleted && waitStopwatch.ElapsedMilliseconds < WaitLimitMilliseconds)
                {
                    manualLoopStepProvider.AdvanceFrame();

                    yield return null;
                }

                Assert.That(connectTask.IsCompleted, Is.True, "The client connect did not complete.");
                Assert.That(connectTask.Result, Is.EqualTo(ConnectionStateChangeResult.Success));
                Assert.That(eosTransport.ClientSocket.State, Is.EqualTo(LocalConnectionState.Connecting));
                Assert.That(neverReadyPlatformProvider.ReadySubscriberCount, Is.EqualTo(transportReadySubscriberCount + 1u));

                waitStopwatch.Restart();

                while (eosTransport.ClientSocket.State is not LocalConnectionState.Disconnected && waitStopwatch.ElapsedMilliseconds < WaitLimitMilliseconds)
                {
                    manualLoopStepProvider.AdvanceFrame();

                    yield return null;
                }

                Assert.That(eosTransport.ClientSocket.State, Is.EqualTo(LocalConnectionState.Disconnected));
                Assert.That(_peerConnectionClosedCount, Is.EqualTo(1u));
                Assert.That(_lastConnectionClosedReason, Is.EqualTo(ConnectionClosedReason.TimedOut));
                Assert.That(_hasLastClosedConnection, Is.True);
                Assert.That(neverReadyPlatformProvider.ReadySubscriberCount, Is.EqualTo(transportReadySubscriberCount));
            }
            finally
            {
                eosTransport.PeerConnectionClosed -= OnPeerConnectionClosed;
                coreManager.Deinitialize();
            }
        }

        /// <summary>
        /// A provider releasing its platform shuts a connecting client down at once, so the CoreManager's own shutdown afterwards has nothing left to close.
        /// </summary>
        /// <returns>The test's frames.</returns>
        [UnityTest]
        public IEnumerator ProviderReleasingShutsTransportDown()
        {
            ManualLoopStepProvider manualLoopStepProvider = new();
            CoreManager coreManager = new(tickRate: TickRate, networkLoopStepProvider: manualLoopStepProvider);
            NeverReadyPlatformProvider neverReadyPlatformProvider = new();

            /* A managed ProductUserId with no native handle: nothing on this path calls into the native EOS library. */
            EosTransport eosTransport = new()
            {
                PlatformProvider = neverReadyPlatformProvider,
                HostUserId = new ProductUserId()
            };
            /* The transport itself listens for the provider becoming ready, so only the client socket's subscription is counted. */
            uint transportReadySubscriberCount = neverReadyPlatformProvider.ReadySubscriberCount;

            try
            {
                Stopwatch waitStopwatch = Stopwatch.StartNew();
                Task<bool> addTask = coreManager.TransportManager.TryAddTransportAsync(eosTransport);

                while (!addTask.IsCompleted && waitStopwatch.ElapsedMilliseconds < WaitLimitMilliseconds)
                {
                    manualLoopStepProvider.AdvanceFrame();

                    yield return null;
                }

                Assert.That(addTask.IsCompleted && addTask.Result, Is.True, "The transport was not added.");

                waitStopwatch.Restart();
                Task<ConnectionStateChangeResult> connectTask = eosTransport.ConnectAsync(NetworkRole.Client);

                while (!connectTask.IsCompleted && waitStopwatch.ElapsedMilliseconds < WaitLimitMilliseconds)
                {
                    manualLoopStepProvider.AdvanceFrame();

                    yield return null;
                }

                Assert.That(connectTask.IsCompleted, Is.True, "The client connect did not complete.");
                Assert.That(neverReadyPlatformProvider.ReadySubscriberCount, Is.EqualTo(transportReadySubscriberCount + 1u));

                neverReadyPlatformProvider.Release();

                Assert.That(neverReadyPlatformProvider.ReadySubscriberCount, Is.EqualTo(transportReadySubscriberCount), "The client did not stop when the platform was released.");
            }
            finally
            {
                coreManager.Deinitialize();
            }
        }

        /// <summary>
        /// Records each <see cref="EosTransport.PeerConnectionClosed"/>.
        /// </summary>
        /// <param name="connection">The link's Connection.</param>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <param name="connectionClosedReason">Why the link closed.</param>
        private void OnPeerConnectionClosed(Connection? connection, ProductUserId remoteUserId, ConnectionClosedReason connectionClosedReason)
        {
            _peerConnectionClosedCount++;
            _lastConnectionClosedReason = connectionClosedReason;
            _hasLastClosedConnection = connection is not null;
        }

        /// <summary>
        /// Steps the network loop only when the test asks, on the test's thread.
        /// </summary>
        private sealed class ManualLoopStepProvider : INetworkLoopStepProvider
        {
            /// <inheritdoc/>
            public bool IsStarted { get; private set; }

            /// <inheritdoc/>
            public bool IsTickFrame => _networkLoopStepDriver.IsTickFrame;

            /// <summary>
            /// Owns the tick accumulator and the step order.
            /// </summary>
            private readonly NetworkLoopStepDriver _networkLoopStepDriver = new();

            /// <inheritdoc/>
            public void Initialize(NetworkLoopManager networkLoopManager) => _networkLoopStepDriver.Initialize(networkLoopManager, TickIntervalMilliseconds);

            /// <inheritdoc/>
            public void Start() => IsStarted = true;

            /// <inheritdoc/>
            public void Stop() => IsStarted = false;

            /// <inheritdoc/>
            public void Return() { }

            /// <summary>
            /// Runs one frame of exactly one tick: the early steps, receiving included, then the late steps.
            /// </summary>
            public void AdvanceFrame()
            {
                if (!IsStarted)
                    return;

                _networkLoopStepDriver.AdvanceEarly(TickIntervalMilliseconds, isVariableUpdateFrame: true);
                _networkLoopStepDriver.AdvanceLate(TickIntervalMilliseconds, isVariableUpdateFrame: true);
            }
        }

        /// <summary>
        /// A platform provider that never becomes ready, counting its <see cref="Ready"/> subscribers.
        /// </summary>
        private sealed class NeverReadyPlatformProvider : IEosPlatformProvider
        {
            /// <inheritdoc/>
            /// <remarks>Never raised; only its subscribers are counted.</remarks>
            public event ReadyHandler? Ready
            {
                add => ReadySubscriberCount++;
                remove => ReadySubscriberCount--;
            }

            /// <inheritdoc/>
            public event ReleasingHandler? Releasing;

            /// <inheritdoc/>
            public PlatformInterface? PlatformInterface => null;

            /// <inheritdoc/>
            public ProductUserId? LocalUserId => null;

            /// <inheritdoc/>
            public bool IsReady => false;

            /// <summary>
            /// How many handlers are subscribed to <see cref="Ready"/>.
            /// </summary>
            public uint ReadySubscriberCount { get; private set; }

            /// <summary>
            /// Raises <see cref="Releasing"/>, as a provider does just before it releases the platform.
            /// </summary>
            public void Release() => Releasing?.Invoke(this);
        }
    }
}
