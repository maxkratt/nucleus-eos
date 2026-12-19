#nullable enable annotations
using System.Collections.Generic;
using System.Threading.Tasks;
using Epic.OnlineServices;
using Nucleus.Connections;
using Nucleus.Integrations.EOS.PlayEveryWare;
using Nucleus.Integrations.EOS.Unity;
using Nucleus.Integrations.Newfarm;
using Nucleus.Integrations.Unity;
using Nucleus.Integrations.Unity.Managers.Transports;
using Nucleus.Integrations.Unity.Systems;
using Nucleus.Managers.Core;
using Nucleus.Managers.Server;
using Nucleus.Managers.Transports;
using Nucleus.Transports;
using UnityEngine;

namespace Nucleus.Integrations.EOS.Samples.HostMigration
{
    /// <summary>
    /// Hosts or joins a session that outlives its host: hand hosting over, or close the host, and the world carries on under another player.
    /// </summary>
    /// <remarks>
    /// Needs Nucleus Pro and a reachable session directory.
    /// Players share the session's ID rather than the host's, since the ID stays the same whoever hosts.
    /// A session's host runs as a server without a client, the first host included, because that is what a promoted player becomes.
    /// </remarks>
    [HelpURL("https://github.com/maxkratt/nucleus-eos/blob/master/Samples~/HostMigration/README.md")]
    public class EosHostMigrationSample : MonoBehaviour
    {
        /// <summary>
        /// The local player's Product User ID, or empty until the login finishes.
        /// </summary>
        public string LocalUserIdText { get; private set; } = "";

        /// <summary>
        /// The transport component to host and join with, beside the scene's UnityTransportManager.
        /// </summary>
        [SerializeField]
        [Tooltip("The EOS transport component beside the scene's UnityTransportManager.")]
        private EosNetworkTransport _eosNetworkTransport;
        /// <summary>
        /// The host migration component beside the transport.
        /// </summary>
        [SerializeField]
        [Tooltip("The host migration component beside the EOS transport.")]
        private EosHostMigration _eosHostMigration;
        /// <summary>
        /// The avatar each player gets.
        /// </summary>
        [SerializeField]
        [Tooltip("The networked avatar each player gets.")]
        private MigrationAvatar _avatarPrefab;
        /// <summary>
        /// The object that circles the world while somebody hosts.
        /// </summary>
        [SerializeField]
        [Tooltip("The networked object that circles the world while somebody hosts.")]
        private MigrationOrbiter _orbiterPrefab;
        /// <summary>
        /// The credential to log in with through the Developer Authentication Tool, or empty to log in with this device's Device ID.
        /// </summary>
        [SerializeField]
        [Tooltip("The Developer Authentication Tool credential to log in with. Leave empty to use this device's Device ID.")]
        private string _devAuthCredentialName = "";
        /// <summary>
        /// The skin the panel draws with.
        /// </summary>
        /// <remarks>Left empty, the panel draws with Unity's default look.</remarks>
        [SerializeField]
        [Tooltip("The skin the panel draws with. Leave empty for Unity's default look.")]
        private GUISkin _guiSkin;
        /// <summary>
        /// Logs in and hands the EOS platform to the transport.
        /// </summary>
        private PlayEveryWarePlatformProvider? _platformProvider;
        /// <summary>
        /// The manager that owns <see cref="_eosNetworkTransport"/>.
        /// </summary>
        private UnityTransportManager? _unityTransportManager;
        /// <summary>
        /// The core transport manager, whose connection events say whether this peer hosts.
        /// </summary>
        private TransportManager? _transportManager;
        /// <summary>
        /// The server manager, which announces each player that joins while this peer hosts.
        /// </summary>
        private ServerManager? _serverManager;
        /// <summary>
        /// The coordinator whose events are subscribed to, or <see langword="null"/> until the transport is added.
        /// </summary>
        private NewfarmHostMigration? _newfarmHostMigration;
        /// <summary>
        /// The session ID as the player typed or pasted it.
        /// </summary>
        private string _typedSessionId = "";
        /// <summary>
        /// True while a login, host or join is in flight, so the buttons cannot start a second one.
        /// </summary>
        private bool _isBusy;
        /// <summary>
        /// True from entering a session until it is lost for good.
        /// </summary>
        private bool _isInSession;
        /// <summary>
        /// True while this peer's server runs.
        /// </summary>
        private bool _isHosting;
        /// <summary>
        /// The most recent events, oldest first.
        /// </summary>
        private readonly Queue<string> _eventLines = new();

