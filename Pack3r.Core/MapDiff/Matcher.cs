namespace Pack3r.MapDiff;

internal static class Matcher
{
    /// <summary>Minimum share of a primitive's faces (or patch rows) that must be the same to pair it as changed.</summary>
    public const double PrimitiveThreshold = 0.5;

    /// <summary>Above this many comparisons, point entities are only paired by name or origin.</summary>
    private const long MaxBruteForcePairs = 1_000_000;

    /// <summary>
    /// Matches identical items by hash, counting duplicates, the first unmatched item on the right for each on the
    /// left. Returns for each item the index of its match on the other side, or -1.
    /// </summary>
    public static (int[] leftToRight, int[] rightToLeft) MatchExact<T>(
        IReadOnlyList<T> left,
        IReadOnlyList<T> right,
        Func<T, UInt128> hash)
    {
        var available = new Dictionary<UInt128, Queue<int>>(right.Count);

        for (int i = 0; i < right.Count; i++)
        {
            var h = hash(right[i]);

            if (!available.TryGetValue(h, out var queue))
                available[h] = queue = new Queue<int>(1);

            queue.Enqueue(i);
        }

        var leftToRight = new int[left.Count];
        var rightToLeft = new int[right.Count];
        Array.Fill(rightToLeft, -1);

        for (int i = 0; i < left.Count; i++)
        {
            if (available.TryGetValue(hash(left[i]), out var queue) && queue.TryDequeue(out int r))
            {
                leftToRight[i] = r;
                rightToLeft[r] = i;
            }
            else
            {
                leftToRight[i] = -1;
            }
        }

        return (leftToRight, rightToLeft);
    }

    /// <summary>
    /// Pairs primitives of the same kind that share at least half of their faces, or half of their face planes
    /// (e.g. a retextured brush). Best scores are paired first.
    /// </summary>
    public static List<(int left, int right)> PairPrimitives(
        IReadOnlyList<MapPrimitive> left,
        List<int> leftIndices,
        IReadOnlyList<MapPrimitive> right,
        List<int> rightIndices)
    {
        if (leftIndices.Count == 0 || rightIndices.Count == 0)
            return [];

        var byPart = new Dictionary<UInt128, List<int>>();
        var byGeometry = new Dictionary<UInt128, List<int>>();

        foreach (int r in rightIndices)
        {
            var primitive = right[r];

            if (primitive.Kind == PrimitiveKind.Brush)
                Index(byPart, primitive.PartHashes, r);

            Index(byGeometry, primitive.GeometryHashes, r);
        }

        var candidates = new List<(double score, int left, int right)>();
        var partCounts = new Dictionary<int, int>();
        var geometryCounts = new Dictionary<int, int>();

        foreach (int l in leftIndices)
        {
            var primitive = left[l];
            partCounts.Clear();
            geometryCounts.Clear();

            if (primitive.Kind == PrimitiveKind.Brush)
                Count(byPart, primitive.PartHashes, partCounts);

            Count(byGeometry, primitive.GeometryHashes, geometryCounts);

            foreach (int r in partCounts.Keys.Union(geometryCounts.Keys))
            {
                var other = right[r];

                if (other.Kind != primitive.Kind)
                    continue;

                double score = 0;

                if (partCounts.TryGetValue(r, out int parts))
                    score = parts / (double)Math.Max(Distinct(primitive.PartHashes), Distinct(other.PartHashes));

                if (geometryCounts.TryGetValue(r, out int geometry))
                    score = Math.Max(score, geometry / (double)Math.Max(Distinct(primitive.GeometryHashes), Distinct(other.GeometryHashes)));

                if (score >= PrimitiveThreshold)
                    candidates.Add((score, l, r));
            }
        }

        return Assign(candidates);

        static void Index(Dictionary<UInt128, List<int>> index, UInt128[] hashes, int item)
        {
            foreach (var hash in hashes.Distinct())
            {
                if (!index.TryGetValue(hash, out var list))
                    index[hash] = list = [];

                list.Add(item);
            }
        }

        static void Count(Dictionary<UInt128, List<int>> index, UInt128[] hashes, Dictionary<int, int> counts)
        {
            foreach (var hash in hashes.Distinct())
            {
                if (index.TryGetValue(hash, out var list))
                {
                    foreach (int r in list)
                        counts[r] = counts.GetValueOrDefault(r) + 1;
                }
            }
        }

        static int Distinct(UInt128[] hashes) => Math.Max(1, hashes.Distinct().Count());
    }

