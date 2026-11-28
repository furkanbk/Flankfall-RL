using System.Globalization;
using System.Text;
using UnityEngine;

/// <summary>
/// JsonText — the handful of JSON-writing helpers the telemetry needs, appending straight into a
/// caller-owned <see cref="StringBuilder"/>.
///
/// Why not JsonUtility / a JSON library: RL-DESIGN §5.4 — serialising objects per event on the main
/// thread is GC pressure on the hottest loop when the sim runs unthrottled. Events are small and their
/// shapes are fixed, so writing the text directly into one reused builder allocates only the final line.
/// Numbers are always written in the invariant culture (a Turkish-locale machine would otherwise write
/// "1,5" and produce invalid JSON).
/// </summary>
public static class JsonText
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static StringBuilder Key(StringBuilder sb, string key)
    {
        Str(sb, key);
        return sb.Append(':');
    }

    public static StringBuilder Str(StringBuilder sb, string s)
    {
        sb.Append('"');
        if (s != null)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
        }
        return sb.Append('"');
    }

    public static StringBuilder Num(StringBuilder sb, float v)
    {
        if (float.IsNaN(v) || float.IsInfinity(v)) return sb.Append("null");
        return sb.Append(v.ToString("0.####", Inv));
    }

    public static StringBuilder Num(StringBuilder sb, double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return sb.Append("null");
        return sb.Append(v.ToString("0.######", Inv));
    }

    public static StringBuilder Num(StringBuilder sb, int v) => sb.Append(v.ToString(Inv));
    public static StringBuilder Num(StringBuilder sb, long v) => sb.Append(v.ToString(Inv));
    public static StringBuilder Bool(StringBuilder sb, bool v) => sb.Append(v ? "true" : "false");

    // ---- key:value shorthands (leading comma handled by the caller's `first` flag) ----

    public static StringBuilder KV(StringBuilder sb, string key, string value) { Key(sb, key); return Str(sb, value); }
    public static StringBuilder KV(StringBuilder sb, string key, float value) { Key(sb, key); return Num(sb, value); }
    public static StringBuilder KV(StringBuilder sb, string key, int value) { Key(sb, key); return Num(sb, value); }
    public static StringBuilder KV(StringBuilder sb, string key, long value) { Key(sb, key); return Num(sb, value); }
    public static StringBuilder KV(StringBuilder sb, string key, bool value) { Key(sb, key); return Bool(sb, value); }

    /// <summary>[x,z] rounded to 0.1 m — positions in the log never need more.</summary>
    public static StringBuilder XZ(StringBuilder sb, Vector3 p)
    {
        sb.Append('[');
        Num(sb, Mathf.Round(p.x * 10f) / 10f).Append(',');
        return Num(sb, Mathf.Round(p.z * 10f) / 10f).Append(']');
    }

    public static string TeamKey(TeamType t) => t == TeamType.Red ? "red" : "blue";
}
