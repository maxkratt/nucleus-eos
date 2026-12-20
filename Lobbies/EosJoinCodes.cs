#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading.Tasks;
using CodeBoost.Logging;
using Epic.OnlineServices;
using Epic.OnlineServices.Lobby;

namespace Nucleus.Integrations.EOS.Lobbies
{
    /// <summary>
    /// Shares a host's Product User ID through EOS Lobbies as a short join code that players can read out or type.
    /// </summary>
    /// <remarks>
    /// The host opens a code with <see cref="OpenAsync"/>, which creates a public lobby named after the code with the host as its only member. A player passes the code to <see cref="FindHostAsync"/>, which reads the lobby's owner without joining it, and sets the answer as <see cref="EosTransport.HostUserId"/>.
    /// The lobby only carries the ID: it does not start, stop or limit the Nucleus session, so open a code once the server runs and close it when the server stops.
    /// The EOS client's policy must allow lobbies. EOS advises against mixing lobbies that choose their own ID, as these do, with lobbies that do not, so a game that already runs its own lobbies should publish the host's ID in those instead.
    /// Use it on the thread that ticks the platform, where EOS raises its callbacks. Dispose it when it is no longer used.
    /// </remarks>
    public sealed class EosJoinCodes : IDisposable
    {
        /// <summary>
        /// The open code has stopped working without <see cref="CloseAsync"/> being called, because EOS closed its lobby or dropped the host from it.
        /// </summary>
        /// <remarks>
        /// Raised on the thread that ticks the platform, after <see cref="Code"/> has been emptied. Players already connected are unaffected; open a new code to let more in.
        /// It is not raised when the platform is released. An exception a handler throws is logged.
        /// </remarks>
        public event CodeLostHandler? CodeLost;
        /// <summary>
        /// Handler for the <see cref="CodeLost"/> event.
        /// </summary>
        /// <param name="code">The code that stopped working.</param>
        public delegate void CodeLostHandler(string code);

        /// <summary>
        /// The code players join this host by, or empty while none is open.
        /// </summary>
        public string Code { get; private set; } = string.Empty;

        /// <summary>
        /// The most detailed messages this object logs.
        /// </summary>
        /// <remarks>CodeBoost's game-wide logger level still applies on top.</remarks>
        public LoggerLevel LogLevel = LoggerLevel.Information;

        /// <summary>
        /// How many characters a code holds.
        /// </summary>
        public const int CodeLength = 6;

        /// <summary>
        /// Supplies the platform and the logged-in user.
        /// </summary>
        private readonly IEosPlatformProvider _platformProvider;

        /// <summary>
        /// Completes the <see cref="OpenAsync"/> in flight, or <see langword="null"/> while none is.
        /// </summary>
        private TaskCompletionSource<Result>? _openTaskCompletionSource;

        /// <summary>
        /// The code the <see cref="OpenAsync"/> in flight is asking EOS for.
        /// </summary>
        private string _requestedCode = string.Empty;

        /// <summary>
        /// How many codes the <see cref="OpenAsync"/> in flight has asked EOS for.
        /// </summary>
        private uint _requestedCodeCount;

        /// <summary>
        /// True when <see cref="CloseAsync"/> was called while <see cref="OpenAsync"/> was in flight, so the lobby is destroyed as soon as it exists.
        /// </summary>
        private bool _isCloseRequested;

        /// <summary>
        /// The user that owns the lobby, held so the lobby is destroyed on behalf of the user that created it.
        /// </summary>
        private ProductUserId? _lobbyOwnerUserId;

        /// <summary>
        /// The id of the member status notification, or <see cref="Common.INVALID_NOTIFICATIONID"/> while no code is open.
        /// </summary>
        private ulong _memberStatusNotificationId = Common.INVALID_NOTIFICATIONID;

        /// <summary>
        /// True once <see cref="Dispose"/> has run.
        /// </summary>
        private bool _isDisposed;

        /// <summary>
        /// The lookups EOS has not answered yet.
        /// </summary>
        /// <remarks>Held so their search handles are released while the platform still exists.</remarks>
        private readonly List<PendingLookup> _pendingLookups = new();

        /// <summary>
        /// The lobby closures EOS has not answered yet.
        /// </summary>
        private readonly List<TaskCompletionSource<Result>> _pendingCloses = new();

