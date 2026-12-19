#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CodeBoost.Performance;
using Epic.OnlineServices;
using Epic.OnlineServices.P2P;
using Nucleus.Connections;
using Nucleus.Integrations.EOS.Lobbies;
using Nucleus.Integrations.EOS.PlayEveryWare;
using Nucleus.Integrations.EOS.Unity;
using Nucleus.Integrations.Unity;
using Nucleus.Integrations.Unity.Managers.Transports;
using Nucleus.Managers.Client;
using Nucleus.Managers.Core;
using Nucleus.Managers.Messages;
using Nucleus.Managers.Server;
using Nucleus.Managers.Transports;
using Nucleus.Transports;
using UnityEngine;
using UnityEngine.Serialization;

namespace Nucleus.Integrations.EOS.Samples.HostAndJoin
{
    /// <summary>
    /// A small screen for trying the EOS transport: log in with Dev Auth or a Device ID, then host, or join a host by its Product User ID or join code.
    /// </summary>
    /// <remarks>
    /// Two instances on one machine need two Product User IDs, so log one in with Dev Auth and the other with its Device ID.
    /// The host and its players must pick the same relay setting, since forced relays and no relays cannot reach each other.
    /// </remarks>
    [HelpURL("https://github.com/maxkratt/nucleus-eos/blob/master/Samples~/HostAndJoin/README.md")]
    public class EosHostAndJoinSample : MonoBehaviour
    {
        /// <summary>
        /// The transport component to host and join with, under the scene's UnityCoreManager.
        /// </summary>
        [SerializeField]
        [Tooltip("The EOS transport component under the scene's UnityCoreManager.")]
        private EosNetworkTransport _eosNetworkTransport;
        /// <summary>
        /// The host and port the Developer Authentication Tool listens on.
        /// </summary>
        [SerializeField]
        [Tooltip("The host and port the Developer Authentication Tool listens on.")]
        private string _devAuthHost = "localhost:8888";
        /// <summary>
        /// The name given to a credential in the Developer Authentication Tool.
        /// </summary>
        [SerializeField]
        [Tooltip("The credential name chosen in the Developer Authentication Tool.")]
        private string _devAuthCredentialName = "";
        /// <summary>
        /// The name EOS shows for a user logged in with a Device ID.
        /// </summary>
        [SerializeField]
        [Tooltip("The name EOS shows for a user logged in with a Device ID.")]
        private string _displayName = "Player";
        /// <summary>
        /// The size of each test payload in bytes, large enough that the transport splits it across many EOS packets.
        /// </summary>
        [SerializeField]
        [Tooltip("The size of each test payload in bytes.")]
        private int _payloadByteCount = 65536;
        /// <summary>
        /// How many payloads the burst button sends in one frame, to fill the outgoing queue.
        /// </summary>
        [SerializeField]
        [Tooltip("How many payloads the burst button sends in one frame.")]
        private int _burstPayloadCount = 64;
        /// <summary>
        /// The outgoing EOS packet queue limit in kilobytes, applied on the next host or join.
        /// <see cref="UnlimitedOutgoingQueueKilobytes"/> removes the limit.
        /// </summary>
        [SerializeField]
        [FormerlySerializedAs("_outgoingQueueMaximumKibibytes")]
        [Tooltip("The outgoing EOS packet queue limit in KiB for the next host or join; 0 removes the limit.")]
        private ulong _outgoingQueueMaximumKilobytes = UnlimitedOutgoingQueueKilobytes;
        /// <summary>
        /// The skin the panel draws with.
        /// </summary>
        /// <remarks>Left empty, the panel draws with Unity's default look.</remarks>
        [SerializeField]
        [Tooltip("The skin the panel draws with. Leave empty for Unity's default look.")]
        private GUISkin _guiSkin;
        /// <summary>
        /// The provider that logs in and supplies the platform to the transport.
        /// </summary>
        private PlayEveryWarePlatformProvider? _platformProvider;
        /// <summary>
        /// Opens a join code while hosting, and finds the host behind one when joining.
        /// </summary>
        private EosJoinCodes? _eosJoinCodes;
        /// <summary>
        /// The Unity transport manager that owns <see cref="_eosNetworkTransport"/>.
        /// </summary>
        private UnityTransportManager? _unityTransportManager;
        /// <summary>
        /// The core transport manager, whose connection events drive the readout.
        /// </summary>
        private TransportManager? _transportManager;
        /// <summary>
        /// The server manager, which sends test payloads to every player while hosting.
        /// </summary>
        private ServerManager? _serverManager;
        /// <summary>
        /// The client manager, whose authentication event updates the readout and starts the launch burst.
        /// </summary>
        private ClientManager? _clientManager;
        /// <summary>
        /// The message manager the test payload handler is registered on.
        /// </summary>
        private MessageManager? _messageManager;
        /// <summary>
        /// The bytes every test payload carries, or <see langword="null"/> before the first send.
        /// </summary>
        /// <remarks>Built once per size and never changed, so a send still queued when the next one starts reads the same bytes.</remarks>
        private byte[]? _payloadBytes;
        /// <summary>
        /// The FNV-1a hash of <see cref="_payloadBytes"/>.
        /// </summary>
        private uint _payloadChecksum;
        /// <summary>
        /// The sequence number of the next test payload sent.
        /// </summary>
        private uint _nextPayloadSequence;
        /// <summary>
        /// The transport once the transport manager has added it, or <see langword="null"/> before the first host or join.
        /// </summary>
        private EosTransport? _eosTransport;
        /// <summary>
        /// The local Product User ID as text, or empty while no user is logged in.
        /// </summary>
        private string _localUserIdText = "";
        /// <summary>
        /// The host's Product User ID or join code as the player typed or pasted it.
        /// </summary>
        private string _hostUserIdText = "";
        /// <summary>
        /// The index into <see cref="_relayControls"/> of the relay setting to connect with.
        /// </summary>
        private int _relayControlIndex;
        /// <summary>
        /// True while this peer's server runs.
        /// </summary>
        private bool _isServerStarted;
        /// <summary>
        /// True while this peer's client runs.
        /// </summary>
        private bool _isClientStarted;
        /// <summary>
        /// True while a login, host, join or stop is in flight, so the buttons cannot start a second one.
        /// </summary>
        private bool _isBusy;
        /// <summary>
        /// The most recent events, oldest first.
        /// </summary>
        private readonly Queue<string> _eventLines = new();
        /// <summary>
        /// The remote players connected to this host, for the debug readout.
        /// </summary>
        /// <remarks>Kept in step with <see cref="OnConnectionRemoteStateChanged"/>, so the readout walks a list rather than asking the engine each frame.</remarks>
        private readonly List<Connection> _remoteConnections = new();
        /// <summary>
        /// The relay settings offered, in the order of <see cref="_relayControlLabels"/>.
        /// </summary>
        private readonly RelayControl[] _relayControls = { RelayControl.AllowRelays, RelayControl.ForceRelays, RelayControl.NoRelays };
        /// <summary>
        /// The labels of <see cref="_relayControls"/>.
        /// </summary>
        private readonly string[] _relayControlLabels = { "Allow relays", "Force relays", "No relays" };

