#nullable enable annotations
using System.Threading.Tasks;
using Epic.OnlineServices;
using Epic.OnlineServices.Platform;
using NUnit.Framework;
using Nucleus.Integrations.EOS.Lobbies;

namespace Nucleus.Integrations.EOS.Tests
{
    /// <summary>
    /// Checks the parts of <see cref="EosJoinCodes"/> that need no EOS account and make no native EOS call.
    /// </summary>
    public class EosJoinCodesTests
    {
        /// <summary>
        /// How many codes the generator test draws.
        /// </summary>
        private const int DrawnCodeCount = 1000;

        /// <summary>
        /// Every code drawn is already in the form a typed code is normalized to, so a host's code always finds its lobby.
        /// </summary>
        [Test]
        public void CreatedCodesAreNormalized()
        {
            for (int i = 0; i < DrawnCodeCount; i++)
            {
                string code = EosJoinCodes.CreateCode();

                Assert.That(EosJoinCodes.TryNormalizeCode(code, out string normalizedCode), Is.True, $"The code [{code}] was refused.");
                Assert.That(normalizedCode, Is.EqualTo(code));
            }
        }

        /// <summary>
        /// Case, spaces and hyphens in a typed code do not matter.
        /// </summary>
        /// <param name="text">The code as typed.</param>
        [TestCase("ABC234")]
        [TestCase("abc234")]
        [TestCase(" abc-234 ")]
        [TestCase("A B C 2 3 4")]
        public void TypedCodesAreNormalized(string text)
        {
            Assert.That(EosJoinCodes.TryNormalizeCode(text, out string code), Is.True);
            Assert.That(code, Is.EqualTo("ABC234"));
        }

        /// <summary>
        /// Text that cannot be a code is refused: the wrong length, a character codes never use, or a Product User ID.
        /// </summary>
        /// <param name="text">The text as typed.</param>
        [TestCase(null)]
        [TestCase("")]
        [TestCase("ABC23")]
        [TestCase("ABC2345")]
        [TestCase("ABC230")]
        [TestCase("ABCI23")]
        [TestCase("ABC_23")]
        [TestCase("00020123456789abcdef0123456789ab")]
        public void OtherTextIsRefused(string? text)
        {
            Assert.That(EosJoinCodes.TryNormalizeCode(text, out string code), Is.False);
            Assert.That(code, Is.Empty);
        }

        /// <summary>
        /// Without a logged-in user, opening and finding report <see cref="Result.NotConfigured"/> at once, a malformed code <see cref="Result.InvalidParameters"/>, and closing has nothing to do.
        /// </summary>
        [Test]
        public void UnreadyProviderFailsAtOnce()
        {
            using EosJoinCodes eosJoinCodes = new(new UnreadyPlatformProvider());

            Task<Result> openTask = eosJoinCodes.OpenAsync();
            Task<EosHostLookup> findTask = eosJoinCodes.FindHostAsync("ABC234");
            Task<EosHostLookup> malformedFindTask = eosJoinCodes.FindHostAsync("ABC");
            Task<Result> closeTask = eosJoinCodes.CloseAsync();

            Assert.That(openTask.IsCompleted && findTask.IsCompleted && malformedFindTask.IsCompleted && closeTask.IsCompleted, Is.True);
            Assert.That(openTask.Result, Is.EqualTo(Result.NotConfigured));
            Assert.That(findTask.Result.Result, Is.EqualTo(Result.NotConfigured));
            Assert.That(findTask.Result.HostUserId, Is.Null);
            Assert.That(malformedFindTask.Result.Result, Is.EqualTo(Result.InvalidParameters));
            Assert.That(closeTask.Result, Is.EqualTo(Result.Success));
            Assert.That(eosJoinCodes.Code, Is.Empty);
        }

        /// <summary>
        /// A disposed instance lets go of the provider and opens nothing more.
        /// </summary>
        [Test]
        public void DisposeLetsGoOfTheProvider()
        {
            UnreadyPlatformProvider unreadyPlatformProvider = new();
            EosJoinCodes eosJoinCodes = new(unreadyPlatformProvider);

            Assert.That(unreadyPlatformProvider.HasReleasingSubscriber, Is.True);

            eosJoinCodes.Dispose();

            Assert.That(unreadyPlatformProvider.HasReleasingSubscriber, Is.False);
            Assert.That(eosJoinCodes.OpenAsync().Result, Is.EqualTo(Result.Canceled));
        }

        /// <summary>
        /// A provider that never becomes ready.
        /// </summary>
        private sealed class UnreadyPlatformProvider : IEosPlatformProvider
        {
            /// <inheritdoc/>
            public event BecameReadyHandler? BecameReady
            {
                add { }
                remove { }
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
            /// True while anything listens to <see cref="Releasing"/>.
            /// </summary>
            public bool HasReleasingSubscriber => Releasing is not null;
        }
    }
}