    /// <summary>
    /// Pairs primitives that were moved without other changes (see <see cref="MapPrimitive.ShapeHash"/>), the
    /// nearest ones first.
    /// </summary>
    public static List<(int left, int right)> PairMovedPrimitives(
        IReadOnlyList<MapPrimitive> left,
        List<int> leftIndices,
        IReadOnlyList<MapPrimitive> right,
        List<int> rightIndices)
    {
        if (leftIndices.Count == 0 || rightIndices.Count == 0)
            return [];

        var byShape = rightIndices.GroupBy(r => (right[r].Kind, right[r].ShapeHash)).ToDictionary(g => g.Key, g => g.ToList());
        var candidates = new List<(double score, int left, int right)>();

        foreach (var group in leftIndices.GroupBy(l => (left[l].Kind, left[l].ShapeHash)))
        {
            if (!byShape.TryGetValue(group.Key, out var others) || (long)group.Count() * others.Count > MaxBruteForcePairs)
                continue;

            foreach (int l in group)
            {
                foreach (int r in others)
                    candidates.Add((-Distance(left[l].Bounds.Min, right[r].Bounds.Min), l, r));
            }
        }

        return Assign(candidates);
    }

    internal static double Distance(Vec3 a, Vec3 b)
    {
        double x = a.X - b.X, y = a.Y - b.Y, z = a.Z - b.Z;
        return Math.Sqrt(x * x + y * y + z * z);
    }

    /// <summary>
    /// Pairs entities of the same classname that were modified:
    /// <list type="bullet">
    /// <item>same <c>targetname</c> or <c>scriptname</c></item>
    /// <item>brush entities: at least one identical primitive, and half of the key/value pairs the same</item>
    /// <item>point entities: same origin and half of the key/value pairs, or three quarters of the pairs</item>
    /// <item>moved entities: same keys except origin, and the same brushes moved (with <paramref name="detectMoves"/>)</item>
    /// </list>
    /// </summary>
    public static List<(MapEntity left, MapEntity right)> PairEntities(List<MapEntity> left, List<MapEntity> right, bool detectMoves)
    {
        if (left.Count == 0 || right.Count == 0)
            return [];

        var result = new List<(MapEntity, MapEntity)>();

        var rightByClass = right
            .Select((e, i) => (e, i))
            .GroupBy(x => x.e.ClassName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var leftGroup in left.Select((e, i) => (e, i)).GroupBy(x => x.e.ClassName, StringComparer.OrdinalIgnoreCase))
        {
            if (!rightByClass.TryGetValue(leftGroup.Key, out var rightGroup))
                continue;

            var ls = leftGroup.Select(x => x.e).ToList();
            var rs = rightGroup.Select(x => x.e).ToList();

            foreach (var (l, r) in Assign(EntityCandidates(ls, rs, detectMoves)))
                result.Add((ls[l], rs[r]));
        }

        return result;
    }