        /// <summary>
        /// The most events <see cref="_eventLines"/> keeps.
        /// </summary>
        private const int MaximumEventLines = 12;
        /// <summary>
        /// The width of the panel, in pixels.
        /// </summary>
        private const float PanelWidth = 420f;
        /// <summary>
        /// The launch argument that logs in with this device's Device ID as the sample starts.
        /// </summary>
        private const string DeviceIdLoginArgument = "-eosDeviceLogin";
        /// <summary>
        /// The launch argument that hosts once the launch login succeeds, taking precedence over <see cref="JoinArgument"/>.
        /// </summary>
        private const string HostArgument = "-eosHost";
        /// <summary>
        /// The launch argument, followed by the host's Product User ID or join code, that joins that host once the launch login succeeds.
        /// </summary>
        private const string JoinArgument = "-eosJoin";
        /// <summary>
        /// The launch argument, followed by an index into <see cref="_relayControlLabels"/>, that picks the relay setting the launch join uses.
        /// </summary>
        private const string RelayArgument = "-eosRelay";
        /// <summary>
        /// The launch argument that sends a burst of <see cref="_burstPayloadCount"/> payloads to the host once the launch join authenticates.
        /// </summary>
        private const string SendBurstArgument = "-eosSendBurst";
        /// <summary>
        /// The <see cref="_outgoingQueueMaximumKilobytes"/> value that removes the queue limit.
        /// </summary>
        private const ulong UnlimitedOutgoingQueueKilobytes = 0;
        /// <summary>
        /// The FNV-1a 32-bit offset basis.
        /// </summary>
        private const uint ChecksumOffsetBasis = 2166136261;
        /// <summary>
        /// The FNV-1a 32-bit prime.
        /// </summary>
        private const uint ChecksumPrime = 16777619;

