using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;

/// <summary>
/// MatchLogger — writes one NDJSON file per match in the frozen envelope of RL-DESIGN §5.1:
///
///     {"m":"&lt;match uuid&gt;","t":&lt;tick&gt;,"team":"red"|"blue"|null,"e":"&lt;event&gt;","v":&lt;schema&gt;,"p":{…}}
///
/// m, t, team, e, v are stable FOREVER. Everything that may evolve goes inside p. New event kinds are
/// new e values; new fields are new keys in p — old readers ignore what they do not know, old rows stay
/// valid, and moving the rows from Postgres to Parquet or ClickHouse later is pure ETL (§4.2).
///
/// CRASH SAFETY (§10.4). A match is written to <c>&lt;id&gt;.ndjson.tmp</c> and renamed to
/// <c>&lt;id&gt;.ndjson</c> only when it ends normally (<c>&lt;id&gt;.aborted.ndjson</c> when it was cut
/// short). The ingester never touches a .tmp that is still growing, and treats a stale one as aborted,
/// so a killed process can never produce a file that looks like a finished match.
///
/// OFF THE MAIN THREAD (§5.4). The main thread only formats a line (into a reused builder) and enqueues
/// it; a background thread owns the file, appends, and flushes about once a second. Disk latency never
/// stalls the simulation.
/// </summary>
public sealed class MatchLogger : IDisposable
{
    public const int SchemaVersion = 1;

    private enum OpKind { Open, Line, Close }
    private struct Op
    {
        public OpKind Kind;
        public string Text;        // line, or path for Open
        public string FinalPath;   // for Close
    }

    private readonly string _dir;
    private readonly ConcurrentQueue<Op> _queue = new ConcurrentQueue<Op>();
    private readonly AutoResetEvent _signal = new AutoResetEvent(false);
    private readonly Thread _thread;
    private volatile bool _stopping;

    private readonly StringBuilder _sb = new StringBuilder(512);
    private string _matchId;
    private string _tmpPath;
    private int _lines;

    public string Directory => _dir;
    public string MatchId => _matchId;
    public bool InMatch => _matchId != null;

    public MatchLogger(string logRoot)
    {
        _dir = Path.Combine(logRoot, "matches");
        System.IO.Directory.CreateDirectory(_dir);
        _thread = new Thread(Run) { IsBackground = true, Name = "RL MatchLogger" };
        _thread.Start();
    }

    // ------------------------------------------------------------------ match lifecycle

    public string BeginMatch()
    {
        if (InMatch) EndMatch(aborted: true);
        _matchId = Guid.NewGuid().ToString();
        _tmpPath = Path.Combine(_dir, _matchId + ".ndjson.tmp");
        _lines = 0;
        _queue.Enqueue(new Op { Kind = OpKind.Open, Text = _tmpPath });
        return _matchId;
    }

    public void EndMatch(bool aborted)
    {
        if (!InMatch) return;
        string final = Path.Combine(_dir, _matchId + (aborted ? ".aborted.ndjson" : ".ndjson"));
        _queue.Enqueue(new Op { Kind = OpKind.Close, FinalPath = final });
        _signal.Set();
        _matchId = null;
    }

    // ------------------------------------------------------------------ events

    /// <summary>
    /// Start an event line. Write the payload's fields into the returned builder (no braces — they are
    /// added), then call <see cref="Commit"/>. One event at a time; the builder is reused.
    /// </summary>
    public StringBuilder Begin(int tick, string eventType, TeamType? team)
    {
        _sb.Clear();
        _sb.Append('{');
        JsonText.KV(_sb, "m", _matchId).Append(',');
        JsonText.KV(_sb, "t", tick).Append(',');
        JsonText.Key(_sb, "team");
        if (team.HasValue) JsonText.Str(_sb, JsonText.TeamKey(team.Value)); else _sb.Append("null");
        _sb.Append(',');
        JsonText.KV(_sb, "e", eventType).Append(',');
        JsonText.KV(_sb, "v", SchemaVersion).Append(',');
        _sb.Append("\"p\":{");
        return _sb;
    }

    public void Commit()
    {
        if (!InMatch) return;
        _sb.Append("}}");
        _queue.Enqueue(new Op { Kind = OpKind.Line, Text = _sb.ToString() });
        _lines++;
    }

    public int LinesThisMatch => _lines;

    // ------------------------------------------------------------------ writer thread

    void Run()
    {
        StreamWriter writer = null;
        string openPath = null;
        var lastFlush = DateTime.UtcNow;

        while (true)
        {
            _signal.WaitOne(250);
            while (_queue.TryDequeue(out Op op))
            {
                try
                {
                    switch (op.Kind)
                    {
                        case OpKind.Open:
                            writer?.Dispose();
                            openPath = op.Text;
                            writer = new StreamWriter(new FileStream(openPath, FileMode.Create, FileAccess.Write, FileShare.Read),
                                                      new UTF8Encoding(false), 1 << 16);
                            break;
                        case OpKind.Line:
                            writer?.Write(op.Text);
                            writer?.Write('\n');
                            break;
                        case OpKind.Close:
                            if (writer != null)
                            {
                                writer.Flush();
                                writer.Dispose();
                                writer = null;
                                if (File.Exists(op.FinalPath)) File.Delete(op.FinalPath);
                                File.Move(openPath, op.FinalPath);
                            }
                            openPath = null;
                            break;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[MatchLogger] " + e.Message);
                }
            }

            if (writer != null && (DateTime.UtcNow - lastFlush).TotalSeconds >= 1.0)
            {
                try { writer.Flush(); } catch { /* disk full etc. — keep simulating */ }
                lastFlush = DateTime.UtcNow;
            }

            if (_stopping && _queue.IsEmpty)
            {
                // A match still open at shutdown stays a .tmp — the ingester treats it as aborted.
                try { writer?.Flush(); writer?.Dispose(); } catch { }
                return;
            }
        }
    }

    public void Dispose()
    {
        _stopping = true;
        _signal.Set();
        if (_thread.IsAlive) _thread.Join(5000);
    }
}