        /// <summary>
        /// The characters a code is drawn from: digits and capitals without 0, 1, I and O, which are easily misread.
        /// </summary>
        /// <remarks>There are 32, so a random byte picks one without bias.</remarks>
        private const string CodeCharacters = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

        /// <summary>
        /// What a lobby's ID starts with, before the code.
        /// </summary>
        private const string LobbyIdPrefix = "Nucleus";

        /// <summary>
        /// The bucket EOS files the lobbies under, which it requires and nothing here searches by.
        /// </summary>
        private const string BucketId = "NucleusJoinCode";

        /// <summary>
        /// How many codes one <see cref="OpenAsync"/> tries while EOS reports them taken.
        /// </summary>
        private const uint MaximumRequestedCodes = 4;

        /// <summary>
        /// Creates an instance for a platform provider.
        /// </summary>
        /// <param name="platformProvider">Supplies the platform and the logged-in user, usually the one set as <see cref="EosTransport.PlatformProvider"/>.</param>
        public EosJoinCodes(IEosPlatformProvider platformProvider)
        {
            _platformProvider = platformProvider ?? throw new ArgumentNullException(nameof(platformProvider));
            _platformProvider.Releasing += OnPlatformProviderReleasing;
        }

        /// <summary>
        /// Opens a join code for the logged-in user, which <see cref="Code"/> then holds.
        /// </summary>
        /// <returns>
        /// <see cref="Result.Success"/> once the code works, or when one is already open; <see cref="Result.AlreadyPending"/> while an earlier call runs; <see cref="Result.NotConfigured"/> while the provider is not ready;
        /// <see cref="Result.Canceled"/> when the code was closed or the platform released meanwhile; otherwise the EOS result that failed.
        /// </returns>
        public Task<Result> OpenAsync()
        {
            if (_isDisposed)
                return Task.FromResult(Result.Canceled);

            if (Code.Length > 0)
                return Task.FromResult(Result.Success);

            if (_openTaskCompletionSource is not null)
                return Task.FromResult(Result.AlreadyPending);

            if (!TryGetLobbyInterface(out LobbyInterface lobbyInterface, out ProductUserId localUserId))
                return Task.FromResult(Result.NotConfigured);

            TaskCompletionSource<Result> openTaskCompletionSource = new();

            _openTaskCompletionSource = openTaskCompletionSource;
            _isCloseRequested = false;
            _requestedCodeCount = 0;
            _lobbyOwnerUserId = localUserId;

            RequestLobby(lobbyInterface, localUserId);

            return openTaskCompletionSource.Task;
        }

        /// <summary>
        /// Closes the open code, so no more players find this host by it.
        /// </summary>
        /// <returns><see cref="Result.Success"/> once EOS has destroyed the lobby, or when there was none to close; <see cref="Result.Canceled"/> when the platform was released meanwhile; otherwise the EOS result that failed.</returns>
        /// <remarks>
        /// <see cref="Code"/> is emptied at once. Players already connected are unaffected.
        /// Called while <see cref="OpenAsync"/> runs, it returns at once, and the opening ends with <see cref="Result.Canceled"/>.
        /// </remarks>
        public Task<Result> CloseAsync()
        {
            if (_openTaskCompletionSource is not null)
                _isCloseRequested = true;

            if (Code.Length == 0)
                return Task.FromResult(Result.Success);

            string lobbyId = GetLobbyId(Code);

            ForgetCode();

            if (_lobbyOwnerUserId is null || !TryGetLobbyInterface(out LobbyInterface lobbyInterface, out _))
                return Task.FromResult(Result.NotConfigured);

            return DestroyLobbyAsync(lobbyInterface, _lobbyOwnerUserId, lobbyId);
        }

