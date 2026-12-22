using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using Factions.Core;
using NLog;

namespace Factions
{
    /// <summary>
    /// Posts to the two Discord webhooks named in <see cref="DiscordWebhookConfig.FileName"/> in the
    /// data directory. The game thread only enqueues; one background thread reads the file, posts and
    /// waits, so a slow or unreachable Discord costs a frame nothing.
    ///
    /// <para>The file is re-read when its write time or length changes, so an upload takes effect
    /// without a restart. A queued message whose channel is unset when it is sent is dropped.</para>
    /// </summary>
    internal sealed class DiscordNotifier : IDisposable
    {
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();

        private const int MaxQueued = 50;
        private const int TimeoutMs = 10000;
        private const string Username = "Factions";
        private static readonly TimeSpan MaxRetryWait = TimeSpan.FromSeconds(30);

        private struct Pending
        {
            public DiscordChannel Channel;
            public string Text;
            public bool IsTest;
            public bool Unlabelled;
        }

        private sealed class ChannelState
        {
            public long Sent, Failed;
            public string LastResult;
            public DateTime LastAtUtc;
            public DateTime NextWarnUtc;
        }

        private readonly Func<string> _dataDir;
        private readonly Func<int> _serverId;
        private readonly object _gate = new object();
        private readonly Queue<Pending> _queue = new Queue<Pending>();
        private readonly ChannelState _admin = new ChannelState();
        private readonly ChannelState _public = new ChannelState();
        private long _dropped;
        private Thread _thread;
        private bool _stopping;

        // The config, cached against the file's write time and length. Under _configGate.
        private readonly object _configGate = new object();
        private DiscordWebhookConfig _config;
        private string _configPath;
        private DateTime _configWriteUtc;
        private long _configLength = -1;
        private string _configProblem;

        /// <param name="dataDir">The data directory, read per use: it is redirected at session load.</param>
        /// <param name="serverId">This server's Nexus id; 0 standalone.</param>
        public DiscordNotifier(Func<string> dataDir, Func<int> serverId)
        {
            _dataDir = dataDir;
            _serverId = serverId;
            // Discord refuses anything below TLS 1.2.
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
        }

        private string PathNow()
        {
            string dir = _dataDir != null ? _dataDir() : null;
            return string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, DiscordWebhookConfig.FileName);
        }

        /// <summary>Writes the placeholder when the file is absent. Only a server that may write the
        /// data directory calls this; an agent reads it.</summary>
        public void EnsurePlaceholder()
        {
            string path = PathNow();
            if (path == null) return;
            try
            {
                if (File.Exists(path)) return;
                File.WriteAllText(path, DiscordWebhookConfig.PlaceholderJson());
                Log.Info("Discord: wrote placeholder " + path + "; both channels off until a webhook URL is set.");
            }
            catch (Exception ex)
            {
                Log.Warn("Discord: could not write placeholder " + path + " (" + ex.Message + ").");
            }
        }

