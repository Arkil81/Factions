using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace Factions.Core
{
    /// <summary>
    /// File work the game thread hands to one background thread: whole-file atomic replaces, appends,
    /// and consume-on-read takes of a dropped-in file. Every call the game thread makes here is a
    /// lock and a list operation; the disk is touched only by the worker.
    ///
    /// <para>A replace is latest-wins per path: a second replace of a path whose first has not been
    /// written yet supersedes it, so a disk that stalls for a minute costs one write per file when it
    /// comes back, not a backlog. Appends are written in the order they were made. A take reads and
    /// deletes the file and holds its text for <see cref="TryTake"/>; a file the reader cannot open
    /// (its writer still holds it) is left in place for the next request.</para>
    ///
    /// <para>Provenance: FAC-716. On 2026-12-21 every production shard froze 10-21 s at the top of
    /// each hour while the host's disk blocked file I/O; the game thread was inside a
    /// <c>File.Exists</c> on the bridge inbox or the <c>players.json</c> write when it did.</para>
    /// </summary>
    public sealed class OffThreadFileIo : IDisposable
    {
        /// <summary>Appends held for the writer before new ones are dropped and counted.</summary>
        public const int MaxQueuedAppends = 10000;

        private readonly object _gate = new object();
        private readonly Action<Exception, string> _warn;
        private readonly Thread _thread;

        private readonly List<string> _replaceOrder = new List<string>();
        private readonly Dictionary<string, Replace> _replaces = new Dictionary<string, Replace>(StringComparer.Ordinal);
        private List<KeyValuePair<string, string>> _appends = new List<KeyValuePair<string, string>>();
        private readonly List<string> _takeRequests = new List<string>();
        private readonly Dictionary<string, Queue<string>> _taken = new Dictionary<string, Queue<string>>(StringComparer.Ordinal);
        private int _droppedAppends;
        private bool _busy;
        private bool _stopping;
        private volatile bool _hasTaken;

        /// <summary>Runs on the worker before each batch touches the disk. A test seam: it holds the
        /// worker the way a stalled disk would.</summary>
        public Action BeforeBatch { get; set; }

        /// <summary>Swaps the temp file (first argument) over the existing target (second). A test seam:
        /// it refuses the swap the way a folder's permissions would.</summary>
        public Action<string, string> SwapFile { get; set; } = (temp, path) => File.Replace(temp, path, null);

        private sealed class Replace
        {
            public string Content;
            public Action<bool> Done;
        }

        /// <param name="warn">Receives a failed operation; called on the worker thread.</param>
        public OffThreadFileIo(Action<Exception, string> warn, string threadName)
        {
            _warn = warn ?? delegate { };
            _thread = new Thread(Run) { IsBackground = true, Name = threadName ?? "Factions file I/O" };
            _thread.Start();
        }

        /// <summary>True while a take has text waiting for <see cref="TryTake"/>. Read without the lock,
        /// so a caller can check it every frame.</summary>
        public bool HasTaken { get { return _hasTaken; } }

        /// <summary>Writes <paramref name="content"/> to <paramref name="path"/> through a temp file in the
        /// same directory, so a reader sees the previous whole file or the new one. Where access rights
        /// refuse the swap, the old file is deleted and the temp file moved into its place, and for that
        /// moment a reader finds no file. <paramref name="done"/> gets the outcome on the worker thread; a
        /// superseded replace never calls it.</summary>
        public void ReplaceAtomically(string path, string content, Action<bool> done = null)
        {
            if (path == null) return;
            lock (_gate)
            {
                if (_stopping) return;
                Replace pending;
                if (_replaces.TryGetValue(path, out pending))
                {
                    pending.Content = content ?? "";
                    pending.Done = done;
                }
                else
                {
                    _replaces[path] = new Replace { Content = content ?? "", Done = done };
                    _replaceOrder.Add(path);
                }
                Monitor.PulseAll(_gate);
            }
        }

        /// <summary>Appends <paramref name="text"/> to <paramref name="path"/>, after every earlier append.</summary>
        public void Append(string path, string text)
        {
            if (path == null || string.IsNullOrEmpty(text)) return;
            lock (_gate)
            {
                if (_stopping) return;
                if (_appends.Count >= MaxQueuedAppends) { _droppedAppends++; return; }
                _appends.Add(new KeyValuePair<string, string>(path, text));
                Monitor.PulseAll(_gate);
            }
        }

        /// <summary>Asks the worker to read and delete <paramref name="path"/> if it exists. Repeating the
        /// request before the worker gets to it costs nothing.</summary>
        public void RequestTake(string path)
        {
            if (path == null) return;
            lock (_gate)
            {
                if (_stopping || _takeRequests.Contains(path)) return;
                _takeRequests.Add(path);
                Monitor.PulseAll(_gate);
            }
        }

        /// <summary>The oldest text a take of <paramref name="path"/> read and has not handed out yet.</summary>
        public bool TryTake(string path, out string content)
        {
            content = null;
            if (path == null || !_hasTaken) return false;
            lock (_gate)
            {
                Queue<string> queue;
                if (!_taken.TryGetValue(path, out queue) || queue.Count == 0) return false;
                content = queue.Dequeue();
                if (queue.Count == 0) _taken.Remove(path);
                _hasTaken = _taken.Count > 0;
                return true;
            }
        }

        /// <summary>Waits up to <paramref name="timeoutMs"/> for everything queued so far to be done.
        /// False when the time ran out first. For shutdown, never for a frame.</summary>
        public bool Flush(int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            lock (_gate)
            {
                while (_busy || HasWorkLocked())
                {
                    int left = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                    if (left <= 0 || !_thread.IsAlive) return false;
                    Monitor.Wait(_gate, left);
                }
                return true;
            }
        }

        public void Dispose() { Dispose(2000); }

        /// <summary>Stops taking work, lets the worker finish what is queued, and waits for it up to
        /// <paramref name="timeoutMs"/>.</summary>
        public void Dispose(int timeoutMs)
        {
            lock (_gate)
            {
                if (_stopping) return;
                _stopping = true;
                Monitor.PulseAll(_gate);
            }
            try { _thread.Join(timeoutMs); } catch { }
        }

        private bool HasWorkLocked()
        {
            return _replaceOrder.Count > 0 || _appends.Count > 0 || _takeRequests.Count > 0 || _droppedAppends > 0;
        }

        private void Run()
        {
            var replaces = new List<KeyValuePair<string, Replace>>();
            var appends = new List<KeyValuePair<string, string>>();
            var takes = new List<string>();
            var takenNow = new List<KeyValuePair<string, string>>();
            while (true)
            {
                int dropped;
                lock (_gate)
                {
                    while (!HasWorkLocked() && !_stopping) Monitor.Wait(_gate);
                    if (!HasWorkLocked() && _stopping) { Monitor.PulseAll(_gate); return; }
                    for (int i = 0; i < _replaceOrder.Count; i++)
                        replaces.Add(new KeyValuePair<string, Replace>(_replaceOrder[i], _replaces[_replaceOrder[i]]));
                    _replaceOrder.Clear();
                    _replaces.Clear();
                    List<KeyValuePair<string, string>> swap = _appends;
                    _appends = appends;
                    appends = swap;
                    takes.AddRange(_takeRequests);
                    _takeRequests.Clear();
                    dropped = _droppedAppends;
                    _droppedAppends = 0;
                    _busy = true;
                }

                try
                {
                    Action hook = BeforeBatch;
                    if (hook != null) hook();
                }
                catch { }

                WriteAppends(appends, dropped);
                for (int i = 0; i < replaces.Count; i++) WriteReplace(replaces[i].Key, replaces[i].Value);
                for (int i = 0; i < takes.Count; i++)
                {
                    string text = Take(takes[i]);
                    if (!string.IsNullOrEmpty(text)) takenNow.Add(new KeyValuePair<string, string>(takes[i], text));
                }

                lock (_gate)
                {
                    for (int i = 0; i < takenNow.Count; i++)
                    {
                        Queue<string> queue;
                        if (!_taken.TryGetValue(takenNow[i].Key, out queue))
                        {
                            queue = new Queue<string>();
                            _taken[takenNow[i].Key] = queue;
                        }
                        queue.Enqueue(takenNow[i].Value);
                    }
                    if (takenNow.Count > 0) _hasTaken = true;
                    _busy = false;
                    Monitor.PulseAll(_gate);
                }
                replaces.Clear();
                appends.Clear();
                takes.Clear();
                takenNow.Clear();
            }
        }

        private void WriteAppends(List<KeyValuePair<string, string>> appends, int dropped)
        {
            int i = 0;
            while (i < appends.Count)
            {
                string path = appends[i].Key;
                var text = new StringBuilder();
                while (i < appends.Count && string.Equals(appends[i].Key, path, StringComparison.Ordinal))
                {
                    text.Append(appends[i].Value);
                    i++;
                }
                try { File.AppendAllText(path, text.ToString()); }
                catch (Exception ex) { _warn(ex, "Append to " + path + " failed."); }
            }
            if (dropped > 0) _warn(null, dropped + " file append(s) dropped while the writer was behind.");
        }

        private void WriteReplace(string path, Replace replace)
        {
            bool ok = false;
            try
            {
                string temp = path + ".tmp";
                File.WriteAllText(temp, replace.Content);
                if (File.Exists(path))
                {
                    try { SwapFile(temp, path); }
                    catch (UnauthorizedAccessException)
                    {
                        // File.Replace needs more rights than a delete and a move do.
                        File.Delete(path);
                        File.Move(temp, path);
                    }
                }
                else File.Move(temp, path);
                ok = true;
            }
            catch (Exception ex) { _warn(ex, "Write of " + path + " failed."); }
            if (replace.Done != null)
            {
                try { replace.Done(ok); }
                catch (Exception ex) { _warn(ex, "Completion for " + path + " threw."); }
            }
        }

        private string Take(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string raw;
                try { raw = File.ReadAllText(path); }
                catch (IOException ex)
                {
                    // Almost always the writer still holding the handle. Leave the file for the next
                    // request: deleting it here loses whatever was being written.
                    _warn(ex, path + " is locked; will retry next poll.");
                    return null;
                }
                catch (Exception ex)
                {
                    // Anything else is unlikely to fix itself: clear the file rather than re-reading it forever.
                    _warn(ex, path + " could not be read; discarding.");
                    try { File.Delete(path); } catch { }
                    return null;
                }
                try { File.Delete(path); } catch { }
                return raw;
            }
            catch (Exception ex)
            {
                _warn(ex, path + " take failed.");
                return null;
            }
        }
    }
}