        /// <summary>
        /// Finds the host that has a join code open.
        /// </summary>
        /// <param name="code">The code as the player typed it. Case, spaces and hyphens do not matter.</param>
        /// <returns>
        /// The host's Product User ID, or why there is none: <see cref="Result.InvalidParameters"/> for text that cannot be a code, <see cref="Result.NotFound"/> when no host has it open, <see cref="Result.NotConfigured"/> while the provider is not ready,
        /// <see cref="Result.Canceled"/> when the platform was released meanwhile, or the EOS result that failed.
        /// </returns>
        /// <remarks>A host that crashed can still be found until EOS notices, and joining it then times out.</remarks>
        public Task<EosHostLookup> FindHostAsync(string code)
        {
            if (!TryNormalizeCode(code, out string normalizedCode))
                return Task.FromResult(new EosHostLookup(Result.InvalidParameters, hostUserId: null));

            if (_isDisposed)
                return Task.FromResult(new EosHostLookup(Result.Canceled, hostUserId: null));

            if (!TryGetLobbyInterface(out LobbyInterface lobbyInterface, out ProductUserId localUserId))
                return Task.FromResult(new EosHostLookup(Result.NotConfigured, hostUserId: null));

            CreateLobbySearchOptions createLobbySearchOptions = new() { MaxResults = 1 };
            Result result = lobbyInterface.CreateLobbySearch(ref createLobbySearchOptions, out LobbySearch lobbySearch);

            if (result is not Result.Success)
                return Task.FromResult(new EosHostLookup(result, hostUserId: null));

            LobbySearchSetLobbyIdOptions lobbySearchSetLobbyIdOptions = new() { LobbyId = GetLobbyId(normalizedCode) };
            result = lobbySearch.SetLobbyId(ref lobbySearchSetLobbyIdOptions);

            if (result is not Result.Success)
            {
                lobbySearch.Release();

                return Task.FromResult(new EosHostLookup(result, hostUserId: null));
            }

            PendingLookup pendingLookup = new(lobbySearch);
            _pendingLookups.Add(pendingLookup);

            LobbySearchFindOptions lobbySearchFindOptions = new() { LocalUserId = localUserId };
            lobbySearch.Find(ref lobbySearchFindOptions, pendingLookup, OnLobbySearchCompleted);

            return pendingLookup.TaskCompletionSource.Task;
        }

        /// <summary>
        /// Closes the open code and stops listening to the provider.
        /// </summary>
        /// <remarks>The lobby is destroyed in the background while the platform keeps ticking.</remarks>
        public void Dispose()
        {
            if (_isDisposed)
                return;

            _isDisposed = true;

            /* The result has nobody left to read it; a failure leaves a lobby EOS removes once this user goes offline. */
            _ = CloseAsync();

            /* Lookups and closures in flight still hold native handles or waiting callers, so the Releasing subscription stays until they are done. */
            UnsubscribeWhenDone();
        }

        /// <summary>
        /// Turns a code as a player typed it into the form <see cref="Code"/> has.
        /// </summary>
        /// <param name="text">The text to read.</param>
        /// <param name="code">The code, or empty when this returns false.</param>
        /// <returns><see langword="true"/> when the text, without spaces and hyphens and in capitals, is <see cref="CodeLength"/> characters a code can hold.</returns>
        public static bool TryNormalizeCode(string? text, out string code)
        {
            code = string.Empty;

            if (text is null)
                return false;

            Span<char> characters = stackalloc char[CodeLength];
            int characterCount = 0;

            foreach (char character in text)
            {
                if (character is '-' || char.IsWhiteSpace(character))
                    continue;

                char upperCharacter = char.ToUpperInvariant(character);

                if (characterCount == CodeLength || CodeCharacters.IndexOf(upperCharacter) < 0)
                    return false;

                characters[characterCount++] = upperCharacter;
            }

            if (characterCount != CodeLength)
                return false;

            code = new(characters);

            return true;
        }

        /// <summary>
        /// Draws a random code.
        /// </summary>
        /// <returns>The code.</returns>
        internal static string CreateCode()
        {
            Span<byte> randomBytes = stackalloc byte[CodeLength];
            Span<char> characters = stackalloc char[CodeLength];

            RandomNumberGenerator.Fill(randomBytes);

            for (int i = 0; i < CodeLength; i++)
                characters[i] = CodeCharacters[randomBytes[i] % CodeCharacters.Length];

            return new(characters);
        }

        /// <summary>
        /// Gets the platform's lobby interface and the logged-in user.
        /// </summary>
        /// <param name="lobbyInterface">The lobby interface.</param>
        /// <param name="localUserId">The logged-in user.</param>
        /// <returns><see langword="true"/> when the provider is ready.</returns>
        private bool TryGetLobbyInterface(out LobbyInterface lobbyInterface, out ProductUserId localUserId)
        {
            lobbyInterface = null!;
            localUserId = null!;

            if (_platformProvider is not { IsReady: true, PlatformInterface: { } platformInterface, LocalUserId: { } readyUserId })
                return false;

            lobbyInterface = platformInterface.GetLobbyInterface();
            localUserId = readyUserId;

            return lobbyInterface is not null;
        }