        /// <summary>
        /// The width of the panel, in pixels.
        /// </summary>
        private const float PanelWidth = 400f;
        /// <summary>
        /// The most events <see cref="_eventLines"/> keeps.
        /// </summary>
        private const int MaximumEventLines = 8;
        /// <summary>
        /// How many orbiters a new world starts with.
        /// </summary>
        private const int OrbiterCount = 3;
        /// <summary>
        /// How far the orbiters circle from the middle of the world, in units.
        /// </summary>
        private const float OrbitRadius = 4f;

        /// <summary>
        /// Resolves the managers and creates the platform provider, which must exist before the login.
        /// </summary>
        private void Awake()
        {
            CoreManager coreManager = NucleusUnity.CoreManager;

            if (coreManager is null || _eosNetworkTransport == null || _eosHostMigration == null || _avatarPrefab == null || _orbiterPrefab == null)
            {
                Debug.LogError($"[{nameof(EosHostMigrationSample)}] needs a bound CoreManager and every reference in its inspector assigned.");
                enabled = false;

                return;
            }

            _unityTransportManager = _eosNetworkTransport.GetComponentInParent<UnityTransportManager>();
            _transportManager = coreManager.TransportManager;
            _transportManager.ConnectionLocalStateChanged += OnConnectionLocalStateChanged;
            _serverManager = coreManager.ServerManager;
            _serverManager.ClientAuthenticated += OnClientAuthenticated;

            _platformProvider = new();

            if (!_serverManager.IsHostMigrationAvailableInEdition)
                AddEventLine("Host migration needs Nucleus Pro, so hosting and joining will fail.");
        }

        /// <summary>
        /// Draws the login, the host and join controls, or the session, whichever the player is at.
        /// </summary>
        private void OnGUI()
        {
            SampleGUI.StartPanel(_guiSkin, PanelWidth, "HOST MIGRATION");

            GUI.enabled = !_isBusy;

            if (LocalUserIdText.Length == 0)
                DrawLogin();
            else if (_isInSession)
                DrawSession();
            else
                DrawHostAndJoin();

            GUI.enabled = true;

            SampleGUI.Section("EVENTS");

            foreach (string eventLine in _eventLines)
                GUILayout.Label(eventLine);

            SampleGUI.StopPanel();
        }

        /// <summary>
        /// Draws the login controls.
        /// </summary>
        private void DrawLogin()
        {
            GUILayout.Label("Dev Auth credential, or empty for this device's Device ID");
            _devAuthCredentialName = GUILayout.TextField(_devAuthCredentialName);

            if (SampleGUI.PrimaryButton("Log in"))
                LogIn();
        }

        /// <summary>
        /// Draws the controls that enter a session.
        /// </summary>
        private void DrawHostAndJoin()
        {
            if (SampleGUI.PrimaryButton("Host a new session"))
                Host();

            SampleGUI.Section("SESSION ID");
            _typedSessionId = GUILayout.TextField(_typedSessionId);

            if (GUILayout.Button("Join"))
                Join();
        }

