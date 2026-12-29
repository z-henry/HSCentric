using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace HSCentric.Probe
{
    // Unity only publishes snapshots. All socket I/O, retries and ACK waits run on this worker.
    internal sealed class ProbeClient : IDisposable
    {
        private readonly int port;
        private readonly Message registration;
        private readonly object sync = new object();
        private readonly LinkedList<Message> pending = new LinkedList<Message>();
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private readonly Thread worker;
        private volatile bool stopping;
        private TcpClient current;
        private long sequence;
        private int refresh;
        private volatile bool rewardSleep;
        private bool statusReplies;
        internal bool RewardSleep => rewardSleep;

        internal bool TakeRefreshRequest() => Interlocked.Exchange(ref refresh, 0) != 0;

        internal ProbeClient(int port, string account, int pid, string session, string key)
        {
            this.port = port;
            registration = Message.Create("Register", session);
            registration.AccountId = account;
            registration.Pid = pid;
            registration.Credential = key;
            worker = new Thread(Run) { Name = "HSCentric.Probe transport", IsBackground = true };
            worker.Start();
        }

        internal void Publish(string type, Sample data)
        {
            lock (sync)
            {
                if (stopping) return;
                if (data.CapturedUtc == default(DateTime)) data.CapturedUtc = DateTime.UtcNow;
                // Leave reliable events in order. A newer status supersedes a queued heartbeat.
                if (pending.Last?.Value.Type == "Status" && type == "Status") pending.RemoveLast();
                if (pending.Count >= 512)
                {
                    // Cumulative counters repair missing gain notifications. Never evict a login for a heartbeat.
                    var node = pending.First;
                    while (node != null && node.Value.Type != "Status" && node.Value.Type != "XpGain") node = node.Next;
                    if (node != null) pending.Remove(node);
                    else if (type == "Login" && data.ErrorCode == Wire.Suspended) pending.RemoveFirst();
                    else return;
                }
                pending.AddLast(Message.Create(type, registration.SessionId, ++sequence, data));
                wake.Set();
            }
        }

        private void Exchange(NetworkStream stream, Message message)
        {
            if (message.Type == "Status" && statusReplies) message.RewardSleep = rewardSleep;
            Wire.Write(stream, message);
            if (message.Type == "Status" && !statusReplies) return;
            Message ack = Wire.Read(stream);
            if (ack.Type != "Ack" || ack.SessionId != message.SessionId || ack.Seq != message.Seq)
                throw new InvalidDataException("Invalid acknowledgement.");
            if (message.Type == "Register") statusReplies = ack.RewardSleep.HasValue;
            rewardSleep = ack.RewardSleep == true;
        }

        private void Run()
        {
            int delay = 1;
            while (!stopping)
            {
                try
                {
                    using (var socket = new TcpClient(AddressFamily.InterNetwork) {
                        NoDelay = true, SendTimeout = 5000, ReceiveTimeout = 15000 })
                    {
                        lock (sync) { if (stopping) return; current = socket; }
                        socket.Connect(IPAddress.Loopback, port);
                        using (var stream = socket.GetStream())
                        {
                            Exchange(stream, registration);
                            Interlocked.Exchange(ref refresh, 1);
                            delay = 1;
                            while (!stopping)
                            {
                                Message message;
                                lock (sync) message = pending.First?.Value;
                                if (message == null) { wake.WaitOne(3000); continue; }
                                Exchange(stream, message);
                                lock (sync)
                                {
                                    if (pending.First?.Value == message) pending.RemoveFirst();
                                    Monitor.PulseAll(sync);
                                }
                            }
                        }
                    }
                }
                catch (Exception e) when (e is IOException || e is InvalidDataException || e is SocketException || e is ObjectDisposedException ||
                    e is InvalidOperationException || e is Newtonsoft.Json.JsonException || e is ArgumentException ||
                    e is TypeInitializationException || e is TypeLoadException || e is MissingMemberException) { }
                finally { lock (sync) current = null; }
                if (stop.WaitOne(delay * 1000)) return;
                delay = delay == 1 ? 2 : delay == 2 ? 5 : 10;
            }
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (stopping) return;
                if (current != null && pending.Count != 0) Monitor.Wait(sync, 250);
                stopping = true;
                stop.Set();
                wake.Set();
                current?.Close();
            }
            if (worker.Join(500)) { wake.Dispose(); stop.Dispose(); }
        }
    }
}