        /// <summary>
        /// Asks EOS for a lobby under a fresh code.
        /// </summary>
        /// <param name="lobbyInterface">The lobby interface.</param>
        /// <param name="localUserId">The user that will own the lobby.</param>
        private void RequestLobby(LobbyInterface lobbyInterface, ProductUserId localUserId)
        {
            _requestedCode = CreateCode();
            _requestedCodeCount++;

            /* A full lobby is never found, so it gets every slot EOS allows although only the host takes one. */
            CreateLobbyOptions createLobbyOptions = new()
            {
                LocalUserId = localUserId,
                LobbyId = GetLobbyId(_requestedCode),
                BucketId = BucketId,
                MaxLobbyMembers = LobbyInterface.MAX_LOBBY_MEMBERS,
                PermissionLevel = LobbyPermissionLevel.Publicadvertised,
                DisableHostMigration = true
            };

            lobbyInterface.CreateLobby(ref createLobbyOptions, _openTaskCompletionSource, OnLobbyCreated);
        }

        /// <summary>
        /// Has EOS destroy a lobby.
        /// </summary>
        /// <param name="lobbyInterface">The lobby interface.</param>
        /// <param name="lobbyOwnerUserId">The user that owns the lobby.</param>
        /// <param name="lobbyId">The lobby's ID.</param>
        /// <returns>EOS's result, or <see cref="Result.Canceled"/> when the platform is released first.</returns>
        private Task<Result> DestroyLobbyAsync(LobbyInterface lobbyInterface, ProductUserId lobbyOwnerUserId, string lobbyId)
        {
            TaskCompletionSource<Result> closeTaskCompletionSource = new();
            _pendingCloses.Add(closeTaskCompletionSource);

            DestroyLobbyOptions destroyLobbyOptions = new() { LocalUserId = lobbyOwnerUserId, LobbyId = lobbyId };
            lobbyInterface.DestroyLobby(ref destroyLobbyOptions, closeTaskCompletionSource, OnLobbyDestroyed);

            return closeTaskCompletionSource.Task;
        }

        /// <summary>
        /// Finishes or retries an opening once EOS has answered it.
        /// </summary>
        /// <param name="createLobbyCallbackInfo">EOS's answer.</param>
        private void OnLobbyCreated(ref CreateLobbyCallbackInfo createLobbyCallbackInfo)
        {
            /* An opening the platform's release already ended has nothing left to finish. */
            if (_openTaskCompletionSource is not { } openTaskCompletionSource || !ReferenceEquals(openTaskCompletionSource, createLobbyCallbackInfo.ClientData))
                return;

            Result result = createLobbyCallbackInfo.ResultCode;
            bool isPlatformReady = TryGetLobbyInterface(out LobbyInterface lobbyInterface, out ProductUserId localUserId);

            if (result is Result.LobbyLobbyAlreadyExists && isPlatformReady && !_isCloseRequested && _requestedCodeCount < MaximumRequestedCodes)
            {
                _lobbyOwnerUserId = localUserId;
                RequestLobby(lobbyInterface, localUserId);

                return;
            }

            _openTaskCompletionSource = null;

            if (result is not Result.Success)
            {
                EosLog.LogWarning<EosJoinCodes>(LogLevel, $"EOS could not open a join code: [{result}].");
            }
            else if (_isCloseRequested || !isPlatformReady)
            {
                result = Result.Canceled;

                if (isPlatformReady)
                    _ = DestroyLobbyAsync(lobbyInterface, _lobbyOwnerUserId!, GetLobbyId(_requestedCode));
            }
            else
            {
                Code = _requestedCode;

                AddNotifyLobbyMemberStatusReceivedOptions addNotifyLobbyMemberStatusReceivedOptions = new();
                _memberStatusNotificationId = lobbyInterface.AddNotifyLobbyMemberStatusReceived(ref addNotifyLobbyMemberStatusReceivedOptions, clientData: null, OnLobbyMemberStatusReceived);
            }

            UnsubscribeWhenDone();
            openTaskCompletionSource.TrySetResult(result);
        }