        /// <summary>
        /// Draws the session's ID and who hosts it.
        /// </summary>
        private void DrawSession()
        {
            GUILayout.Label(_isHosting ? "You are hosting. Session ID:" : "Another player is hosting. Session ID:");
            GUILayout.TextField(_eosHostMigration.SessionId.ToString());

            if (GUILayout.Button("Copy ID"))
                GUIUtility.systemCopyBuffer = _eosHostMigration.SessionId.ToString();

            if (_isHosting && GUILayout.Button("Hand over hosting"))
                AddEventLine(_eosHostMigration.TrySurrenderHosting() ? "Handing the session over..." : "The session could not be handed over.");

            GUILayout.Label("Move with WASD or the arrow keys. Close the host to see another player take over.");
        }

        /// <summary>
        /// Logs in to EOS.
        /// </summary>
        private async void LogIn()
        {
            _isBusy = true;

            Result result = await SampleLogin.LogInAsync(_platformProvider!, _devAuthCredentialName);

            _isBusy = false;
            AddEventLine($"The login finished with [{result}].");

            if (result is Result.Success)
                LocalUserIdText = _platformProvider.LocalUserId!.ToString();
        }

        /// <summary>
        /// Opens a session on this peer and fills its world.
        /// </summary>
        private async void Host()
        {
            _isBusy = true;

            await PrepareTransportAsync();

            _isInSession = await _eosHostMigration.TryStartHostingAsync();
            _isBusy = false;

            if (this == null)
                return;

            AddEventLine(_isInSession ? "Opened a session." : "Opening a session failed.");

            if (_isInSession)
                EnsureWorld();
        }

        /// <summary>
        /// Joins the session whose ID the player entered, whoever hosts it now.
        /// </summary>
        /// <remarks>Joining a session that everyone has left makes this peer its host, which <see cref="OnPromoted"/> handles.</remarks>
        private async void Join()
        {
            if (!ulong.TryParse(_typedSessionId.Trim(), out ulong sessionId))
            {
                AddEventLine("A session ID is a number.");

                return;
            }

            _isBusy = true;

            await PrepareTransportAsync();

            _isInSession = await _eosHostMigration.TryJoinAsync(sessionId);
            _isBusy = false;

            AddEventLine(_isInSession ? "Joined the session." : "Joining the session failed.");
        }

        /// <summary>
        /// Has the transport manager add the transport, hands it the logged-in user, and subscribes to the coordinator that comes with it.
        /// </summary>
        /// <returns>The task tracking the preparation.</returns>
        private async Task PrepareTransportAsync()
        {
            await _unityTransportManager!.EnsureAddedAsync();

            _eosNetworkTransport.EosTransport!.PlatformProvider = _platformProvider;

            if (ReferenceEquals(_newfarmHostMigration, _eosHostMigration.Migration))
                return;

            UnsubscribeFromMigration();

            _newfarmHostMigration = _eosHostMigration.Migration;
            _newfarmHostMigration.Promoting += OnPromoting;
            _newfarmHostMigration.Promoted += OnPromoted;
            _newfarmHostMigration.Rejoined += OnRejoined;
            _newfarmHostMigration.Abandoned += OnAbandoned;
        }

        /// <summary>
        /// Records that this peer was chosen to host next.
        /// </summary>
        private void OnPromoting() => AddEventLine("Taking over as the host...");

        /// <summary>
        /// Carries the world on once this peer hosts the session.
        /// </summary>
        /// <param name="credential">The Product User ID the session is now joined by, which is this peer's own.</param>
        private void OnPromoted(string credential)
        {
            AddEventLine("This player now hosts the session.");
            EnsureWorld();
        }

        /// <summary>
        /// Records that this peer followed the session to its new host.
        /// </summary>
        /// <param name="credential">The new host's Product User ID.</param>
        private void OnRejoined(string credential) => AddEventLine($"Rejoined the session under [{credential}].");

        /// <summary>
        /// Returns to the host and join controls once the session is lost for good.
        /// </summary>
        /// <param name="reason">What went wrong, as a sentence.</param>
        private void OnAbandoned(string reason)
        {
            _isInSession = false;
            AddEventLine($"The session is lost. {reason}");
        }