        /// <summary>The current config, or null with <paramref name="problem"/> saying why.</summary>
        private DiscordWebhookConfig Config(out string path, out string problem)
        {
            lock (_configGate)
            {
                path = PathNow();
                if (path == null) { problem = "no data directory yet"; return null; }
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists)
                    {
                        _config = null; _configPath = path; _configLength = -1;
                        problem = "file missing";
                        _configProblem = problem;
                        return null;
                    }
                    if (_config != null || _configProblem != null)
                    {
                        if (path == _configPath && info.LastWriteTimeUtc == _configWriteUtc && info.Length == _configLength)
                        {
                            problem = _configProblem;
                            return _config;
                        }
                    }
                    _configPath = path;
                    _configWriteUtc = info.LastWriteTimeUtc;
                    _configLength = info.Length;
                    try
                    {
                        _config = DiscordWebhookConfig.Parse(File.ReadAllText(path));
                        _configProblem = null;
                    }
                    catch (Exception ex)
                    {
                        _config = null;
                        _configProblem = "unreadable: " + ex.Message;
                        Log.Warn("Discord: " + path + " is unreadable (" + ex.Message + "); both channels off.");
                    }
                    problem = _configProblem;
                    return _config;
                }
                catch (Exception ex)
                {
                    problem = "unreadable: " + ex.Message;
                    return null;
                }
            }
        }

        /// <summary>Queues a message. Returns immediately; safe on the game thread.</summary>
        /// <param name="labelled">False leaves out the server's name, for a message about the whole cluster.</param>
        public void Post(DiscordChannel channel, string text, bool labelled = true)
        {
            Enqueue(new Pending { Channel = channel, Text = text, Unlabelled = !labelled });
        }

        private void Enqueue(Pending p)
        {
            if (string.IsNullOrEmpty(p.Text)) return;
            lock (_gate)
            {
                if (_stopping) return;
                while (_queue.Count >= MaxQueued) { _queue.Dequeue(); _dropped++; }
                _queue.Enqueue(p);
                if (_thread == null)
                {
                    _thread = new Thread(SendLoop) { IsBackground = true, Name = "Factions-DiscordNotifier" };
                    _thread.Start();
                }
                Monitor.Pulse(_gate);
            }
        }

        /// <summary><c>factions discord [status|test admin|test public]</c>.</summary>
        public string Handle(string[] t, string requestedBy)
        {
            string sub = t.Length > 2 ? t[2].ToLowerInvariant() : "status";
            if (sub == "status") return Status();
            if (sub == "test")
            {
                string which = t.Length > 3 ? t[3].ToLowerInvariant() : "";
                DiscordChannel channel;
                if (which == "admin") channel = DiscordChannel.Admin;
                else if (which == "public") channel = DiscordChannel.Public;
                else return "Usage: factions discord test admin|public";

                string path, problem;
                DiscordWebhookConfig c = Config(out path, out problem);
                if (c == null) return "discord: " + Name(channel) + " not sent -- " + path + ": " + problem + ".";
                string url = c.UrlFor(channel);
                if (url == null) return "discord: " + Name(channel) + " webhook is not set in " + path + ".";
                if (!DiscordWebhookConfig.IsWebhookUrl(url))
                    return "discord: " + Name(channel) + " webhook in " + path + " is not a Discord webhook URL; not sent.";
                Enqueue(new Pending
                {
                    Channel = channel, IsTest = true,
                    Text = "Test message from Factions on the " + Name(channel) + " channel"
                           + (string.IsNullOrEmpty(requestedBy) ? "" : ", requested by " + DiscordMessage.Escape(requestedBy)) + ".",
                });
                return "discord: test queued for " + Name(channel) + " (webhook " + DiscordWebhookConfig.Fingerprint(url)
                       + "); 'factions discord' shows the result.";
            }
            return "Usage: factions discord [status|test admin|test public]";
        }

        public string Status()
        {
            string path, problem;
            DiscordWebhookConfig c = Config(out path, out problem);
            var sb = new StringBuilder("discord: file=").Append(path ?? "?");
            if (c == null) sb.Append(" (").Append(problem).Append(")");
            else sb.Append(" label=").Append(c.LabelFor(ServerId()));
            lock (_gate)
            {
                Describe(sb, DiscordChannel.Admin, c, _admin);
                Describe(sb, DiscordChannel.Public, c, _public);
                sb.Append(" | queued=").Append(_queue.Count).Append(" dropped=").Append(_dropped);
            }
            return sb.ToString();
        }

        private static void Describe(StringBuilder sb, DiscordChannel channel, DiscordWebhookConfig c, ChannelState s)
        {
            sb.Append(" | ").Append(Name(channel)).Append(": ");
            string url = c != null ? c.UrlFor(channel) : null;
            if (url == null) sb.Append("unset");
            else if (!DiscordWebhookConfig.IsWebhookUrl(url)) sb.Append("invalid URL");
            else sb.Append("set ").Append(DiscordWebhookConfig.Fingerprint(url));
            sb.Append(" sent=").Append(s.Sent).Append(" failed=").Append(s.Failed);
            if (s.LastResult != null)
                sb.Append(" last=").Append(s.LastResult).Append(" at ")
                  .Append(s.LastAtUtc.ToString("HH:mm:ss", CultureInfo.InvariantCulture)).Append("Z");
        }

        private static string Name(DiscordChannel c) { return c == DiscordChannel.Admin ? "admin" : "public"; }

        private int ServerId()
        {
            try { return _serverId != null ? _serverId() : 0; } catch { return 0; }
        }

        private ChannelState StateOf(DiscordChannel c) { return c == DiscordChannel.Admin ? _admin : _public; }

        private void SendLoop()
        {
            while (true)
            {
                Pending p;
                lock (_gate)
                {
                    while (_queue.Count == 0 && !_stopping) Monitor.Wait(_gate);
                    if (_stopping) return;
                    p = _queue.Dequeue();
                }
                try { Send(p); }
                catch (Exception ex) { Record(p, false, ex.Message); }
            }
        }

        private void Send(Pending p)
        {
            string path, problem;
            DiscordWebhookConfig c = Config(out path, out problem);
            string url = c != null ? c.UrlFor(p.Channel) : null;
            if (url == null || !DiscordWebhookConfig.IsWebhookUrl(url)) return;

            string label = p.Unlabelled ? "" : "**[" + DiscordMessage.Escape(c.LabelFor(ServerId())) + "]** ";
            string body = DiscordMessage.Payload(label + p.Text, Username);
            string error;
            double? retryAfter;
            if (TryPost(url, body, out error, out retryAfter)) { Record(p, true, "ok"); return; }
            if (retryAfter.HasValue)
            {
                TimeSpan wait = TimeSpan.FromSeconds(Math.Min(retryAfter.Value, MaxRetryWait.TotalSeconds));
                lock (_gate) { if (!_stopping) Monitor.Wait(_gate, wait); if (_stopping) return; }
                if (TryPost(url, body, out error, out retryAfter)) { Record(p, true, "ok"); return; }
            }
            Record(p, false, error);
        }

        private void Record(Pending p, bool ok, string result)
        {
            bool warn = false;
            ChannelState s = StateOf(p.Channel);
            lock (_gate)
            {
                if (ok) s.Sent++; else s.Failed++;
                s.LastResult = ok ? "ok" : result;
                s.LastAtUtc = DateTime.UtcNow;
                if (!ok && DateTime.UtcNow >= s.NextWarnUtc)
                {
                    s.NextWarnUtc = DateTime.UtcNow.AddMinutes(10);
                    warn = true;
                }
            }
            if (p.IsTest) Log.Info("Discord: test to " + Name(p.Channel) + " " + (ok ? "delivered." : "failed: " + result + "."));
            else if (warn) Log.Warn("Discord: post to " + Name(p.Channel) + " failed: " + result + " (" + s.Failed + " failed so far).");
        }

        private static bool TryPost(string url, string json, out string error, out double? retryAfter)
        {
            error = null;
            retryAfter = null;
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.ContentType = "application/json";
            request.Timeout = TimeoutMs;
            request.ReadWriteTimeout = TimeoutMs;
            request.UserAgent = "Factions (Torch plugin)";
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            request.ContentLength = bytes.Length;
            try
            {
                using (Stream s = request.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    int code = (int)response.StatusCode;
                    if (code >= 200 && code < 300) return true;
                    error = "HTTP " + code;
                    return false;
                }
            }
            catch (WebException ex)
            {
                var response = ex.Response as HttpWebResponse;
                if (response == null) { error = ex.Status + ": " + ex.Message; return false; }
                string body = "";
                try
                {
                    using (Stream s = response.GetResponseStream())
                        if (s != null) using (var reader = new StreamReader(s)) body = reader.ReadToEnd();
                }
                catch { }
                finally { response.Close(); }
                int code = (int)response.StatusCode;
                if (code == 429) retryAfter = DiscordMessage.RetryAfterSeconds(body) ?? 5.0;
                if (body.Length > 200) body = body.Substring(0, 200) + "...";
                error = "HTTP " + code + (body.Length > 0 ? " " + body.Trim() : "");
                return false;
            }
        }

        public void Dispose()
        {
            Thread thread;
            lock (_gate)
            {
                _stopping = true;
                thread = _thread;
                _thread = null;
                Monitor.PulseAll(_gate);
            }
            if (thread != null) thread.Join(TimeSpan.FromSeconds(2));
        }
    }
}