        /// <summary>
        /// Finishes a closure once EOS has answered it.
        /// </summary>
        /// <param name="destroyLobbyCallbackInfo">EOS's answer.</param>
        private void OnLobbyDestroyed(ref DestroyLobbyCallbackInfo destroyLobbyCallbackInfo)
        {
            if (destroyLobbyCallbackInfo.ClientData is not TaskCompletionSource<Result> closeTaskCompletionSource || !_pendingCloses.Remove(closeTaskCompletionSource))
                return;

            if (destroyLobbyCallbackInfo.ResultCode is not Result.Success)
                EosLog.LogWarning<EosJoinCodes>(LogLevel, $"EOS could not close a join code: [{destroyLobbyCallbackInfo.ResultCode}].");

            UnsubscribeWhenDone();
            closeTaskCompletionSource.TrySetResult(destroyLobbyCallbackInfo.ResultCode);
        }

        /// <summary>
        /// Reads the host out of a finished search and releases the search.
        /// </summary>
        /// <param name="lobbySearchFindCallbackInfo">EOS's answer.</param>
        /// <remarks>The handles are read and released here rather than after an await, which could resume once the platform is gone.</remarks>
        private void OnLobbySearchCompleted(ref LobbySearchFindCallbackInfo lobbySearchFindCallbackInfo)
        {
            if (lobbySearchFindCallbackInfo.ClientData is not PendingLookup pendingLookup || !_pendingLookups.Remove(pendingLookup))
                return;

            Result result = lobbySearchFindCallbackInfo.ResultCode;
            ProductUserId? hostUserId = null;

            if (result is Result.Success)
                result = ReadLobbyOwner(pendingLookup.LobbySearch, out hostUserId);

            pendingLookup.LobbySearch.Release();

            UnsubscribeWhenDone();
            pendingLookup.TaskCompletionSource.TrySetResult(new(result, hostUserId));
        }

        /// <summary>
        /// Drops the code when EOS closes its lobby or removes the host from it.
        /// </summary>
        /// <param name="lobbyMemberStatusReceivedCallbackInfo">The member status EOS reported.</param>
        private void OnLobbyMemberStatusReceived(ref LobbyMemberStatusReceivedCallbackInfo lobbyMemberStatusReceivedCallbackInfo)
        {
            if (Code.Length == 0 || lobbyMemberStatusReceivedCallbackInfo.LobbyId != GetLobbyId(Code))
                return;

            LobbyMemberStatus lobbyMemberStatus = lobbyMemberStatusReceivedCallbackInfo.CurrentStatus;
            bool isHostRemoved = lobbyMemberStatus is LobbyMemberStatus.Left or LobbyMemberStatus.Disconnected or LobbyMemberStatus.Kicked && Equals(lobbyMemberStatusReceivedCallbackInfo.TargetUserId, _lobbyOwnerUserId);

            if (lobbyMemberStatus is not LobbyMemberStatus.Closed && !isHostRemoved)
                return;

            string lostCode = Code;

            ForgetCode();
            EosLog.LogWarning<EosJoinCodes>(LogLevel, $"The join code [{lostCode}] stopped working: EOS reported its lobby as [{lobbyMemberStatus}].");

            try
            {
                CodeLost?.Invoke(lostCode);
            }
            catch (Exception exception)
            {
                EosLog.LogError<EosJoinCodes>(LogLevel, $"A [{nameof(CodeLost)}] handler threw [{exception}].");
            }
        }

        /// <summary>
        /// Lets go of everything that belongs to the platform while it still exists, and ends every call in flight with <see cref="Result.Canceled"/>.
        /// </summary>
        /// <param name="eosPlatformProvider">The provider whose platform is about to be released.</param>
        /// <remarks>The lobby is left for EOS to remove, since the platform will not tick again to send a request.</remarks>
        private void OnPlatformProviderReleasing(IEosPlatformProvider eosPlatformProvider)
        {
            ForgetCode();

            TaskCompletionSource<Result>? openTaskCompletionSource = _openTaskCompletionSource;
            PendingLookup[] pendingLookups = _pendingLookups.ToArray();
            TaskCompletionSource<Result>[] pendingCloses = _pendingCloses.ToArray();

            _openTaskCompletionSource = null;
            _pendingLookups.Clear();
            _pendingCloses.Clear();

            foreach (PendingLookup pendingLookup in pendingLookups)
                pendingLookup.LobbySearch.Release();

            UnsubscribeWhenDone();
            openTaskCompletionSource?.TrySetResult(Result.Canceled);

            foreach (PendingLookup pendingLookup in pendingLookups)
                pendingLookup.TaskCompletionSource.TrySetResult(new(Result.Canceled, hostUserId: null));

            foreach (TaskCompletionSource<Result> pendingClose in pendingCloses)
                pendingClose.TrySetResult(Result.Canceled);
        }