        /// <summary>
        /// Resolves the managers, subscribes to their events and creates the platform provider.
        /// </summary>
        private void Awake()
        {
            // The panel is taller than a phone held sideways.
            if (Application.isMobilePlatform)
                Screen.orientation = ScreenOrientation.Portrait;

            CoreManager coreManager = NucleusUnity.CoreManager;

            if (coreManager is null || _eosNetworkTransport == null)
            {
                Debug.LogError($"[{nameof(EosHostAndJoinSample)}] needs a bound CoreManager and an assigned [{nameof(EosNetworkTransport)}].");
                enabled = false;

                return;
            }

            _unityTransportManager = _eosNetworkTransport.GetComponentInParent<UnityTransportManager>();
            _transportManager = coreManager.TransportManager;
            _transportManager.ConnectionLocalStateChanged += OnConnectionLocalStateChanged;
            _transportManager.ConnectionRemoteStateChanged += OnConnectionRemoteStateChanged;
            _serverManager = coreManager.ServerManager;
            _clientManager = coreManager.ClientManager;
            _clientManager.LocalClientAuthenticated += OnLocalClientAuthenticated;
            _messageManager = coreManager.MessageManager;
            _messageManager.RegisterMessageHandler<PayloadTestMessage>(OnPayloadTestMessageReceived);

            _platformProvider = new();
            _platformProvider.Ready += OnPlatformReady;
            _eosJoinCodes = new(_platformProvider);
            _eosJoinCodes.CodeLost += OnJoinCodeLost;

            // A user logged in before this woke raises nothing to subscribe to, so adopt it.
            if (_platformProvider.IsReady)
                AdoptLocalUser();

            RunLaunchArguments();
        }

        /// <summary>
        /// Draws the screen.
        /// </summary>
        private void OnGUI()
        {
            SampleGUI.StartPanel(_guiSkin, PanelWidth, "HOST AND JOIN");

            GUI.enabled = !_isBusy;

            if (_localUserIdText.Length == 0)
                DrawLogin();
            else
                DrawSession();

            GUI.enabled = true;

            SampleGUI.Section("EVENTS");

            foreach (string eventLine in _eventLines)
                GUILayout.Label(eventLine);

            SampleGUI.StopPanel();
        }

        /// <summary>
        /// Draws the two ways to log in.
        /// </summary>
        private void DrawLogin()
        {
            SampleGUI.Section("DEV AUTH");
            GUILayout.Label("Host and port");
            _devAuthHost = GUILayout.TextField(_devAuthHost);
            GUILayout.Label("Credential name");
            _devAuthCredentialName = GUILayout.TextField(_devAuthCredentialName);

            if (SampleGUI.PrimaryButton("Log in with Dev Auth"))
                OnDevAuthLoginClicked();

            SampleGUI.Section("DEVICE ID");
            GUILayout.Label("Display name");
            _displayName = GUILayout.TextField(_displayName);

            if (GUILayout.Button("Log in with Device ID"))
                OnDeviceIdLoginClicked();
        }

