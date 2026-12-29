using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
#if !PROBE_CLIENT
using Newtonsoft.Json.Serialization;
#endif

namespace HSCentric.Probe
{
    // Compiled into both binaries. Registration is the only frame containing a launch credential.
    internal sealed class Message
    {
        public int Version { get; set; }
        public string Type { get; set; }
        public string SessionId { get; set; }
        public string AccountId { get; set; }
        public int Pid { get; set; }
        public string Credential { get; set; }
        public long Seq { get; set; }
        public Sample Data { get; set; }
        // Negotiate status replies at registration. Legacy probes never wait for a status ACK.
        public bool? RewardSleep { get; set; }

        internal static Message Create(string type, string session, long seq = 0, Sample data = null) =>
            new Message { Version = Wire.Version, Type = type, SessionId = session, Seq = seq, Data = data };
    }

    // Samples are immutable after publishing. Missing fields indicate unavailable data.
    internal sealed class Sample
    {
        public DateTime CapturedUtc { get; set; }
        public long FrameCount { get; set; }
        public string Login { get; set; }
        public string ErrorCode { get; set; }
        public string Scene { get; set; }
        public string State { get; set; }
        public string Mode { get; set; }
        public int? Rating { get; set; }
        public Rankings Ranks { get; set; }
        public Progress Progress { get; set; }
        public EventTrack EventTrack { get; set; }
        public EventTrack Upcoming { get; set; }
        public bool LobbyHeld { get; set; }
        public Gain Gain { get; set; }
    }

    // null means loading/unavailable. Only an explicit None means the server has no event.
    [Serializable]
    internal sealed class EventTrack
    {
        public string State { get; set; }
        public int EventId { get; set; }
        public string NewsId { get; set; }
        public int TrackId { get; set; }
        public string Name { get; set; }
        public DateTime StartUtc { get; set; }
        public DateTime EndUtc { get; set; }
        public int Level { get; set; }
        public int MaxLevel { get; set; }
        public int Xp { get; set; }
        public int XpRequired { get; set; }

        internal bool Contains(DateTime utc) => StartUtc <= utc && utc < EndUtc;
        internal bool ValidWindow() => StartUtc.Kind == DateTimeKind.Utc && EndUtc.Kind == DateTimeKind.Utc &&
            StartUtc < EndUtc && (EndUtc - StartUtc).TotalDays <= 120 && !string.IsNullOrWhiteSpace(Name) && Name.Length <= 120;
        internal bool ValidAt(DateTime utc) => State == "None" ? TrackId == 0 && Level == 0 :
            ValidWindow() && Contains(utc) && (State == "Selecting" ? EventId > 0 && TrackId == 0 :
                State == "Active" && TrackId > 0 && Level > 0 && MaxLevel >= Level && MaxLevel <= 10000 &&
                Xp >= 0 && XpRequired >= 0);
        internal bool Same(EventTrack other) => other != null && State == other.State && TrackId == other.TrackId &&
            EventId == other.EventId && StartUtc == other.StartUtc && EndUtc == other.EndUtc && Name == other.Name &&
            Level == other.Level && MaxLevel == other.MaxLevel && Xp == other.Xp && XpRequired == other.XpRequired;
    }

    [Serializable]
    internal sealed class Rankings
    {
        public int? Mercenary { get; set; }
        public Rank Standard { get; set; }
        public Rank Wild { get; set; }
        public Rank Classic { get; set; }
        public Rank Twist { get; set; }

        internal bool Valid() => !(Mercenary < 0 || Standard?.Name?.Length > 64 || Wild?.Name?.Length > 64 ||
            Classic?.Name?.Length > 64 || Twist?.Name?.Length > 64);
    }

    [Serializable]
    internal sealed class Rank
    {
        public string Name { get; set; }
        public bool Legend { get; set; }
    }

    internal sealed class Progress
    {
        internal static bool ValidLevel(int trackId, int level, int cap) =>
            trackId > 0 && level > 0 && level <= cap && cap <= 10000;

        internal static bool AtCap(int trackId, int level, int cap) =>
            level == cap && ValidLevel(trackId, level, cap);

        public int TrackId { get; set; }
        public int Level { get; set; }
        public int MaxLevel { get; set; }
        public int Xp { get; set; }
        public int XpRequired { get; set; }
        public int TotalXp { get; set; }
        public long LastGainSeq { get; set; }
        public Sources SessionXp { get; set; }
    }

    internal sealed class Gain
    {
        public string Source { get; set; }
        public int Amount { get; set; }
        public int EndTotal { get; set; }
    }

    [Serializable]
    internal sealed class Sources
    {
        public int Battle { get; set; }
        public int Quest { get; set; }
        public int Achievement { get; set; }
        public int Other { get; set; }
        internal long Sum => (long)Battle + Quest + Achievement + Other;
        internal Sources Copy() => (Sources)MemberwiseClone();
        internal bool Covers(Sources previous) => Battle >= previous.Battle && Quest >= previous.Quest &&
            Achievement >= previous.Achievement && Other >= previous.Other;
    }

    internal static class Wire
    {
        internal const int Version = 1;
        internal const int DefaultPort = 17322;
        internal const int MaxBytes = 65536;
        internal const string Suspended = "ERROR_GAME_ACCOUNT_SUSPENDED";
        internal const string BadVersion = "ERROR_BAD_VERSION";
        internal const string PortEnv = "HSCENTRIC_PROBE_PORT";
        internal const string IdEnv = "HSCENTRIC_PROBE_ACCOUNT";
        internal const string SessionEnv = "HSCENTRIC_PROBE_SESSION";
        internal const string KeyEnv = "HSCENTRIC_PROBE_KEY";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings {
            NullValueHandling = NullValueHandling.Ignore,
#if !PROBE_CLIENT
            // Unity strips these APIs from the game's Json.NET. The controller accepts
            // both CLR and camel-case field names and keeps the full input checks.
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            MaxDepth = 10, TypeNameHandling = TypeNameHandling.None, CheckAdditionalContent = true
#endif
        };

        internal static void Write(Stream stream, Message message)
        {
            var data = Utf8.GetBytes(JsonConvert.SerializeObject(message, Settings));
            int n = data.Length;
            if (n > MaxBytes) throw new InvalidDataException("Frame exceeds 64 KiB.");
            var header = new byte[] { 0, (byte)(n >> 16), (byte)(n >> 8), (byte)n };
            stream.Write(header, 0, header.Length);
            stream.Write(data, 0, n);
        }

        internal static Message Read(Stream stream)
        {
            byte[] h = ReadBlock(stream, 4);
            int n = (h[0] << 24) | (h[1] << 16) | (h[2] << 8) | h[3];
            if (n <= 0 || n > MaxBytes) throw new InvalidDataException("Invalid frame size.");
            string text = Utf8.GetString(ReadBlock(stream, n));
            var result = JsonConvert.DeserializeObject<Message>(text, Settings);
            if (result == null || result.Version != Version || string.IsNullOrEmpty(result.SessionId) ||
                result.SessionId.Length > 64) throw new InvalidDataException("Invalid HSCentric.Probe protocol.");
            return result;
        }

        private static byte[] ReadBlock(Stream stream, int count)
        {
            var buffer = new byte[count];
            for (int offset = 0; offset < count;)
            {
                int n = stream.Read(buffer, offset, count - offset);
                if (n == 0) throw new EndOfStreamException();
                offset += n;
            }
            return buffer;
        }
    }
}
