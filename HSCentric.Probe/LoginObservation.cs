using System.Threading;
using Blizzard.GameService.SDK.Client.Integration;

namespace HSCentric.Probe
{
    // Login completion and the end of the optional startup UI are independent signals.
    internal sealed class LoginObservation
    {
        private enum Phase { Pending, Authenticated, Disconnected }
        private volatile Phase phase;
        private int failed;

        internal bool Failed => Volatile.Read(ref failed) != 0;

        internal static bool IsLogonSuspension(BnetFeature feature, BnetFeatureEvent featureEvent, BattleNetErrors error) =>
            feature == BnetFeature.Auth && featureEvent == BnetFeatureEvent.Auth_Logon &&
            error == BattleNetErrors.ERROR_GAME_ACCOUNT_SUSPENDED;

        // The SDK can enqueue on a worker thread while Network reports the same error on the main thread.
        internal Sample Failure(BattleNetErrors error, long frame)
        {
            if (error == BattleNetErrors.ERROR_OK || Interlocked.Exchange(ref failed, 1) != 0) return null;
            return new Sample { Login = "Failed", ErrorCode = error.ToString(), FrameCount = frame };
        }

        internal void Started() => phase = Phase.Pending;
        internal void Completed() => phase = Phase.Authenticated;
        internal void Disconnected() => phase = Phase.Disconnected;

        internal string Read(bool networkLoggedIn, bool fullFlowComplete)
        {
            // A disconnect invalidates any cached success until another login starts or completes.
            if (phase == Phase.Disconnected) return "Disconnected";
            if (phase == Phase.Authenticated || networkLoggedIn) return "LoggedIn";
            return fullFlowComplete ? "Disconnected" : "LoggingIn";
        }
    }
}