        /// <summary>
        /// Draws the local user's ID and the host, join and stop controls.
        /// </summary>
        private void DrawSession()
        {
            SampleGUI.Section("YOUR PRODUCT USER ID");
            GUILayout.TextField(_localUserIdText);

            if (GUILayout.Button("Copy ID"))
                GUIUtility.systemCopyBuffer = _localUserIdText;

            if (_isServerStarted || _isClientStarted)
            {
                SampleGUI.Section("SESSION");
                GUILayout.Label(_isServerStarted ? "Hosting." : "Joined as a client.");

                if (_isServerStarted)
                    DrawJoinCode();

                DrawDebug();

                SampleGUI.Section("PAYLOAD TEST");

                if (GUILayout.Button($"Send a {_payloadByteCount} byte reliable payload"))
                    SendPayloads(payloadCount: 1);

                if (GUILayout.Button($"Send a burst of {_burstPayloadCount}"))
                    SendPayloads(_burstPayloadCount);

                if (GUILayout.Button("Stop"))
                    OnStopClicked();

                return;
            }

            SampleGUI.Section("RELAYS");
            _relayControlIndex = GUILayout.Toolbar(_relayControlIndex, _relayControlLabels);

            SampleGUI.Section("HOST");

            if (SampleGUI.PrimaryButton("Host"))
                OnHostClicked();

            SampleGUI.Section("JOIN");
            GUILayout.Label("Host's Product User ID or join code");
            _hostUserIdText = GUILayout.TextField(_hostUserIdText);

            if (GUILayout.Button("Paste ID"))
                _hostUserIdText = GUIUtility.systemCopyBuffer.Trim();

            if (GUILayout.Button("Join"))
                OnJoinClicked();
        }

        /// <summary>
        /// Draws the open join code, or the button that opens one.
        /// </summary>
        private void DrawJoinCode()
        {
            SampleGUI.Section("JOIN CODE");

            if (_eosJoinCodes!.Code.Length == 0)
            {
                if (GUILayout.Button("Open a join code"))
                    OnOpenJoinCodeClicked();

                return;
            }

            GUILayout.TextField(_eosJoinCodes.Code);

            if (GUILayout.Button("Copy code"))
                GUIUtility.systemCopyBuffer = _eosJoinCodes.Code;
        }

        /// <summary>
        /// Draws the NAT type, the packet queue fill and the path of each EOS link.
        /// </summary>
        /// <remarks>A host lists one line per player; its own client never crosses EOS, so it shows as local.</remarks>
        private void DrawDebug()
        {
            if (_eosTransport is null)
                return;

            SampleGUI.Section("DEBUG");
            GUILayout.Label($"NAT type: {_eosTransport.NatType}");

            if (_eosTransport.TryGetPacketQueueInfo(out PacketQueueInfo packetQueueInfo))
            {
                GUILayout.Label($"Outgoing queue: {packetQueueInfo.OutgoingPacketQueueCurrentSizeBytes} / {packetQueueInfo.OutgoingPacketQueueMaxSizeBytes} bytes ({packetQueueInfo.OutgoingPacketQueueCurrentPacketCount} packets)");
                GUILayout.Label($"Incoming queue: {packetQueueInfo.IncomingPacketQueueCurrentSizeBytes} / {packetQueueInfo.IncomingPacketQueueMaxSizeBytes} bytes ({packetQueueInfo.IncomingPacketQueueCurrentPacketCount} packets)");
            }
            else
            {
                GUILayout.Label("Packet queues: unavailable");
            }

            if (_isServerStarted)
            {
                foreach (Connection remoteConnection in _remoteConnections)
                {
                    string pathText = _eosTransport.TryGetNetworkConnectionType(remoteConnection, out NetworkConnectionType networkConnectionType) ? networkConnectionType.ToString() : "local";

                    GUILayout.Label($"Player [{remoteConnection.RemoteAddress}]: {pathText}");
                }
            }
            else if (_transportManager!.TryGetLocalClientConnection(out Connection clientConnection))
            {
                string pathText = _eosTransport.TryGetNetworkConnectionType(clientConnection, out NetworkConnectionType networkConnectionType) ? networkConnectionType.ToString() : "not connected";

                GUILayout.Label($"Host link: {pathText}");
            }
        }