    private static List<(double score, int left, int right)> EntityCandidates(List<MapEntity> left, List<MapEntity> right, bool detectMoves)
    {
        var byShape = new Dictionary<UInt128, List<int>>();
        var pairsOf = new Dictionary<MapEntity, HashSet<(string, string)>>(ReferenceEqualityComparer.Instance);
        var byName = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var byOrigin = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var byPrimitive = new Dictionary<UInt128, List<int>>();

        for (int r = 0; r < right.Count; r++)
        {
            var entity = right[r];

            foreach (var name in Names(entity))
                Add(byName, name, r);

            if (Origin(entity) is { } origin)
                Add(byOrigin, origin, r);

            foreach (var hash in entity.Primitives.Select(p => p.Hash).Distinct())
                Add(byPrimitive, hash, r);

            if (detectMoves)
                Add(byShape, ShapeOf(entity), r);
        }

        var candidates = new Dictionary<(int, int), double>();
        bool bruteForce = (long)left.Count * right.Count <= MaxBruteForcePairs;

        for (int l = 0; l < left.Count; l++)
        {
            var entity = left[l];
            bool hasPrimitives = entity.Primitives.Count > 0;

            foreach (var name in Names(entity))
            {
                foreach (int r in byName.GetValueOrDefault(name) ?? [])
                {
                    if (hasPrimitives == right[r].Primitives.Count > 0)
                        Consider(l, r, 1 + KeyValueSimilarity(entity, right[r]));
                }
            }

            if (detectMoves)
            {
                foreach (int r in byShape.GetValueOrDefault(ShapeOf(entity)) ?? [])
                    Consider(l, r, 0.6 + 0.1 / (1 + Distance(Position(entity), Position(right[r]))));
            }

            if (hasPrimitives)
            {
                var shared = new Dictionary<int, int>();

                foreach (var hash in entity.Primitives.Select(p => p.Hash).Distinct())
                {
                    foreach (int r in byPrimitive.GetValueOrDefault(hash) ?? [])
                        shared[r] = shared.GetValueOrDefault(r) + 1;
                }

                foreach (var (r, count) in shared)
                {
                    double kv = KeyValueSimilarity(entity, right[r]);

                    if (kv >= 0.5)
                        Consider(l, r, kv + count / (double)Math.Max(entity.Primitives.Count, right[r].Primitives.Count));
                }
            }
            else
            {
                if (Origin(entity) is { } origin)
                {
                    foreach (int r in byOrigin.GetValueOrDefault(origin) ?? [])
                    {
                        double kv = KeyValueSimilarity(entity, right[r]);

                        if (right[r].Primitives.Count == 0 && kv >= 0.5)
                            Consider(l, r, kv + 0.5);
                    }
                }

                if (bruteForce)
                {
                    for (int r = 0; r < right.Count; r++)
                    {
                        if (right[r].Primitives.Count > 0)
                            continue;

                        double kv = KeyValueSimilarity(entity, right[r]);

                        if (kv >= 0.75)
                            Consider(l, r, kv);
                    }
                }
            }
        }

        return candidates.Select(kvp => (kvp.Value, kvp.Key.Item1, kvp.Key.Item2)).ToList();

        void Consider(int l, int r, double score)
        {
            if (!candidates.TryGetValue((l, r), out double existing) || existing < score)
                candidates[(l, r)] = score;
        }

        double KeyValueSimilarity(MapEntity a, MapEntity b)
        {
            var pa = PairsOf(a);
            var pb = PairsOf(b);
            int shared = pa.Count(pb.Contains);
            int union = pa.Count + pb.Count - shared;
            return union == 0 ? 1 : shared / (double)union;
        }

        HashSet<(string, string)> PairsOf(MapEntity entity)
        {
            if (!pairsOf.TryGetValue(entity, out var set))
            {
                set = entity.KeyValues.Select(kv => (kv.Key.ToLowerInvariant(), kv.Value)).ToHashSet();
                pairsOf[entity] = set;
            }

            return set;
        }

        // keys other than origin, and the primitives' shapes regardless of position
        static UInt128 ShapeOf(MapEntity entity) => Canonical.Combine(
            'M',
            Canonical.HashKeyValues(entity.KeyValues.Where(kv => !kv.Key.Equals("origin", StringComparison.OrdinalIgnoreCase))),
            Canonical.HashUnordered('G', entity.Primitives.Select(p => p.ShapeHash)));

        static Vec3 Position(MapEntity entity)
        {
            if (entity.Primitives.Count > 0)
                return entity.Primitives[0].Bounds.Min;

            var parts = (entity.Get("origin") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 3 &&
                double.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out double x) &&
                double.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out double y) &&
                double.TryParse(parts[2], System.Globalization.CultureInfo.InvariantCulture, out double z)
                ? new Vec3(x, y, z)
                : default;
        }

        static IEnumerable<string> Names(MapEntity entity)
        {
            if (entity.Get("targetname") is { Length: > 0 } targetname)
                yield return "t:" + targetname;

            if (entity.Get("scriptname") is { Length: > 0 } scriptname)
                yield return "s:" + scriptname;
        }

        static string? Origin(MapEntity entity) => entity.Get("origin") is { Length: > 0 } origin
            ? string.Join(' ', origin.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            : null;

        static void Add<TKey>(Dictionary<TKey, List<int>> index, TKey key, int item) where TKey : notnull
        {
            if (!index.TryGetValue(key, out var list))
                index[key] = list = [];

            list.Add(item);
        }
    }

    /// <summary>Takes the best scoring candidates first, each item is paired at most once.</summary>
    private static List<(int left, int right)> Assign(List<(double score, int left, int right)> candidates)
    {
        candidates.Sort(static (a, b) =>
        {
            int cmp = b.score.CompareTo(a.score);
            if (cmp == 0) cmp = a.left.CompareTo(b.left);
            if (cmp == 0) cmp = a.right.CompareTo(b.right);
            return cmp;
        });

        var usedLeft = new HashSet<int>();
        var usedRight = new HashSet<int>();
        var result = new List<(int, int)>();

        foreach (var (_, l, r) in candidates)
        {
            if (usedLeft.Contains(l) || usedRight.Contains(r))
                continue;

            usedLeft.Add(l);
            usedRight.Add(r);
            result.Add((l, r));
        }

        return result;
    }
}
