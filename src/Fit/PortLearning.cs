using System.Numerics;

namespace ModCloset2.Fit;

// Pure code (no game, no Dalamud). Linked into tests/FitTests.

/// <summary>
/// Ports that learn from hand-made ports: a mod you own that offers a piece for two body sizes (an option for Rue S and
/// one for Rue L, the same mesh in two shapes) shows what a person did where the plain port (following the body) falls
/// short: looser here, tighter there. What they did beyond the plain port is kept as corrections at places on the old
/// body, and added to a port of another piece between the same two bodies where it comes close to those places.
/// </summary>
public static class PortLearning
{
    /// <summary> How far from a learned place a correction still counts (metres). </summary>
    public const float Reach = 0.03f;

    /// <summary> Corrections larger than this (metres) mean the two options are not the same piece in two sizes. </summary>
    public const float MostCorrection = 0.06f;

    /// <summary> What one hand-made port teaches: places on the old body's side and what was done there beyond the plain port. </summary>
    public sealed record Example(Vector3[] Places, Vector3[] Corrections);

    /// <summary>
    /// What the hand-made port of <paramref name="madeFrom"/> (for <paramref name="from"/>) into <paramref name="madeTo"/>
    /// (for <paramref name="to"/>) teaches; null when the two are not the same mesh or not a port of each other.
    /// </summary>
    public static Example? Learn(FitMesh madeFrom, FitMesh madeTo, FitMesh from, FitMesh to, CancellationToken stop = default)
    {
        if (!FitFix.SameMesh(madeFrom, madeTo) || madeFrom.Positions.Length == 0)
            return null;
        var plain = FitFix.Port(madeFrom, from, to, stop);
        var corrections = new Vector3[plain.Length];
        var big = 0;
        for (var i = 0; i < plain.Length; ++i)
        {
            corrections[i] = madeTo.Positions[i] - (madeFrom.Positions[i] + plain[i]);
            if (corrections[i].Length() > MostCorrection)
                ++big;
        }

        // a few wild points are a strap moved by hand; many are another design
        if (big > plain.Length / 20)
            return null;

        // only the places that teach something, at most a few thousand
        var places = new List<Vector3>();
        var kept   = new List<Vector3>();
        var step   = Math.Max(1, plain.Length / 6000);
        for (var i = 0; i < plain.Length; i += step)
        {
            var c = corrections[i];
            if (c.Length() > MostCorrection)
                continue;
            places.Add(madeFrom.Positions[i]);
            kept.Add(c);
        }

        return places.Count == 0 ? null : new Example(places.ToArray(), kept.ToArray());
    }

    /// <summary>
    /// The corrections for a port of <paramref name="piece"/>, from what <paramref name="examples"/> teach: per point, the
    /// corrections learned near it, weighted by closeness; nothing where no example comes close.
    /// </summary>
    public static Vector3[] Apply(FitMesh piece, IReadOnlyList<Example> examples, CancellationToken stop = default)
    {
        var result = new Vector3[piece.Positions.Length];
        if (examples.Count == 0)
            return result;
        var places      = examples.SelectMany(e => e.Places).ToArray();
        var corrections = examples.SelectMany(e => e.Corrections).ToArray();
        var index       = new PointIndex(places, Reach);
        for (var i = 0; i < result.Length; ++i)
        {
            if ((i & 1023) == 0)
                stop.ThrowIfCancellationRequested();
            var p   = piece.Positions[i];
            var sum = Vector3.Zero;
            var w   = 0f;
            foreach (var j in index.Near(p, Reach))
            {
                var d = Vector3.Distance(p, places[j]) / Reach;
                if (d >= 1)
                    continue;
                var k = (1 - d) * (1 - d);
                sum += corrections[j] * k;
                w   += k;
            }

            // the average near the point, trusted fully once a few places agree
            if (w > 0)
                result[i] = sum / w * MathF.Min(1, w);
        }

        FitFix.Smooth(piece, result, 2);
        return result;
    }
}