        /// <summary>
        /// Logs in through the Developer Authentication Tool.
        /// </summary>
        private async void OnDevAuthLoginClicked()
        {
            _isBusy = true;

            try
            {
                Result result = await _platformProvider!.LoginWithDevAuthAsync(_devAuthHost, _devAuthCredentialName);

                if (this != null)
                    FinishLogin("Dev Auth", result);
            }
            finally
            {
                _isBusy = false;
            }
        }

        /// <summary>
        /// Logs in with this device's Device ID.
        /// </summary>
        private async void OnDeviceIdLoginClicked()
        {
            _isBusy = true;

            try
            {
                Result result = await _platformProvider!.LoginWithDeviceIdAsync(_displayName);

                if (this != null)
                    FinishLogin("Device ID", result);
            }
            finally
            {
                _isBusy = false;
            }
        }

        /// <summary>
        /// Logs in with a Device ID and joins a host when the launch arguments ask for it, so a build can be tested without clicking.
        /// </summary>
        /// <remarks>
        /// Run it as <c>HostAndJoin.exe -eosDeviceLogin -eosJoin &lt;host Product User ID or join code&gt;</c>, adding <c>-eosRelay 1</c> to force relays or <c>-eosRelay 2</c> to disable them.
        /// Adding <c>-eosSendBurst</c> sends a burst of payloads to the host once the join authenticates.
        /// Run it as <c>HostAndJoin.exe -eosDeviceLogin -eosHost</c> to host instead.
        /// </remarks>
        private async void RunLaunchArguments()
        {
            string[] arguments = Environment.GetCommandLineArgs();

            if (Array.IndexOf(arguments, DeviceIdLoginArgument) < 0)
                return;

            int relayIndex = Array.IndexOf(arguments, RelayArgument);

            if (relayIndex >= 0 && relayIndex + 1 < arguments.Length && int.TryParse(arguments[relayIndex + 1], out int relayControlIndex) && relayControlIndex >= 0 && relayControlIndex < _relayControls.Length)
                _relayControlIndex = relayControlIndex;

            _isBusy = true;
            Result result;

            try
            {
                result = await _platformProvider!.LoginWithDeviceIdAsync(_displayName);
            }
            finally
            {
                _isBusy = false;
            }

            if (this == null)
                return;

            FinishLogin("Device ID", result);

            if (result is Result.Success && Array.IndexOf(arguments, HostArgument) >= 0)
            {
                OnHostClicked();

                return;
            }

            int joinIndex = Array.IndexOf(arguments, JoinArgument);

            if (result is not Result.Success || joinIndex < 0 || joinIndex + 1 >= arguments.Length)
                return;

            /* Subscribed only for this launch, and dropped on the first authentication, so the burst goes out once. */
            if (Array.IndexOf(arguments, SendBurstArgument) >= 0)
                _clientManager!.LocalClientAuthenticated += OnLaunchClientAuthenticated;

            _hostUserIdText = arguments[joinIndex + 1];
            OnJoinClicked();
        }

        /// <summary>
        /// Sends the launch burst to the host once the launch join authenticates.
        /// </summary>
        /// <param name="localClientConnection">This peer's own client connection.</param>
        private void OnLaunchClientAuthenticated(Connection localClientConnection)
        {
            _clientManager!.LocalClientAuthenticated -= OnLaunchClientAuthenticated;

            SendPayloads(_burstPayloadCount);
        }

        /// <summary>
        /// Records how a login ended and adopts the user it logged in.
        /// </summary>
        /// <param name="loginName">The login's name, for the event line.</param>
        /// <param name="result">The login's result.</param>
        /// <remarks>A login that finds a user already logged in raises no Ready event, so the user is adopted here as well.</remarks>
        private void FinishLogin(string loginName, Result result)
        {
            AddEventLine($"The {loginName} login finished with [{result}].");

            if (result is Result.Success)
                AdoptLocalUser();
        }

