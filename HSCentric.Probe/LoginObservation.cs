namespace HSCentric.Probe
{
    // Login completion and the end of the optional startup UI are independent signals.
    internal sealed class LoginObservation
    {
        private enum Phase { Pending, Authenticated, Disconnected }
        private volatile Phase phase;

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
