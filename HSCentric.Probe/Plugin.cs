using System;
using System.Diagnostics;
using BepInEx;
using Blizzard.GameService.SDK.Client.Integration;
using HarmonyLib;
using PegasusUtil;

[assembly: System.Reflection.AssemblyVersion("1.1.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.1.1.0")]

namespace HSCentric.Probe
{
    [BepInPlugin("local.hscentric.probe", "HSCentric.Probe", "1.1.1")]
    [BepInProcess("Hearthstone.exe")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private static volatile Plugin instance;
        private ProbeClient client;
        private Harmony harmony;
        private Network network;
        private LoginManager loginManager;
        private readonly LoginObservation loginState = new LoginObservation();
        private readonly TrackReader track = new TrackReader();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private long nextSample, nextReport, frame;
        private long nextRankRead;
        private const string LobbyGate = "HSCentric.Probe.HoldMatch";
        private long nextEventRead, nextUpcomingRead, heldUntil;
        private EventTrack currentEvent, upcoming;
        private Rankings ranks;
        private string previous, previousLogin, previousState;
        private int previousTrack, previousTotal;
        private bool warned;

        private static string Take(string name)
        {
            string value = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, null);
            return value;
        }

        private void Awake()
        {
            string portText = Take(Wire.PortEnv), account = Take(Wire.IdEnv);
            string session = Take(Wire.SessionEnv), key = Take(Wire.KeyEnv);
            if (string.IsNullOrEmpty(account) || string.IsNullOrEmpty(session) || string.IsNullOrEmpty(key) ||
                !int.TryParse(portText, out int port) || port < 1024 || port > 65535) return;
            using (var process = Process.GetCurrentProcess())
                client = new ProbeClient(port, account, process.Id, session, key);
            instance = this;
            AppDomain.CurrentDomain.SetData(LobbyGate, new Func<bool>(HoldMatch));
            harmony = new Harmony(Info.Metadata.GUID);
            // Observe the original logon result before it can become a generic login
            // failure without ever reaching Network's error listeners.
            try
            {
                harmony.Patch(AccessTools.Method(typeof(BattleNetCSharp), nameof(BattleNetCSharp.EnqueueErrorInfo),
                        new[] { typeof(BnetFeature), typeof(BnetFeatureEvent), typeof(BattleNetErrors), typeof(int) }),
                    prefix: new HarmonyMethod(typeof(Plugin), nameof(ObserveQueuedError)) { priority = Priority.First });
            }
            catch (Exception ex) { Logger.LogWarning("[Probe] Logon error observer unavailable: " + ex.GetType().Name); }
            try
            {
                harmony.Patch(AccessTools.Method(typeof(Network), nameof(Network.GetRewardTrackXpNotification)),
                    postfix: new HarmonyMethod(typeof(Plugin), nameof(ObserveXp)));
            }
            catch (Exception ex) { Logger.LogWarning("[Probe] XP classification unavailable: " + ex.GetType().Name); }
            try
            {
                harmony.Patch(AccessTools.Method(typeof(Network), nameof(Network.OnFatalBnetError)),
                    prefix: new HarmonyMethod(typeof(Plugin), nameof(ObserveError)) { priority = Priority.First });
            }
            catch (Exception ex) { Logger.LogWarning("[Probe] Fatal error observer unavailable: " + ex.GetType().Name); }
            Listen();
        }

        private static void ObserveXp(RewardTrackXpNotification __result)
        {
            try { instance?.track.Observe(__result); }
            catch (Exception) { /* A missing notification is reconciled as unknown XP. */ }
        }

        private static void ObserveError(BnetErrorInfo __0)
        {
            try { instance?.ReportAuthError(__0); } catch (Exception) { }
        }

        private static void ObserveQueuedError(BnetFeature __0, BnetFeatureEvent __1, BattleNetErrors __2)
        {
            if (!LoginObservation.IsLogonSuspension(__0, __1, __2)) return;
            try { instance?.ReportFailure(__2); } catch (Exception) { }
        }

        private bool OnError(BnetErrorInfo info, object userData)
        {
            ObserveError(info);
            return false; // Do not consume the game's error.
        }

        private void ReportAuthError(BnetErrorInfo info)
        {
            if (info == null) return;
            var error = info.GetError();
            if (error == BattleNetErrors.ERROR_GAME_ACCOUNT_SUSPENDED || error == BattleNetErrors.ERROR_BAD_VERSION ||
                info.GetFeatureEvent() == BnetFeatureEvent.Auth_Logon) ReportFailure(error);
        }