        /// <summary>
        /// Starts this peer as the host.
        /// </summary>
        private async void OnHostClicked()
        {
            _isBusy = true;

            try
            {
                if (await TryPrepareTransportAsync() && this != null)
                    await _unityTransportManager!.StartHostAsync(_eosNetworkTransport);
            }
            finally
            {
                _isBusy = false;
            }
        }

        /// <summary>
        /// Opens a join code for this host through EOS Lobbies.
        /// </summary>
        private async void OnOpenJoinCodeClicked()
        {
            _isBusy = true;

            try
            {
                Result result = await _eosJoinCodes!.OpenAsync();

                if (this != null)
                    AddEventLine(result is Result.Success ? $"The join code [{_eosJoinCodes.Code}] is open." : $"Opening a join code failed with [{result}].");
            }
            finally
            {
                _isBusy = false;
            }
        }

        /// <summary>
        /// Joins the host whose Product User ID or join code the player entered.
        /// </summary>
        private async void OnJoinClicked()
        {
            _isBusy = true;

            try
            {
                ProductUserId? hostUserId;

                if (EosJoinCodes.TryNormalizeCode(_hostUserIdText, out string joinCode))
                {
                    EosHostLookup eosHostLookup = await _eosJoinCodes!.FindHostAsync(joinCode);

                    if (this == null)
                        return;

                    AddEventLine($"Looking up the join code [{joinCode}] finished with [{eosHostLookup.Result}].");
                    hostUserId = eosHostLookup.HostUserId;
                }
                else
                {
                    hostUserId = ProductUserId.FromString(_hostUserIdText.Trim());
                }

                if (hostUserId is null || !hostUserId.IsValid())
                {
                    AddEventLine("There is no host to join by that ID or code.");

                    return;
                }

                if (await TryPrepareTransportAsync() && this != null)
                {
                    _eosTransport!.HostUserId = hostUserId;
                    await _unityTransportManager!.StartClientAsync(_eosNetworkTransport);
                }
            }
            finally
            {
                _isBusy = false;
            }
        }

        /// <summary>
        /// Stops the server and the client by removing the transport, so the next host or join adds a fresh one.
        /// </summary>
        /// <remarks>A transport only shut down keeps its place in the transport manager with its sockets returned, and is never added again.</remarks>
        private void OnStopClicked()
        {
            _unityTransportManager!.ShutdownAll();
            ReadStartedStates();
        }

        /// <summary>
        /// Has the transport manager add the transport, then hands it the provider and the chosen relay setting.
        /// </summary>
        /// <returns><see langword="true"/> when the transport is ready to connect.</returns>
        private async Task<bool> TryPrepareTransportAsync()
        {
            if (_unityTransportManager == null)
            {
                AddEventLine($"No [{nameof(UnityTransportManager)}] owns the transport component.");

                return false;
            }

            await _unityTransportManager.EnsureAddedAsync();

            EosTransport? eosTransport = _eosNetworkTransport.EosTransport;

            if (eosTransport is null)
            {
                AddEventLine("The EOS transport was not added.");

                return false;
            }

            // Stop removes the transport, so the manager may have added a fresh one since the last host or join.
            if (!ReferenceEquals(eosTransport, _eosTransport))
            {
                if (_eosTransport is not null)
                    _eosTransport.PeerConnectionClosed -= OnPeerConnectionClosed;

                _eosTransport = eosTransport;
                _eosTransport.PeerConnectionClosed += OnPeerConnectionClosed;
            }

            _eosTransport.PlatformProvider = _platformProvider;
            _eosTransport.Settings.RelayControl = _relayControls[_relayControlIndex];
            _eosTransport.Settings.OutgoingPacketQueueMaximumBytes = _outgoingQueueMaximumKilobytes == UnlimitedOutgoingQueueKilobytes
                ? EosTransportSettings.UnsetPacketQueueMaximumBytes
                : _outgoingQueueMaximumKilobytes * 1024;

            return true;
        }

