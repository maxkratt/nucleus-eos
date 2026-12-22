#nullable enable annotations
using System;
using System.Threading.Tasks;
using CodeBoost.Logging;
using Epic.OnlineServices;
using Epic.OnlineServices.Connect;
using Epic.OnlineServices.Platform;
using PlayEveryWare.EpicOnlineServices;
using UnityEngine;

namespace Nucleus.Integrations.EOS.PlayEveryWare
{
    /// <summary>
    /// An <see cref="IEosPlatformProvider"/> backed by PlayEveryWare's <see cref="EOSManager"/>, with optional login through the Connect interface.
    /// </summary>
    /// <remarks>
    /// <see cref="EOSManager"/> creates and ticks the platform, on Unity's main thread, which also runs the Nucleus network loop.
    /// The provider is ready once <see cref="EOSManager"/> holds a platform and the provider has heard a Connect login succeed, through the login methods here or through <see cref="EOSManager"/>'s StartConnectLogin methods directly.
    /// It records the user from those logins rather than reading <see cref="EOSManager"/>'s, because <see cref="EOSManager"/> keeps its user in a static that outlives the platform: with domain reload off, the next play session would inherit a user whose native handle died with the released platform.
    /// So create the provider before logging in, and a game that sets the user another way, by creating a user or transferring a Device ID account, should log in once more afterwards.
    /// <see cref="EOSManager"/> refreshes a Connect login before it expires, by logging in again with the options of the first successful login in the process; for an Epic account login it takes a fresh ID token first.
    /// Keep to one login type per run, since a later login of another type is refreshed with the first one's credentials.
    /// PlayEveryWare publishes <see cref="EOSManager"/> only through its static Instance, so the provider reads it there.
    /// Dispose the provider when it is no longer used, so <see cref="EOSManager"/> stops calling it.
    /// </remarks>
    public class PlayEveryWarePlatformProvider : IEosPlatformProvider, IEOSOnConnectLogin, IDisposable
    {
        /// <inheritdoc/>
        /// <remarks>Raised on Unity's main thread after each successful Connect login, the refreshes <see cref="EOSManager"/> makes among them.</remarks>
        public event BecameReadyHandler? BecameReady;

        /// <inheritdoc/>
        /// <remarks>Raised on Unity's main thread when <see cref="EOSManager"/> shuts down as the application quits, which in the Editor includes leaving play mode, before it releases the platform.</remarks>
        public event ReleasingHandler? Releasing;

        /// <summary>
        /// How long a login method waits before it gives up and reports <see cref="Result.TimedOut"/>.
        /// <see cref="UnsetLoginTimeoutSeconds"/> waits for as long as the login takes.
        /// </summary>
        /// <remarks>
        /// Read when a login method is called.
        /// A timed out login is abandoned, not cancelled: should EOS finish it later, the provider still becomes ready and raises <see cref="BecameReady"/>.
        /// Until it finishes, the login methods report <see cref="Result.AlreadyPending"/>.
        /// </remarks>
        public float LoginTimeoutSeconds = DefaultLoginTimeoutSeconds;

        /// <inheritdoc/>
        public PlatformInterface? PlatformInterface => EOSManager.Instance.GetEOSPlatformInterface();

        /// <inheritdoc/>
        /// <remarks>Set by each successful Connect login the provider hears, and cleared when the platform is released.</remarks>
        public ProductUserId? LocalUserId { get; private set; }

        /// <inheritdoc/>
        public bool IsReady => PlatformInterface is not null && LocalUserId is not null;

        /// <summary>
        /// The value of <see cref="LoginTimeoutSeconds"/> that disables the timeout.
        /// </summary>
        public const float UnsetLoginTimeoutSeconds = 0f;

        /// <summary>
        /// The default value of <see cref="LoginTimeoutSeconds"/>.
        /// </summary>
        public const float DefaultLoginTimeoutSeconds = 30f;

        /// <summary>
        /// True while a login method is running, until it finishes or times out.
        /// </summary>
        private bool _isLoggingIn;

        /// <summary>
        /// True once <see cref="Dispose"/> has run, so the close listener <see cref="EOSManager"/> still holds raises nothing.
        /// </summary>
        private bool _isDisposed;

        /// <summary>
        /// Creates a new instance and starts listening for Connect logins and for the application closing.
        /// </summary>
        /// <remarks>
        /// <see cref="EOSManager"/> offers no way to remove a close listener, so a disposed provider stays in its list and ignores the call.
        /// </remarks>
        public PlayEveryWarePlatformProvider()
        {
            EOSManager.Instance.AddConnectLoginListener(this);
            EOSManager.Instance.AddApplicationCloseListener(OnApplicationClosing);
        }

