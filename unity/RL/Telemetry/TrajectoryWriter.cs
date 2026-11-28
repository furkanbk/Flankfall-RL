using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using UnityEngine;

/// <summary>
/// TrajectoryWriter — the offline training corpus (RL-DESIGN §4.1 "Training" tier): every commander
/// decision of a sampled match as (observation, action), plus the team reward per tick and the outcome,
/// in a compact gzip'd binary file. The Python ingester converts these to Parquet partitioned by
/// rules_hash / obs_hash (§5.5).
///
/// Why Unity writes binary and Python writes Parquet: there is no Parquet writer worth shipping inside a
/// game build, and the ingester needs pyarrow anyway. Float32 records + gzip keep a match to a few MB.
///
/// Sampled (§4.4): self-play keeps a fraction (the trainer already consumed these steps); eval and
/// record keep every match; canary keeps none.
///
/// FORMAT (little-endian), file <c>&lt;match&gt;.traj.gz</c> (written as .tmp, renamed when the match ends;
/// <c>.aborted.traj.gz</c> when cut short):
///   "RLTJ" | int32 version | int32 headerLen | header JSON (utf-8)
///   then records, each starting with a byte type:
///     1 decision: int32 tick, int32 armyId, byte team, byte scripted, int16 nArmies, int16 nZones,
///                 float32[vector], float32[nArmies*armyFeat], float32[nZones*zoneFeat], int32[4] actions
///     2 reward:   int32 tick, float32 rewardRed            (Blue's is the negative)
///     3 end:      int32 tick, byte outcome (0 red, 1 blue, 2 draw, 3 aborted), float32 terminalRed
/// The file is written through a background thread; the main thread only serialises one record into a
/// reused buffer.
/// </summary>
public sealed class TrajectoryWriter : IDisposable
{
    public const int FormatVersion = 1;

    private enum OpKind { Open, Data, Close }
    private struct Op
    {
        public OpKind Kind;
        public byte[] Data;
        public string Tmp, Final;
        public bool Aborted;
    }

    private readonly string _dir;
    private readonly ConcurrentQueue<Op> _queue = new ConcurrentQueue<Op>();
    private readonly AutoResetEvent _signal = new AutoResetEvent(false);
    private readonly Thread _thread;
    private volatile bool _stopping;

    private readonly MemoryStream _rec = new MemoryStream(8192);
    private readonly BinaryWriter _bw;
    private bool _active;

    public bool Active => _active;

    public TrajectoryWriter(string logRoot)
    {
        _dir = Path.Combine(logRoot, "trajectories");
        Directory.CreateDirectory(_dir);
        _bw = new BinaryWriter(_rec, Encoding.UTF8, leaveOpen: true);
        _thread = new Thread(Run) { IsBackground = true, Name = "RL TrajectoryWriter" };
        _thread.Start();
    }

    public void Begin(string matchId, string obsHash, string rulesHash)
    {
        if (_active) End(-1, 3, 0f);
        string final = Path.Combine(_dir, matchId + ".traj.gz");
        _queue.Enqueue(new Op { Kind = OpKind.Open, Tmp = final + ".tmp", Final = final });
        _active = true;

        var sb = new StringBuilder(256);
        sb.Append('{');
        JsonText.KV(sb, "match_id", matchId).Append(',');
        JsonText.KV(sb, "obs_hash", obsHash).Append(',');
        JsonText.KV(sb, "rules_hash", rulesHash).Append(',');
        JsonText.KV(sb, "vector_size", CommanderObsLayout.VectorSize).Append(',');
        JsonText.KV(sb, "army_features", CommanderObsLayout.ArmyFeatureSize).Append(',');
        JsonText.KV(sb, "zone_features", CommanderObsLayout.ZoneFeatureSize).Append(',');
        JsonText.KV(sb, "max_armies", CommanderObsLayout.MaxArmies).Append(',');
        JsonText.KV(sb, "max_zones", CommanderObsLayout.MaxZones).Append(',');
        JsonText.Key(sb, "branches").Append('[').Append(string.Join(",", CommanderObsLayout.BranchSizes)).Append(']');
        sb.Append('}');
        byte[] header = Encoding.UTF8.GetBytes(sb.ToString());

        Reset();
        _bw.Write(Encoding.ASCII.GetBytes("RLTJ"));
        _bw.Write(FormatVersion);
        _bw.Write(header.Length);
        _bw.Write(header);
        Push();
    }