        /// <summary>
        /// Spawns whatever the world is missing: everything in a new session, and nothing after a handover that kept it.
        /// </summary>
        private void EnsureWorld()
        {
            if (FindAnyObjectByType<MigrationOrbiter>() == null)
            {
                for (int i = 0; i < OrbiterCount; i++)
                    Instantiate(_orbiterPrefab, Quaternion.Euler(0f, 360f / OrbiterCount * i, 0f) * new Vector3(OrbitRadius, 0.5f, 0f), Quaternion.identity);
            }

            // The host has no client connection, so it controls its avatar as the server.
            EnsureAvatar(LocalUserIdText, controllerConnection: null);
        }

        /// <summary>
        /// Gives a player the avatar it already controls, or spawns its first one.
        /// </summary>
        /// <param name="controllerUserId">The player's Product User ID.</param>
        /// <param name="controllerConnection">The player's connection, or <see langword="null"/> for the host itself.</param>
        private void EnsureAvatar(string controllerUserId, Connection? controllerConnection)
        {
            MigrationAvatar? controlledAvatar = null;
            MigrationAvatar[] avatars = FindObjectsByType<MigrationAvatar>();

            foreach (MigrationAvatar avatar in avatars)
            {
                if (avatar.ControllerUserId == controllerUserId)
                    controlledAvatar = avatar;
            }

            if (controlledAvatar == null)
            {
                controlledAvatar = Instantiate(_avatarPrefab, new(avatars.Length * 1.5f - 2f, 1f, -1f), Quaternion.identity);
                controlledAvatar.SetControllerUserId(controllerUserId);
            }

            controlledAvatar.GetComponent<NetworkSystemObject>().SetController(controllerConnection);
        }

        /// <summary>
        /// Gives each player that joins this host its avatar, including those that follow the session here after a handover.
        /// </summary>
        /// <param name="connection">The player's connection, whose address is the Product User ID that EOS verified.</param>
        private void OnClientAuthenticated(Connection connection)
        {
            AddEventLine($"Player [{connection.RemoteAddress}] joined.");
            EnsureAvatar(connection.RemoteAddress, connection);
        }

        /// <summary>
        /// Records whether this peer hosts each time its own server or client changes state.
        /// </summary>
        /// <param name="connectionStateChange">The change the transport reported.</param>
        private void OnConnectionLocalStateChanged(ConnectionStateChange connectionStateChange) => _isHosting = _transportManager!.IsServerStarted;

        /// <summary>
        /// Adds a line to the event list and the console, dropping the oldest past <see cref="MaximumEventLines"/>.
        /// </summary>
        /// <param name="eventLine">The line to add.</param>
        private void AddEventLine(string eventLine)
        {
            Debug.Log($"[{nameof(EosHostMigrationSample)}] {eventLine}");
            _eventLines.Enqueue(eventLine);

            if (_eventLines.Count > MaximumEventLines)
                _eventLines.Dequeue();
        }

        /// <summary>
        /// Drops the subscriptions <see cref="PrepareTransportAsync"/> took.
        /// </summary>
        private void UnsubscribeFromMigration()
        {
            if (_newfarmHostMigration is null)
                return;

            _newfarmHostMigration.Promoting -= OnPromoting;
            _newfarmHostMigration.Promoted -= OnPromoted;
            _newfarmHostMigration.Rejoined -= OnRejoined;
            _newfarmHostMigration.Abandoned -= OnAbandoned;
        }

        /// <summary>
        /// Drops every subscription and disposes the provider.
        /// </summary>
        private void OnDestroy()
        {
            UnsubscribeFromMigration();

            if (_transportManager is not null)
                _transportManager.ConnectionLocalStateChanged -= OnConnectionLocalStateChanged;

            if (_serverManager is not null)
                _serverManager.ClientAuthenticated -= OnClientAuthenticated;

            _platformProvider?.Dispose();
        }
    }
}