        /// <summary>
        /// Logs in with this device's Device ID, creating the Device ID and the Product User ID the first time.
        /// </summary>
        /// <param name="displayName">The name EOS shows for the user, at most 32 characters.</param>
        /// <returns>
        /// <see cref="Result.Success"/> once logged in, or when any user is already logged in, whatever its login type; <see cref="Result.AlreadyPending"/> while another login runs;
        /// <see cref="Result.NotConfigured"/> before <see cref="EOSManager"/> has created the platform; <see cref="Result.TimedOut"/> past <see cref="LoginTimeoutSeconds"/>; otherwise the EOS result that failed.
        /// </returns>
        /// <remarks>
        /// The recommended login: it needs no account and no user interaction, but the user is tied to this device and is lost if the device is wiped.
        /// Call it after <see cref="EOSManager"/> has woken, from a Start method or later.
        /// </remarks>
        public Task<Result> LoginWithDeviceIdAsync(string displayName)
        {
            if (!TryStartLogin(out Result result))
                return Task.FromResult(result);

            return FinishLoginAsync(LoginWithDeviceIdStepsAsync(displayName));
        }

        /// <summary>
        /// Logs in with an Epic account: the persistent login when one is stored, otherwise the account portal.
        /// </summary>
        /// <returns>The same results as <see cref="LoginWithDeviceIdAsync"/>.</returns>
        /// <remarks>
        /// The account portal opens a browser or overlay for the user to sign in, so keep <see cref="LoginTimeoutSeconds"/> long enough for them, or unset it.
        /// The first login for an account creates its Product User ID.
        /// </remarks>
        public Task<Result> LoginWithEpicAccountAsync()
        {
            if (!TryStartLogin(out Result result))
                return Task.FromResult(result);

            return FinishLoginAsync(LoginWithEpicAccountStepsAsync());
        }

        /// <summary>
        /// Logs in with an Epic account named in EOS's Developer Authentication Tool, for development only.
        /// </summary>
        /// <param name="host">The host and port the Developer Authentication Tool listens on, such as "localhost:8888".</param>
        /// <param name="credentialName">The name given to the credential in the Developer Authentication Tool.</param>
        /// <returns>The same results as <see cref="LoginWithDeviceIdAsync"/>.</returns>
        /// <remarks>
        /// The tool keeps the account signed in, so the login needs no user interaction once the credential is named.
        /// Each credential maps to one Epic account, so two instances on one machine need two credentials, or one of them logs in with <see cref="LoginWithDeviceIdAsync"/> instead.
        /// The first login for an account creates its Product User ID.
        /// </remarks>
        public Task<Result> LoginWithDevAuthAsync(string host, string credentialName)
        {
            if (!TryStartLogin(out Result result))
                return Task.FromResult(result);

            return FinishLoginAsync(LoginWithDevAuthStepsAsync(host, credentialName));
        }

        /// <summary>
        /// Logs in with a token from another identity provider, such as a Steam session ticket.
        /// </summary>
        /// <param name="externalCredentialType">The identity provider the token comes from.</param>
        /// <param name="token">The token, in the form EOS documents for <paramref name="externalCredentialType"/>.</param>
        /// <param name="displayName">The name EOS shows for the user, at most 32 characters, or <see langword="null"/> for the identity providers that take none.</param>
        /// <returns>The same results as <see cref="LoginWithDeviceIdAsync"/>.</returns>
        /// <remarks>
        /// EOS requires <paramref name="displayName"/> for Amazon, Apple, Google, Nintendo, Oculus and Device ID tokens, and wants none for the rest.
        /// The first login for an external account creates its Product User ID.
        /// <see cref="EOSManager"/> refreshes this login with the same <paramref name="token"/>, which fails for a token that expires first; log in again with a fresh one when the provider stops being ready.
        /// </remarks>
        public Task<Result> LoginWithExternalTokenAsync(ExternalCredentialType externalCredentialType, string token, string? displayName = null)
        {
            if (!TryStartLogin(out Result result))
                return Task.FromResult(result);

            LoginOptions loginOptions = new()
            {
                Credentials = new Credentials { Type = externalCredentialType, Token = token }
            };

            if (displayName is not null)
                loginOptions.UserLoginInfo = new UserLoginInfo { DisplayName = displayName };

            return FinishLoginAsync(ConnectLoginAsync(loginOptions));
        }