    public void Decision(int tick, int armyId, TeamType team, bool scripted,
                         float[] vector, float[] armies, int nArmies, float[] zones, int nZones, int[] actions)
    {
        if (!_active) return;
        Reset();
        _bw.Write((byte)1);
        _bw.Write(tick);
        _bw.Write(armyId);
        _bw.Write((byte)(int)team);
        _bw.Write((byte)(scripted ? 1 : 0));
        _bw.Write((short)nArmies);
        _bw.Write((short)nZones);
        for (int i = 0; i < CommanderObsLayout.VectorSize; i++) _bw.Write(vector[i]);
        int na = nArmies * CommanderObsLayout.ArmyFeatureSize;
        for (int i = 0; i < na; i++) _bw.Write(armies[i]);
        int nz = nZones * CommanderObsLayout.ZoneFeatureSize;
        for (int i = 0; i < nz; i++) _bw.Write(zones[i]);
        for (int i = 0; i < 4; i++) _bw.Write(actions[i]);
        Push();
    }

    public void Reward(int tick, float rewardRed)
    {
        if (!_active) return;
        Reset();
        _bw.Write((byte)2);
        _bw.Write(tick);
        _bw.Write(rewardRed);
        Push();
    }

    /// <summary>outcome: 0 red, 1 blue, 2 draw, 3 aborted.</summary>
    public void End(int tick, byte outcome, float terminalRed)
    {
        if (!_active) return;
        Reset();
        _bw.Write((byte)3);
        _bw.Write(tick);
        _bw.Write(outcome);
        _bw.Write(terminalRed);
        Push();
        _queue.Enqueue(new Op { Kind = OpKind.Close, Aborted = outcome == 3 });
        _signal.Set();
        _active = false;
    }

    void Reset() { _rec.Position = 0; _rec.SetLength(0); }

    void Push()
    {
        _bw.Flush();
        _queue.Enqueue(new Op { Kind = OpKind.Data, Data = _rec.ToArray() });
    }

    void Run()
    {
        FileStream file = null;
        GZipStream gz = null;
        string tmp = null, final = null;

        while (true)
        {
            _signal.WaitOne(500);
            while (_queue.TryDequeue(out Op op))
            {
                try
                {
                    switch (op.Kind)
                    {
                        case OpKind.Open:
                            gz?.Dispose(); file?.Dispose();
                            tmp = op.Tmp; final = op.Final;
                            file = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.Read);
                            gz = new GZipStream(file, System.IO.Compression.CompressionLevel.Fastest);
                            break;
                        case OpKind.Data:
                            gz?.Write(op.Data, 0, op.Data.Length);
                            break;
                        case OpKind.Close:
                            gz?.Dispose(); file?.Dispose();
                            gz = null; file = null;
                            if (tmp != null)
                            {
                                string dest = op.Aborted ? final.Replace(".traj.gz", ".aborted.traj.gz") : final;
                                if (File.Exists(dest)) File.Delete(dest);
                                File.Move(tmp, dest);
                            }
                            tmp = final = null;
                            break;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[TrajectoryWriter] " + e.Message);
                }
            }

            if (_stopping && _queue.IsEmpty)
            {
                // A match open at shutdown stays a .tmp — the ingester ignores it.
                try { gz?.Dispose(); file?.Dispose(); } catch { }
                return;
            }
        }
    }

    public void Dispose()
    {
        _stopping = true;
        _signal.Set();
        if (_thread.IsAlive) _thread.Join(5000);
        _bw.Dispose();
    }
}