        /// <summary>
        /// Sends test payloads on the reliable channel: to every player while hosting, else to the host.
        /// </summary>
        /// <param name="payloadCount">How many payloads to send this frame.</param>
        private void SendPayloads(int payloadCount)
        {
            if (_payloadBytes is null || _payloadBytes.Length != _payloadByteCount)
            {
                _payloadBytes = new byte[_payloadByteCount];
                new System.Random(_payloadByteCount).NextBytes(_payloadBytes);
                _payloadChecksum = ComputeChecksum(new(_payloadBytes));
            }

            Connection? serverConnection = null;

            if (!_isServerStarted && !_transportManager!.TryGetServerConnection(out serverConnection))
            {
                AddEventLine("There is no host to send the payload to.");

                return;
            }

            uint firstSequence = _nextPayloadSequence;

            for (int i = 0; i < payloadCount; i++)
            {
                PayloadTestMessage payloadTestMessage = new() { Sequence = _nextPayloadSequence++, Checksum = _payloadChecksum, Bytes = new(_payloadBytes) };

                if (_isServerStarted)
                    _serverManager!.SendMessage(Channel.Reliable, payloadTestMessage);
                else
                    serverConnection!.SendMessage(Channel.Reliable, payloadTestMessage);
            }

            AddEventLine($"Sent payloads [{firstSequence}] to [{_nextPayloadSequence - 1}] of [{_payloadByteCount}] bytes.");
        }

        /// <summary>
        /// Checks a test payload against the checksum it carries and records the result.
        /// </summary>
        /// <param name="messageContext">Who sent the payload and whether it was read from bytes.</param>
        /// <param name="payloadTestMessage">The payload.</param>
        private void OnPayloadTestMessageReceived(in MessageContext messageContext, PayloadTestMessage payloadTestMessage)
        {
            ArraySegment<byte> bytes = payloadTestMessage.Bytes;
            bool isIntact = ComputeChecksum(bytes) == payloadTestMessage.Checksum;
            string senderText = messageContext.IsSenderServer ? "the host" : $"player [{messageContext.SenderConnection.RemoteAddress}]";

            AddEventLine($"Received payload [{payloadTestMessage.Sequence}] of [{bytes.Count}] bytes from {senderText}: {(isIntact ? "intact" : "CORRUPT")}.");

            if (messageContext.IsDeserialized && bytes.Array is not null)
                TrackedArrayPool<byte>.Return(bytes.Array);
        }

        /// <summary>
        /// Shows the local user's ID once a login completes.
        /// </summary>
        /// <param name="eosPlatformProvider">The provider that became ready.</param>
        private void OnPlatformReady(IEosPlatformProvider eosPlatformProvider) => AdoptLocalUser();

        /// <summary>
        /// Reads the local user's ID into <see cref="_localUserIdText"/>.
        /// </summary>
        private void AdoptLocalUser() => _localUserIdText = _platformProvider!.LocalUserId?.ToString() ?? "";

        /// <summary>
        /// Records a change to this peer's own server or client.
        /// </summary>
        /// <param name="connectionStateChange">The change the transport reported.</param>
        private void OnConnectionLocalStateChanged(ConnectionStateChange connectionStateChange)
        {
            ReadStartedStates();
            AddEventLine($"The local [{connectionStateChange.NetworkRole}] is now [{connectionStateChange.Connection.LocalState}].");
        }

        /// <summary>
        /// Records the host accepting this peer's client, which only counts as started from here on.
        /// </summary>
        /// <param name="localClientConnection">This peer's own client connection.</param>
        private void OnLocalClientAuthenticated(Connection localClientConnection)
        {
            ReadStartedStates();
            AddEventLine("The host authenticated the local client.");
        }