        /// <summary>
        /// Records the user of a successful Connect login made through <see cref="EOSManager"/> and raises <see cref="BecameReady"/>.
        /// </summary>
        /// <param name="loginCallbackInfo">The result of the login.</param>
        public void OnConnectLogin(LoginCallbackInfo loginCallbackInfo)
        {
            if (loginCallbackInfo.ResultCode is not Result.Success)
                return;

            LocalUserId = loginCallbackInfo.LocalUserId;

            if (IsReady)
                BecameReady?.Invoke(this);
        }

        /// <summary>
        /// Stops listening for Connect logins and for the application closing.
        /// </summary>
        public void Dispose()
        {
            _isDisposed = true;
            EOSManager.Instance.RemoveConnectLoginListener(this);
        }

        /// <summary>
        /// Raises <see cref="Releasing"/> as <see cref="EOSManager"/> begins to shut down, while the platform still exists.
        /// </summary>
        private void OnApplicationClosing()
        {
            if (_isDisposed)
                return;

            Releasing?.Invoke(this);
            LocalUserId = null;
        }

        /// <summary>
        /// Starts a login unless one cannot or need not run.
        /// </summary>
        /// <param name="result">The result to report when no login starts.</param>
        /// <returns><see langword="true"/> when a login has started; <see langword="false"/> when <paramref name="result"/> holds the outcome instead.</returns>
        private bool TryStartLogin(out Result result)
        {
            if (PlatformInterface is null)
            {
                Logger<PlayEveryWarePlatformProvider>.LogError($"[{nameof(EOSManager)}] has not created the EOS platform yet, so the login cannot start.");
                result = Result.NotConfigured;

                return false;
            }

            if (LocalUserId is not null)
            {
                result = Result.Success;

                return false;
            }

            if (_isLoggingIn)
            {
                result = Result.AlreadyPending;

                return false;
            }

            _isLoggingIn = true;
            result = Result.Success;

            return true;
        }

        /// <summary>
        /// Waits for a login to finish, or for <see cref="LoginTimeoutSeconds"/> to pass, and then lets the next login start.
        /// </summary>
        /// <param name="loginTask">The running login.</param>
        /// <returns>The result of the login, or <see cref="Result.TimedOut"/>.</returns>
        private async Task<Result> FinishLoginAsync(Task<Result> loginTask)
        {
            _ = CompleteLoginAsync(loginTask);

            if (LoginTimeoutSeconds > UnsetLoginTimeoutSeconds)
            {
                Task delayTask = Task.Delay(TimeSpan.FromSeconds(LoginTimeoutSeconds));

                if (await Task.WhenAny(loginTask, delayTask) == delayTask)
                {
                    Logger<PlayEveryWarePlatformProvider>.LogWarning($"The EOS login did not finish within [{LoginTimeoutSeconds}] seconds.");

                    return Result.TimedOut;
                }
            }

            return await loginTask;
        }

        /// <summary>
        /// Lets the next login start once a login has really finished, timed out or not.
        /// </summary>
        /// <param name="loginTask">The running login.</param>
        /// <remarks>A timed out login is still in flight in EOS, so a second one started beside it could open a second account portal or race it to create the user.</remarks>
        private async Task CompleteLoginAsync(Task<Result> loginTask)
        {
            try
            {
                await loginTask;
            }
            finally
            {
                _isLoggingIn = false;
            }
        }

        /// <summary>
        /// Creates this device's Device ID when it has none, then logs in with it.
        /// </summary>
        /// <param name="displayName">The name EOS shows for the user.</param>
        /// <returns>The result of the first step that failed, or <see cref="Result.Success"/>.</returns>
        private async Task<Result> LoginWithDeviceIdStepsAsync(string displayName)
        {
            Result createDeviceIdResult = await CreateDeviceIdAsync();

            if (createDeviceIdResult is not (Result.Success or Result.DuplicateNotAllowed))
            {
                Logger<PlayEveryWarePlatformProvider>.LogError($"Creating the EOS Device ID failed with [{createDeviceIdResult}].");

                return createDeviceIdResult;
            }

            LoginOptions loginOptions = new()
            {
                Credentials = new Credentials { Type = ExternalCredentialType.DeviceidAccessToken, Token = null },
                UserLoginInfo = new UserLoginInfo { DisplayName = displayName }
            };

            return await ConnectLoginAsync(loginOptions);
        }