        /// <summary>
        /// Empties <see cref="Code"/> and stops listening to its lobby.
        /// </summary>
        private void ForgetCode()
        {
            Code = string.Empty;

            if (_memberStatusNotificationId is Common.INVALID_NOTIFICATIONID)
                return;

            try
            {
                _platformProvider.PlatformInterface?.GetLobbyInterface()?.RemoveNotifyLobbyMemberStatusReceived(_memberStatusNotificationId);
            }
            catch (InvalidOperationException exception)
            {
                /* With domain reload off the EOS wrapper's callback table can hold a stale entry under the same id. The notification itself is gone by now. */
                EosLog.LogWarning<EosJoinCodes>(LogLevel, $"The EOS wrapper threw after removing a lobby notification, which is harmless: [{exception.Message}]");
            }

            _memberStatusNotificationId = Common.INVALID_NOTIFICATIONID;
        }

        /// <summary>
        /// Stops listening to the provider once this is disposed and nothing is in flight.
        /// </summary>
        private void UnsubscribeWhenDone()
        {
            if (_isDisposed && _openTaskCompletionSource is null && _pendingLookups.Count == 0 && _pendingCloses.Count == 0)
                _platformProvider.Releasing -= OnPlatformProviderReleasing;
        }

        /// <summary>
        /// Reads the owner of the lobby a search found.
        /// </summary>
        /// <param name="lobbySearch">The finished search.</param>
        /// <param name="hostUserId">The owner, or <see langword="null"/> when there is none.</param>
        /// <returns><see cref="Result.Success"/>, <see cref="Result.NotFound"/> when the search found no lobby or no owner, or the EOS result that failed.</returns>
        private static Result ReadLobbyOwner(LobbySearch lobbySearch, out ProductUserId? hostUserId)
        {
            hostUserId = null;

            LobbySearchGetSearchResultCountOptions lobbySearchGetSearchResultCountOptions = new();

            if (lobbySearch.GetSearchResultCount(ref lobbySearchGetSearchResultCountOptions) == 0)
                return Result.NotFound;

            LobbySearchCopySearchResultByIndexOptions lobbySearchCopySearchResultByIndexOptions = new() { LobbyIndex = 0 };
            Result result = lobbySearch.CopySearchResultByIndex(ref lobbySearchCopySearchResultByIndexOptions, out LobbyDetails lobbyDetails);

            if (result is not Result.Success)
                return result;

            LobbyDetailsGetLobbyOwnerOptions lobbyDetailsGetLobbyOwnerOptions = new();
            hostUserId = lobbyDetails.GetLobbyOwner(ref lobbyDetailsGetLobbyOwnerOptions);
            lobbyDetails.Release();

            return hostUserId is null ? Result.NotFound : Result.Success;
        }

        /// <summary>
        /// Gets the ID of the lobby behind a code.
        /// </summary>
        /// <param name="code">The code.</param>
        /// <returns>The lobby's ID.</returns>
        private static string GetLobbyId(string code) => $"{LobbyIdPrefix}{code}";

        /// <summary>
        /// A lookup EOS has not answered yet.
        /// </summary>
        private sealed class PendingLookup
        {
            /// <summary>
            /// Completes the caller's task.
            /// </summary>
            public readonly TaskCompletionSource<EosHostLookup> TaskCompletionSource = new();
            /// <summary>
            /// The native search, released when the lookup ends.
            /// </summary>
            public readonly LobbySearch LobbySearch;

            /// <summary>
            /// Creates a lookup for a search about to run.
            /// </summary>
            /// <param name="lobbySearch">The search.</param>
            public PendingLookup(LobbySearch lobbySearch) => LobbySearch = lobbySearch;
        }
    }
}
