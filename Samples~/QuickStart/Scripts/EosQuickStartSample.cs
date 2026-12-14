#nullable enable annotations
using System.Threading.Tasks;
using Epic.OnlineServices;
using Nucleus.Integrations.EOS.Lobbies;
using Nucleus.Integrations.EOS.PlayEveryWare;
using Nucleus.Integrations.EOS.Unity;
using Nucleus.Integrations.Unity;
using Nucleus.Integrations.Unity.Managers.Transports;
using Nucleus.Managers.Core;
using Nucleus.Managers.Transports;
using Nucleus.Transports;
using UnityEngine;

namespace Nucleus.Integrations.EOS.Samples.QuickStart
{
    /// <summary>
    /// The shortest path to a playable session: log in, host for a join code or type one to join, and move a capsule.
    /// </summary>
    /// <remarks>The scene's NetworkPlayerSpawner gives each player a capsule, so nothing here spawns anything.</remarks>
    [HelpURL("https://github.com/maxkratt/nucleus-eos/blob/master/Samples~/QuickStart/README.md")]
    public class EosQuickStartSample : MonoBehaviour
    {
        /// <summary>
        /// The transport component to host and join with, beside the scene's UnityTransportManager.
        /// </summary>
        [SerializeField]
        [Tooltip("The EOS transport component beside the scene's UnityTransportManager.")]
        private EosNetworkTransport _eosNetworkTransport;
        /// <summary>
        /// The credential to log in with through the Developer Authentication Tool, or empty to log in with this device's Device ID.
        /// </summary>
        /// <remarks>Two instances on one machine share a Device ID, so one of them needs a credential.</remarks>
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
        /// Opens a join code while hosting, and finds the host behind one when joining.
        /// </summary>
        private EosJoinCodes? _eosJoinCodes;
        /// <summary>
        /// The manager that owns <see cref="_eosNetworkTransport"/>.
        /// </summary>
        private UnityTransportManager? _unityTransportManager;
        /// <summary>
        /// The core transport manager, whose connection events say whether this peer is in a session.
        /// </summary>
        private TransportManager? _transportManager;
        /// <summary>
        /// The join code the player typed.
        /// </summary>
        private string _typedCode = "";
        /// <summary>
        /// What happened last, for the player to read.
        /// </summary>
        private string _statusText = "Logging in...";
        /// <summary>
        /// True while a login, host or join is in flight, so the buttons cannot start a second one.
        /// </summary>
        private bool _isBusy = true;
        /// <summary>
        /// True while this peer hosts or its client is connected.
        /// </summary>
        private bool _isInSession;

        /// <summary>
        /// The width of the panel, in pixels.
        /// </summary>
        private const float PanelWidth = 320f;

        /// <summary>
        /// Resolves the managers and creates the platform provider, which must exist before the login.
        /// </summary>
        private void Awake()
        {
            CoreManager coreManager = NucleusUnity.BoundCoreManager;

            if (coreManager is null || _eosNetworkTransport == null)
            {
                Debug.LogError($"[{nameof(EosQuickStartSample)}] needs a bound CoreManager and an assigned [{nameof(EosNetworkTransport)}].");
                enabled = false;

                return;
            }

            _unityTransportManager = _eosNetworkTransport.GetComponentInParent<UnityTransportManager>();
            _transportManager = coreManager.TransportManager;
            _transportManager.ConnectionLocalStateChanged += OnConnectionLocalStateChanged;

            _platformProvider = new();
            _eosJoinCodes = new(_platformProvider);
        }

        /// <summary>
        /// Logs in to EOS.
        /// </summary>
        private async void Start()
        {
            Result result = await SampleLogin.LogInAsync(_platformProvider!, _devAuthCredentialName);

            // Without a login there is nothing to host or join with, so the buttons stay off.
            _isBusy = result is not Result.Success;
            _statusText = result is Result.Success ? "Logged in." : $"The login failed with [{result}].";
        }

        /// <summary>
        /// Draws the host and join controls, or the session once in one.
        /// </summary>
        private void OnGUI()
        {
            SampleGUI.BeginPanel(_guiSkin, PanelWidth, "QUICK START");

            GUILayout.Label(_statusText);
            GUI.enabled = !_isBusy;

            if (_isInSession)
                DrawSession();
            else
                DrawHostAndJoin();

            GUI.enabled = true;

            SampleGUI.EndPanel();
        }