        /// <summary>
        /// Logs in to the Auth interface with an Epic account, then to the Connect interface with that account's ID token.
        /// </summary>
        /// <returns>The result of the first step that failed, or <see cref="Result.Success"/>.</returns>
        private async Task<Result> LoginWithEpicAccountStepsAsync()
        {
            Epic.OnlineServices.Auth.LoginCallbackInfo authLoginCallbackInfo = await PersistentAuthLoginAsync();

            if (authLoginCallbackInfo.ResultCode is not Result.Success)
                authLoginCallbackInfo = await AccountPortalAuthLoginAsync();

            return await ConnectLoginWithEpicAccountAsync(authLoginCallbackInfo);
        }

        /// <summary>
        /// Logs in to the Auth interface through the Developer Authentication Tool, then to the Connect interface with that account's ID token.
        /// </summary>
        /// <param name="host">The host and port the Developer Authentication Tool listens on.</param>
        /// <param name="credentialName">The name of the credential in the Developer Authentication Tool.</param>
        /// <returns>The result of the first step that failed, or <see cref="Result.Success"/>.</returns>
        private async Task<Result> LoginWithDevAuthStepsAsync(string host, string credentialName)
        {
            Epic.OnlineServices.Auth.LoginCallbackInfo authLoginCallbackInfo = await DevAuthLoginAsync(host, credentialName);

            return await ConnectLoginWithEpicAccountAsync(authLoginCallbackInfo);
        }

        /// <summary>
        /// Logs in to the Connect interface with the ID token of an Epic account the Auth interface has logged in.
        /// </summary>
        /// <param name="authLoginCallbackInfo">The result of the Auth login.</param>
        /// <returns>The result of the first step that failed, the Auth login among them, or <see cref="Result.Success"/>.</returns>
        private async Task<Result> ConnectLoginWithEpicAccountAsync(Epic.OnlineServices.Auth.LoginCallbackInfo authLoginCallbackInfo)
        {
            if (authLoginCallbackInfo.ResultCode is not Result.Success)
            {
                Logger<PlayEveryWarePlatformProvider>.LogError($"The Epic account login failed with [{authLoginCallbackInfo.ResultCode}].");

                return authLoginCallbackInfo.ResultCode;
            }

            Epic.OnlineServices.Auth.CopyIdTokenOptions copyIdTokenOptions = new() { AccountId = authLoginCallbackInfo.LocalUserId };
            Result copyIdTokenResult = PlatformInterface!.GetAuthInterface().CopyIdToken(ref copyIdTokenOptions, out Epic.OnlineServices.Auth.IdToken? idToken);

            if (copyIdTokenResult is not Result.Success || idToken is null)
            {
                Logger<PlayEveryWarePlatformProvider>.LogError($"Copying the Epic account's ID token failed with [{copyIdTokenResult}].");

                return copyIdTokenResult;
            }

            LoginOptions loginOptions = new()
            {
                Credentials = new Credentials { Type = ExternalCredentialType.EpicIdToken, Token = idToken.Value.JsonWebToken }
            };

            return await ConnectLoginAsync(loginOptions);
        }

        /// <summary>
        /// Logs in to the Connect interface, creating the Product User ID when the account has none yet.
        /// </summary>
        /// <param name="loginOptions">The credentials to log in with.</param>
        /// <returns>The result of the first step that failed, or <see cref="Result.Success"/>.</returns>
        /// <remarks>
        /// After creating the user it logs in a second time, because <see cref="EOSManager"/> arranges the refresh, and raises its login event, only for a login.
        /// </remarks>
        private async Task<Result> ConnectLoginAsync(LoginOptions loginOptions)
        {
            LoginCallbackInfo loginCallbackInfo = await StartConnectLoginAsync(loginOptions);

            if (loginCallbackInfo.ResultCode is Result.InvalidUser)
            {
                Result createUserResult = await CreateUserAsync(loginCallbackInfo.ContinuanceToken);

                if (createUserResult is not Result.Success)
                {
                    Logger<PlayEveryWarePlatformProvider>.LogError($"Creating the EOS Product User ID failed with [{createUserResult}].");

                    return createUserResult;
                }

                loginCallbackInfo = await StartConnectLoginAsync(loginOptions);
            }

            if (loginCallbackInfo.ResultCode is not Result.Success)
                Logger<PlayEveryWarePlatformProvider>.LogError($"The EOS Connect login failed with [{loginCallbackInfo.ResultCode}].");

            return loginCallbackInfo.ResultCode;
        }