        private void ReportFailure(BattleNetErrors error)
        {
            var failure = loginState.Failure(error, frame);
            if (failure != null) client?.Publish("Login", failure);
        }

        private void OnDisconnected(BattleNetErrors error)
        {
            loginState.Disconnected();
            if (error == BattleNetErrors.ERROR_GAME_ACCOUNT_SUSPENDED || error == BattleNetErrors.ERROR_BAD_VERSION)
                ReportFailure(error);
            else if (!loginState.Failed)
                client?.Publish("Error", new Sample { Login = "Disconnected", ErrorCode = error.ToString(), FrameCount = frame });
        }

        private void WatchLogin(LoginManager current)
        {
            if (ReferenceEquals(current, loginManager)) return;
            if (loginManager != null)
            {
                loginManager.OnLoginStarted -= loginState.Started;
                loginManager.OnLoginCompleted -= loginState.Completed;
            }
            loginManager = current;
            loginState.Started();
            if (loginManager != null)
            {
                loginManager.OnLoginStarted += loginState.Started;
                loginManager.OnLoginCompleted += loginState.Completed;
            }
        }

        private void Listen()
        {
            try { WatchLogin(LoginManager.Get()); }
            catch (Exception ex) { Warn(ex); }
            try
            {
                var current = Network.Get();
                if (ReferenceEquals(current, network)) return;
                Unlisten();
                if (current == null) return;
                current.AddBnetErrorListener(OnError);
                network = current;
                current.OnConnectedToBattleNet += ReportFailure;
                current.OnDisconnectedFromBattleNet += OnDisconnected;
            }
            catch (Exception ex) { Warn(ex); }
        }

        private void Unlisten()
        {
            if (network == null) return;
            try
            {
                network.RemoveBnetErrorListener(OnError);
                network.OnConnectedToBattleNet -= ReportFailure;
                network.OnDisconnectedFromBattleNet -= OnDisconnected;
            }
            catch (Exception ex) { Warn(ex); }
            network = null;
        }

        private void Warn(Exception ex)
        {
            if (warned) return;
            warned = true;
            Logger.LogWarning("[Probe] Partial status only: " + ex.GetType().Name);
        }

        // Called on the game thread only after lobby maintenance. Re-read before each new queue.
        private bool HoldMatch()
        {
            heldUntil = 0;
            if (!client.RewardSleep) return false;
            bool full = false;
            try
            {
                var rewards = Hearthstone.Progression.RewardTrackManager.Get();
                if (rewards?.HasReceivedRewardTracksFromServer != true) return false;
                var global = rewards.GetRewardTrack(Assets.Global.RewardTrackType.GLOBAL);
                var model = global?.TrackDataModel;
                if (model == null || model.Expired || !global.IsValid) return false;
                full = Progress.AtCap(global.RewardTrackId, model.Level, track.GlobalCap(global.RewardTrackId, model.LevelHardCap));
                if (!full) return false;
                nextEventRead = nextReport = 0;
                var active = TrackReader.ReadEvent(false);
                if (active?.State == "Active" && active.Level < active.MaxLevel) return false;
                var evt = rewards.GetCurrentEventRewardTrack();
                if (global.IsRewardClaimPending || evt?.IsRewardClaimPending == true) return true;
                heldUntil = clock.ElapsedMilliseconds + 4500;
            }
            catch (Exception ex) { Warn(ex); }
            return full;
        }