        /// <summary>
        /// Records a player arriving at or leaving this host.
        /// </summary>
        /// <param name="connectionStateChange">The change the transport reported.</param>
        private void OnConnectionRemoteStateChanged(ConnectionStateChange connectionStateChange)
        {
            if (!connectionStateChange.IsRemoteStateChange)
                return;

            Connection connection = connectionStateChange.Connection;

            if (connection.RemoteState is RemoteConnectionState.Connected)
            {
                if (!_remoteConnections.Contains(connection))
                    _remoteConnections.Add(connection);
            }
            else
            {
                _remoteConnections.Remove(connection);
            }

            AddEventLine($"Player [{connection.RemoteAddress}] is now [{connection.RemoteState}].");
        }

        /// <summary>
        /// Records the join code going away on its own.
        /// </summary>
        /// <param name="code">The code that stopped working.</param>
        private void OnJoinCodeLost(string code) => AddEventLine($"The join code [{code}] stopped working.");

        /// <summary>
        /// Records why EOS closed a link.
        /// </summary>
        /// <param name="connection">The link's Connection, or <see langword="null"/> when it never finished connecting.</param>
        /// <param name="remoteUserId">The Product User ID of the peer.</param>
        /// <param name="connectionClosedReason">Why the link closed.</param>
        private void OnPeerConnectionClosed(Connection? connection, ProductUserId remoteUserId, ConnectionClosedReason connectionClosedReason)
        {
            ReadStartedStates();
            AddEventLine($"EOS closed a link with reason [{connectionClosedReason}].");
        }

        /// <summary>
        /// Reads whether this peer's server and client run, and closes the join code once the server has stopped.
        /// </summary>
        /// <remarks>Read on every edge that can change them: a local state change, an authentication, a closed link and a stop.</remarks>
        private void ReadStartedStates()
        {
            _isServerStarted = _transportManager!.IsServerStarted;
            _isClientStarted = _transportManager.IsClientStarted;

            if (_isServerStarted)
                return;

            _remoteConnections.Clear();

            /* A failed close is logged by the join codes themselves, and EOS removes the lobby once this user goes offline. */
            _ = _eosJoinCodes!.CloseAsync();
        }

        /// <summary>
        /// Adds a line to the event list and the console, dropping the oldest past <see cref="MaximumEventLines"/>.
        /// </summary>
        /// <param name="eventLine">The line to add.</param>
        private void AddEventLine(string eventLine)
        {
            Debug.Log($"[{nameof(EosHostAndJoinSample)}] {eventLine}");
            _eventLines.Enqueue(eventLine);

            if (_eventLines.Count > MaximumEventLines)
                _eventLines.Dequeue();
        }

        /// <summary>
        /// Drops every subscription and disposes the provider.
        /// </summary>
        private void OnDestroy()
        {
            if (_transportManager is not null)
            {
                _transportManager.ConnectionLocalStateChanged -= OnConnectionLocalStateChanged;
                _transportManager.ConnectionRemoteStateChanged -= OnConnectionRemoteStateChanged;
            }

            if (_eosTransport is not null)
                _eosTransport.PeerConnectionClosed -= OnPeerConnectionClosed;

            _messageManager?.UnregisterMessageHandler<PayloadTestMessage>(OnPayloadTestMessageReceived);

            if (_clientManager is not null)
            {
                _clientManager.LocalClientAuthenticated -= OnLocalClientAuthenticated;
                _clientManager.LocalClientAuthenticated -= OnLaunchClientAuthenticated;
            }

            if (_eosJoinCodes is not null)
            {
                _eosJoinCodes.CodeLost -= OnJoinCodeLost;
                _eosJoinCodes.Dispose();
            }

            if (_platformProvider is not null)
            {
                _platformProvider.Ready -= OnPlatformReady;
                _platformProvider.Dispose();
            }
        }

        /// <summary>
        /// Hashes bytes with 32-bit FNV-1a.
        /// </summary>
        /// <param name="bytes">The bytes to hash.</param>
        /// <returns>The hash.</returns>
        private static uint ComputeChecksum(ArraySegment<byte> bytes)
        {
            uint checksum = ChecksumOffsetBasis;

            for (int i = 0; i < bytes.Count; i++)
                checksum = (checksum ^ bytes.Array![bytes.Offset + i]) * ChecksumPrime;

            return checksum;
        }
    }
}