        /// <summary>
        /// Creates a Device ID for this device.
        /// </summary>
        /// <returns><see cref="Result.Success"/>, <see cref="Result.DuplicateNotAllowed"/> when the device already has one, or the EOS failure.</returns>
        private Task<Result> CreateDeviceIdAsync()
        {
            TaskCompletionSource<Result> taskCompletionSource = new();
            string deviceModel = SystemInfo.deviceModel;

            if (deviceModel.Length > ConnectInterface.CREATEDEVICEID_DEVICEMODEL_MAX_LENGTH)
                deviceModel = deviceModel.Substring(0, ConnectInterface.CREATEDEVICEID_DEVICEMODEL_MAX_LENGTH);

            CreateDeviceIdOptions createDeviceIdOptions = new() { DeviceModel = deviceModel };
            PlatformInterface!.GetConnectInterface().CreateDeviceId(ref createDeviceIdOptions, clientData: null,
                (ref CreateDeviceIdCallbackInfo createDeviceIdCallbackInfo) => taskCompletionSource.TrySetResult(createDeviceIdCallbackInfo.ResultCode));

            return taskCompletionSource.Task;
        }

        /// <summary>
        /// Logs in to the Connect interface through <see cref="EOSManager"/>, which records the Product User ID.
        /// </summary>
        /// <param name="loginOptions">The credentials to log in with.</param>
        /// <returns>The login's result.</returns>
        private static Task<LoginCallbackInfo> StartConnectLoginAsync(LoginOptions loginOptions)
        {
            TaskCompletionSource<LoginCallbackInfo> taskCompletionSource = new();
            EOSManager.Instance.StartConnectLoginWithOptions(loginOptions, loginCallbackInfo => taskCompletionSource.TrySetResult(loginCallbackInfo));

            return taskCompletionSource.Task;
        }

        /// <summary>
        /// Creates a Product User ID through <see cref="EOSManager"/>, which records it.
        /// </summary>
        /// <param name="continuanceToken">The token a Connect login returned for an account with no Product User ID.</param>
        /// <returns>The EOS result.</returns>
        private static Task<Result> CreateUserAsync(ContinuanceToken continuanceToken)
        {
            TaskCompletionSource<Result> taskCompletionSource = new();
            EOSManager.Instance.CreateConnectUserWithContinuanceToken(continuanceToken, createUserCallbackInfo => taskCompletionSource.TrySetResult(createUserCallbackInfo.ResultCode));

            return taskCompletionSource.Task;
        }

        /// <summary>
        /// Logs in to the Auth interface with the Epic account login stored by an earlier login.
        /// </summary>
        /// <returns>The login's result.</returns>
        private static Task<Epic.OnlineServices.Auth.LoginCallbackInfo> PersistentAuthLoginAsync()
        {
            TaskCompletionSource<Epic.OnlineServices.Auth.LoginCallbackInfo> taskCompletionSource = new();
            EOSManager.Instance.StartPersistentLogin(authLoginCallbackInfo => taskCompletionSource.TrySetResult(authLoginCallbackInfo));

            return taskCompletionSource.Task;
        }

        /// <summary>
        /// Logs in to the Auth interface through the account portal, where the user signs in to their Epic account.
        /// </summary>
        /// <returns>The login's result.</returns>
        private static Task<Epic.OnlineServices.Auth.LoginCallbackInfo> AccountPortalAuthLoginAsync()
        {
            TaskCompletionSource<Epic.OnlineServices.Auth.LoginCallbackInfo> taskCompletionSource = new();
            EOSManager.Instance.StartLoginWithLoginTypeAndToken(Epic.OnlineServices.Auth.LoginCredentialType.AccountPortal, id: null, token: null,
                authLoginCallbackInfo => taskCompletionSource.TrySetResult(authLoginCallbackInfo));

            return taskCompletionSource.Task;
        }

        /// <summary>
        /// Logs in to the Auth interface with a credential held by the Developer Authentication Tool.
        /// </summary>
        /// <param name="host">The host and port the Developer Authentication Tool listens on.</param>
        /// <param name="credentialName">The name of the credential in the Developer Authentication Tool.</param>
        /// <returns>The login's result.</returns>
        private static Task<Epic.OnlineServices.Auth.LoginCallbackInfo> DevAuthLoginAsync(string host, string credentialName)
        {
            TaskCompletionSource<Epic.OnlineServices.Auth.LoginCallbackInfo> taskCompletionSource = new();
            EOSManager.Instance.StartLoginWithLoginTypeAndToken(Epic.OnlineServices.Auth.LoginCredentialType.Developer, host, credentialName,
                authLoginCallbackInfo => taskCompletionSource.TrySetResult(authLoginCallbackInfo));

            return taskCompletionSource.Task;
        }
    }
}
