using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BBMusicPlayer
{
    public sealed class MusicPipeState
    {
        public string type { get; set; }
        public int pid { get; set; }
        public string exe { get; set; }
        public bool visible { get; set; }
        public bool playing { get; set; }
        public bool paused { get; set; }
        public string title { get; set; }
        public string artist { get; set; }
        public long posMs { get; set; }
        public long durMs { get; set; }
        public float volume { get; set; }
        public int volumeStepPercent { get; set; }
        public bool muted { get; set; }
        public bool delayActive { get; set; }
        public double delayRemainingSec { get; set; }
        public bool delayEnabled { get; set; }
        public bool embedInTaskbar { get; set; }

        public MusicPipeState()
        {
            type = "state";
            exe = "";
            title = "";
            artist = "";
            embedInTaskbar = true;
        }
    }

    /// <summary>
    /// Lightweight multi-client named pipe server letting BB Taskbar embed controls,
    /// display live track/delay state, and route single-instance "show" commands.
    /// </summary>
    public sealed class PipeControlServer : IDisposable
    {
        public const string PipeName = "BBMusicPlayer_Control_v1";
        public static bool DisableInTests;

        private sealed class ClientEntry
        {
            public readonly NamedPipeServerStream Pipe;
            public readonly object WriteLock = new object();
            public readonly Queue<byte[]> WriteQueue = new Queue<byte[]>();
            public bool Writing;
            public bool Closed;
            public volatile bool IsEmbedded;

            public ClientEntry(NamedPipeServerStream pipe)
            {
                Pipe = pipe;
            }
        }

        private readonly string _pipeName;
        private readonly object _clientsLock = new object();
        private readonly List<ClientEntry> _clients = new List<ClientEntry>();
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private readonly Action<string, double> _onCommand;
        private readonly Action<bool> _onEmbeddedChanged;
        private readonly Func<MusicPipeState> _stateFactory;
        private volatile bool _disposed;
        private volatile bool _lastEmbedded;
        private string _lastBroadcastJson = "";
        private DateTime _lastBroadcastUtc = DateTime.MinValue;
        private NamedPipeServerStream _pendingAcceptPipe;
        private readonly object _acceptLock = new object();

        public bool HasEmbeddedClient
        {
            get { return _lastEmbedded; }
        }

        public PipeControlServer(
            Func<MusicPipeState> stateFactory,
            Action<string, double> onCommand,
            Action<bool> onEmbeddedChanged)
            : this(PipeName, stateFactory, onCommand, onEmbeddedChanged, false)
        {
        }

        public PipeControlServer(
            string pipeName,
            Func<MusicPipeState> stateFactory,
            Action<string, double> onCommand,
            Action<bool> onEmbeddedChanged,
            bool ignoreDisableInTests)
        {
            _pipeName = string.IsNullOrEmpty(pipeName) ? PipeName : pipeName;
            _stateFactory = stateFactory;
            _onCommand = onCommand;
            _onEmbeddedChanged = onEmbeddedChanged;

            if (DisableInTests && !ignoreDisableInTests) return;

            var t = new Thread(AcceptLoop) { IsBackground = true, Name = "BBMusicPipeAccept" };
            t.Start();
        }

        public static bool SendCommandToRunningInstance(string cmd)
        {
            return SendCommandToPipe(PipeName, cmd);
        }

        public static bool SendCommandToPipe(string pipeName, string cmd)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous))
                {
                    client.Connect(250);
                    string line = "{\"cmd\":\"" + cmd + "\"}\n";
                    byte[] bytes = Encoding.UTF8.GetBytes(line);
                    if (!client.WriteAsync(bytes, 0, bytes.Length).Wait(500)) return false;
                    client.Flush();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private void AcceptLoop()
        {
            while (!_disposed)
            {
                NamedPipeServerStream server = null;
                try
                {
                    server = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);
                    lock (_acceptLock)
                    {
                        if (_disposed) { server.Dispose(); return; }
                        _pendingAcceptPipe = server;
                    }
                    server.WaitForConnection();
                    lock (_acceptLock) { _pendingAcceptPipe = null; }
                    if (_disposed) { server.Dispose(); return; }

                    var entry = new ClientEntry(server);
                    lock (_clientsLock) { _clients.Add(entry); }

                    StartClientAsync(entry);
                }
                catch
                {
                    lock (_acceptLock) { _pendingAcceptPipe = null; }
                    if (server != null) { try { server.Dispose(); } catch { } }
                    if (_disposed) return;
                    Thread.Sleep(200);
                }
            }
        }

        private void StartClientAsync(ClientEntry entry)
        {
            // Enqueue immediate snapshot asynchronously so reads start without blocking on writes.
            if (_stateFactory != null)
            {
                MusicPipeState snap = _stateFactory();
                if (snap != null) SendToEntry(entry, _json.Serialize(snap));
            }
            Task.Run(() => ClientReadLoopAsync(entry));
        }

        private async Task ClientReadLoopAsync(ClientEntry entry)
        {
            var buf = new byte[4096];
            var lineBuf = new MemoryStream();
            try
            {
                while (!_disposed && entry.Pipe.IsConnected)
                {
                    int n = await entry.Pipe.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                    if (n <= 0) break;

                    int start = 0;
                    for (int i = 0; i < n; i++)
                    {
                        if (buf[i] == (byte)'\n')
                        {
                            int len = i - start;
                            if (len > 0) lineBuf.Write(buf, start, len);
                            string line = Encoding.UTF8.GetString(lineBuf.ToArray()).Trim();
                            lineBuf.SetLength(0);
                            start = i + 1;
                            if (line.Length > 0) HandleLine(entry, line);
                        }
                    }
                    if (start < n)
                    {
                        lineBuf.Write(buf, start, n - start);
                        if (lineBuf.Length > 65536) lineBuf.SetLength(0);
                    }
                }
            }
            catch { }
            finally
            {
                lineBuf.Dispose();
                RemoveClient(entry);
            }
        }

        private void HandleLine(ClientEntry entry, string line)
        {
            string cmd = null;
            double value = 0.0;
            bool? embedded = null;

            try
            {
                var dict = _json.Deserialize<Dictionary<string, object>>(line);
                if (dict != null)
                {
                    object o;
                    if (dict.TryGetValue("cmd", out o) && o != null) cmd = o.ToString();
                    if (dict.TryGetValue("value", out o) && o != null) value = Convert.ToDouble(o);
                    if (dict.TryGetValue("embedded", out o) && o != null) embedded = Convert.ToBoolean(o);
                }
            }
            catch
            {
                return;
            }

            if (string.IsNullOrEmpty(cmd)) return;

            if (string.Equals(cmd, "hello", StringComparison.OrdinalIgnoreCase))
            {
                if (embedded.HasValue)
                {
                    entry.IsEmbedded = embedded.Value;
                    UpdateEmbeddedStatus();
                }
                if (_stateFactory != null)
                {
                    MusicPipeState snap = _stateFactory();
                    if (snap != null) SendToEntry(entry, _json.Serialize(snap));
                }
                return;
            }

            if (string.Equals(cmd, "bye", StringComparison.OrdinalIgnoreCase))
            {
                try { entry.Pipe.Close(); } catch { }
                return;
            }

            if (string.Equals(cmd, "get_state", StringComparison.OrdinalIgnoreCase))
            {
                if (_stateFactory != null)
                {
                    MusicPipeState snap = _stateFactory();
                    if (snap != null) SendToEntry(entry, _json.Serialize(snap));
                }
                return;
            }

            if (_onCommand != null) _onCommand(cmd, value);
        }

        private void RemoveClient(ClientEntry entry)
        {
            lock (_clientsLock) { _clients.Remove(entry); }
            CloseEntry(entry);
            UpdateEmbeddedStatus();
        }

        private static void CloseEntry(ClientEntry entry)
        {
            lock (entry.WriteLock)
            {
                if (entry.Closed) return;
                entry.Closed = true;
                entry.WriteQueue.Clear();
            }
            try { entry.Pipe.Dispose(); } catch { }
        }

        private void UpdateEmbeddedStatus()
        {
            bool any = false;
            lock (_clientsLock)
            {
                for (int i = 0; i < _clients.Count; i++)
                {
                    if (_clients[i].IsEmbedded) { any = true; break; }
                }
            }
            if (any != _lastEmbedded)
            {
                _lastEmbedded = any;
                if (_onEmbeddedChanged != null) _onEmbeddedChanged(any);
            }
        }

        public void BroadcastState(MusicPipeState state, bool force)
        {
            if (_disposed || state == null) return;
            List<ClientEntry> snap;
            lock (_clientsLock)
            {
                if (_clients.Count == 0) return;
                snap = new List<ClientEntry>(_clients);
            }

            string payload;
            try { payload = _json.Serialize(state); }
            catch { return; }

            DateTime now = DateTime.UtcNow;
            if (!force && payload == _lastBroadcastJson && (now - _lastBroadcastUtc).TotalMilliseconds < 1000)
                return;
            if (!force && (now - _lastBroadcastUtc).TotalMilliseconds < 80 && payload == _lastBroadcastJson)
                return;

            _lastBroadcastJson = payload;
            _lastBroadcastUtc = now;

            for (int i = 0; i < snap.Count; i++)
                SendToEntry(snap[i], payload);
        }

        private void SendToEntry(ClientEntry entry, string jsonLine)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(jsonLine + "\n");
            bool startPump = false;
            lock (entry.WriteLock)
            {
                if (entry.Closed || _disposed) return;
                if (entry.WriteQueue.Count > 64) entry.WriteQueue.Dequeue();
                entry.WriteQueue.Enqueue(bytes);
                if (!entry.Writing)
                {
                    entry.Writing = true;
                    startPump = true;
                }
            }
            if (startPump) Task.Run(() => PumpWritesAsync(entry));
        }

        private async Task PumpWritesAsync(ClientEntry entry)
        {
            try
            {
                while (true)
                {
                    byte[] next;
                    lock (entry.WriteLock)
                    {
                        if (entry.Closed || _disposed || entry.WriteQueue.Count == 0)
                        {
                            entry.Writing = false;
                            return;
                        }
                        next = entry.WriteQueue.Dequeue();
                    }
                    if (!entry.Pipe.IsConnected)
                    {
                        CloseEntry(entry);
                        return;
                    }
                    await entry.Pipe.WriteAsync(next, 0, next.Length).ConfigureAwait(false);
                }
            }
            catch
            {
                CloseEntry(entry);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_acceptLock)
            {
                if (_pendingAcceptPipe != null)
                {
                    try { _pendingAcceptPipe.Dispose(); } catch { }
                    _pendingAcceptPipe = null;
                }
            }
            List<ClientEntry> snap;
            lock (_clientsLock)
            {
                snap = new List<ClientEntry>(_clients);
                _clients.Clear();
            }
            for (int i = 0; i < snap.Count; i++)
                CloseEntry(snap[i]);
        }
    }
}