        private void Update()
        {
            if (client == null || loginState.Failed) return;
            frame++;
            long now = clock.ElapsedMilliseconds;
            if (now < nextSample) return;
            nextSample = now + 250;
            Listen();
            var sample = new Sample { Login = "Unknown", FrameCount = frame };
            try
            {
                if (network != null && loginManager != null)
                    sample.Login = loginState.Read(Network.IsLoggedIn(), loginManager.IsFullLoginFlowComplete);
                if (sample.Login == "LoggedIn") ReadGame(sample);
            }
            catch (Exception ex) { Warn(ex); }
            if (sample.Login == "LoggedIn")
            {
                try { sample.Progress = track.Read(out var gain); sample.Gain = gain; }
                catch (Exception ex) { Warn(ex); }
                if (now >= nextEventRead || previousState != sample.State)
                {
                    nextEventRead = now + 2500;
                    currentEvent = null;
                    try { currentEvent = TrackReader.ReadEvent(false); }
                    catch (Exception ex) { Warn(ex); }
                }
                if (now >= nextUpcomingRead)
                {
                    nextUpcomingRead = now + (currentEvent == null ? 5000 : 60000);
                    try { upcoming = TrackReader.ReadEvent(true); }
                    catch (Exception ex) { Warn(ex); }
                }
                sample.EventTrack = currentEvent;
                sample.Upcoming = upcoming;
                sample.LobbyHeld = sample.State == "Lobby" && now < heldUntil && client.RewardSleep;
                if (sample.State != "Lobby") heldUntil = 0;
                if (ranks == null || now >= nextRankRead)
                {
                    ranks = ReadRanks();
                    nextRankRead = now + 3000;
                }
                sample.Ranks = ranks;
            }
            else { ranks = null; currentEvent = upcoming = null; nextEventRead = nextUpcomingRead = heldUntil = 0; }
            string state = sample.Login + "/" + sample.Scene + "/" + sample.State + "/" + sample.Mode + "/" + sample.Rating;
            bool loginChanged = previousLogin != sample.Login;
            bool matchEnded = previousState == "InGame" && sample.State == "Results";
            bool xpChanged = sample.Progress != null && (previousTrack != sample.Progress.TrackId || previousTotal != sample.Progress.TotalXp);
            if (loginState.Failed) return;
            if (loginChanged) client.Publish("Login", sample);
            if (matchEnded) client.Publish("MatchEnd", sample);
            if (sample.Gain != null) client.Publish("XpGain", sample);
            if (client.TakeRefreshRequest() || now >= nextReport || previous != state || xpChanged || sample.Gain != null)
            {
                client.Publish("Status", sample);
                nextReport = now + 3000;
                previous = state;
                previousLogin = sample.Login;
                previousState = sample.State;
                if (sample.Progress != null)
                {
                    previousTrack = sample.Progress.TrackId;
                    previousTotal = sample.Progress.TotalXp;
                }
            }
        }

        private Rankings ReadRanks()
        {
            var result = new Rankings();
            try { result.Mercenary = NetCache.Get()?.GetNetObject<NetCache.NetCacheMercenariesPlayerInfo>()?.PvpRating; }
            catch (Exception ex) { Warn(ex); }
            try
            {
                var mgr = RankMgr.Get();
                if (mgr?.HasLocalPlayerMedalInfo != true) return result;
                var medals = mgr.GetLocalPlayerMedalInfo();
                result.Standard = ReadRank(medals, PegasusShared.FormatType.FT_STANDARD);
                result.Wild = ReadRank(medals, PegasusShared.FormatType.FT_WILD);
                result.Twist = ReadRank(medals, PegasusShared.FormatType.FT_TWIST);
                result.Classic = ReadRank(medals, PegasusShared.FormatType.FT_CLASSIC);
            }
            catch (Exception ex) { Warn(ex); }
            return result;
        }

        private static Rank ReadRank(MedalInfoTranslator medals, PegasusShared.FormatType format)
        {
            try
            {
                var medal = medals?.GetCurrentMedal(format);
                if (medal == null || !medal.IsValid()) return null;
                bool legend = medal.IsLegendRank();
                return new Rank { Legend = legend, Name = legend ? "传说 " + medal.legendIndex : medal.GetRankName() };
            }
            catch (Exception) { return null; } // Some formats are not available every season.
        }

        private static void ReadGame(Sample sample)
        {
            var scene = SceneMgr.Get();
            var mgr = GameMgr.Get();
            if (scene == null || mgr == null) return;
            var mode = scene.GetMode();
            sample.Scene = mode.ToString();
            sample.Mode = mgr.GetGameType().ToString();
            if (mgr.IsFindingGame()) sample.State = "Matchmaking";
            else if (mode == SceneMgr.Mode.GAMEPLAY)
            {
                var game = GameState.Get();
                if (game != null && game.IsGameCreatedOrCreating()) sample.State = game.IsGameOver() ? "Results" : "InGame";
            }
            else if (mode == SceneMgr.Mode.HUB || mode == SceneMgr.Mode.BACON) sample.State = "Lobby";
            if (mode == SceneMgr.Mode.BACON || mgr.GetGameType() == PegasusShared.GameType.GT_BATTLEGROUNDS)
                sample.Rating = BaconLobbyMgr.Get()?.GetBattlegroundsActiveGameModeRating();
        }

        private void OnDestroy()
        {
            if (!ReferenceEquals(instance, this)) return;
            instance = null;
            AppDomain.CurrentDomain.SetData(LobbyGate, null);
            try { WatchLogin(null); } catch (Exception ex) { Warn(ex); }
            Unlisten();
            try { harmony?.UnpatchSelf(); }
            finally { client?.Dispose(); }
        }
    }
}