        /// <summary>
        /// Draws the controls that enter a session.
        /// </summary>
        private void DrawHostAndJoin()
        {
            if (SampleGUI.PrimaryButton("Host"))
                Host();

            SampleGUI.Section("JOIN CODE");
            _typedCode = GUILayout.TextField(_typedCode);

            if (GUILayout.Button("Join"))
                Join();
        }

        /// <summary>
        /// Draws the host's join code and the way out.
        /// </summary>
        private void DrawSession()
        {
            if (_eosJoinCodes!.Code.Length > 0)
            {
                SampleGUI.Section("SHARE THIS CODE");
                GUILayout.TextField(_eosJoinCodes.Code);
            }

            GUILayout.Label("Move with WASD or the arrow keys.");

            if (GUILayout.Button("Leave"))
                Leave();
        }

        /// <summary>
        /// Hosts, then opens a join code for other players.
        /// </summary>
        private async void Host()
        {
            _isBusy = true;

            await PrepareTransportAsync();
            await _unityTransportManager!.StartHostAsync(_eosNetworkTransport);

            if (this == null)
                return;

            if (_transportManager!.IsServerStarted)
            {
                Result result = await _eosJoinCodes!.OpenAsync();

                if (result is not Result.Success)
                    _statusText = $"Opening a join code failed with [{result}].";
            }
            else
            {
                _statusText = "Hosting failed. The console says why.";
            }

            _isBusy = false;
        }

        /// <summary>
        /// Finds the host behind the typed code and joins it.
        /// </summary>
        private async void Join()
        {
            _isBusy = true;

            EosHostLookup eosHostLookup = await _eosJoinCodes!.FindHostAsync(_typedCode);

            if (this == null)
                return;

            if (eosHostLookup.Result is Result.Success)
            {
                _statusText = "Joining...";

                await PrepareTransportAsync();

                _eosNetworkTransport.EosTransport!.HostUserId = eosHostLookup.HostUserId;
                await _unityTransportManager!.StartClientAsync(_eosNetworkTransport);
            }
            else
            {
                _statusText = $"Finding the host failed with [{eosHostLookup.Result}].";
            }

            _isBusy = false;
        }

        /// <summary>
        /// Leaves the session and closes its join code.
        /// </summary>
        private void Leave()
        {
            // A failed close needs no handling, since EOS removes the lobby once this user goes offline.
            _ = _eosJoinCodes!.CloseAsync();
            _unityTransportManager!.ShutdownAll();

            _isInSession = false;
            _statusText = "Left the session.";
        }

        /// <summary>
        /// Has the transport manager add the transport, then hands it the logged-in user.
        /// </summary>
        /// <returns>The task tracking the preparation.</returns>
        /// <remarks>Leaving removes the transport, so every host and join starts here.</remarks>
        private async Task PrepareTransportAsync()
        {
            await _unityTransportManager!.EnsureAddedAsync();

            _eosNetworkTransport.EosTransport!.PlatformProvider = _platformProvider;
        }

        /// <summary>
        /// Records whether this peer is in a session each time its own server or client changes state.
        /// </summary>
        /// <param name="connectionStateChange">The change the transport reported.</param>
        private void OnConnectionLocalStateChanged(ConnectionStateChange connectionStateChange)
        {
            LocalConnectionState localConnectionState = connectionStateChange.Connection.LocalState;

            if (localConnectionState is LocalConnectionState.Connected)
            {
                _isInSession = true;
                _statusText = _transportManager!.IsServerStarted ? "Hosting." : "Joined.";
            }
            else if (localConnectionState is LocalConnectionState.Disconnected)
            {
                _isInSession = _transportManager!.IsServerStarted;
                _statusText = "Disconnected.";
            }
        }

        /// <summary>
        /// Drops the subscription and disposes what <see cref="Awake"/> created.
        /// </summary>
        private void OnDestroy()
        {
            if (_transportManager is not null)
                _transportManager.ConnectionLocalStateChanged -= OnConnectionLocalStateChanged;

            _eosJoinCodes?.Dispose();
            _platformProvider?.Dispose();
        }
    }
}
