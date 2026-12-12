namespace Pack3r.MapDiff;

public enum ChangeKind : byte
{
    /// <summary>Identical in both.</summary>
    Same,

    /// <summary>Only in the left (old) side.</summary>
    Removed,

    /// <summary>Only in the right (new) side.</summary>
    Added,

    /// <summary>Different in the sides, but recognized as the same item, e.g. a light with a new color.</summary>
    Changed,
}

/// <summary>A key whose value differs, <see langword="null"/> if the key is missing on that side.</summary>
public sealed record KeyChange(string Key, string? Old, string? New);

public sealed record PrimitiveMatch(ChangeKind Kind, MapPrimitive? Left, MapPrimitive? Right);

public sealed class EntityMatch
{
    internal EntityMatch(ChangeKind kind, MapEntity? left, MapEntity? right)
    {
        Kind = kind;
        Left = left;
        Right = right;
    }

    public ChangeKind Kind { get; }
    public MapEntity? Left { get; }
    public MapEntity? Right { get; }

    /// <summary>Changed keys of a changed entity.</summary>
    public IReadOnlyList<KeyChange> KeyChanges { get; internal set; } = [];

    /// <summary>All primitives of a changed entity, also the ones that are the same.</summary>
    public IReadOnlyList<PrimitiveMatch> Primitives { get; internal set; } = [];
}

public sealed class CompareOptions
{
    public static readonly CompareOptions Default = new();

    /// <summary>
    /// Whether to recognize items that were modified, instead of reporting them as removed and added.
    /// </summary>
    public bool DetectChanges { get; init; } = true;

    /// <summary>
    /// Whether to recognize brushes, patches and entities that were moved without other changes, when
    /// <see cref="DetectChanges"/> is on. The nearest one with the same shape and keys is paired.
    /// </summary>
    public bool DetectMoves { get; init; } = true;
}

/// <summary>
/// Entities and primitives of two maps matched by their contents. Identical items are matched first, counting
/// duplicates: if the left map has a brush twice and the right once, one of them is removed. The items left over
/// are then paired as changed if they're similar enough (see <see cref="CompareOptions.DetectChanges"/>).
/// </summary>
public sealed class MapComparison
{
    private readonly Dictionary<MapEntity, EntityMatch> _byLeft = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<MapEntity, EntityMatch> _byRight = new(ReferenceEqualityComparer.Instance);

    private MapComparison(MapDocument left, MapDocument right, List<EntityMatch> entities)
    {
        Left = left;
        Right = right;
        Entities = entities;

        foreach (var match in entities)
        {
            if (match.Left is not null) _byLeft[match.Left] = match;
            if (match.Right is not null) _byRight[match.Right] = match;
        }
    }

    public MapDocument Left { get; }
    public MapDocument Right { get; }

    /// <summary>Entities of the left map in order, followed by the ones only in the right map in their order.</summary>
    public IReadOnlyList<EntityMatch> Entities { get; }

    public bool IsIdentical => Entities.All(e => e.Kind == ChangeKind.Same);

    public EntityMatch ForLeft(MapEntity entity) => _byLeft[entity];
    public EntityMatch ForRight(MapEntity entity) => _byRight[entity];

    public static MapComparison Compare(MapDocument left, MapDocument right, CompareOptions? options = null)
    {
        options ??= CompareOptions.Default;

        // worldspawns always correspond to each other
        var leftRest = left.Entities.Where(e => !ReferenceEquals(e, left.Worldspawn)).ToList();
        var rightRest = right.Entities.Where(e => !ReferenceEquals(e, right.Worldspawn)).ToList();

        var (leftToRight, _) = Matcher.MatchExact(leftRest, rightRest, e => e.Hash);

        var unmatchedLeft = new List<MapEntity>();
        var unmatchedRight = new HashSet<MapEntity>(ReferenceEqualityComparer.Instance);
        var pairs = new Dictionary<MapEntity, MapEntity>(ReferenceEqualityComparer.Instance);

        for (int i = 0; i < leftRest.Count; i++)
        {
            if (leftToRight[i] >= 0)
                pairs[leftRest[i]] = rightRest[leftToRight[i]];
            else
                unmatchedLeft.Add(leftRest[i]);
        }

        var matchedRight = new HashSet<MapEntity>(pairs.Values, ReferenceEqualityComparer.Instance);
        var rightLeftovers = rightRest.Where(e => !matchedRight.Contains(e)).ToList();

        var changed = new Dictionary<MapEntity, MapEntity>(ReferenceEqualityComparer.Instance);

        if (options.DetectChanges)
        {
            foreach (var (l, r) in Matcher.PairEntities(unmatchedLeft, rightLeftovers, options.DetectMoves))
            {
                changed[l] = r;
                matchedRight.Add(r);
            }
        }

        if (left.Worldspawn is not null && right.Worldspawn is not null)
        {
            if (left.Worldspawn.Hash == right.Worldspawn.Hash)
                pairs[left.Worldspawn] = right.Worldspawn;
            else
                changed[left.Worldspawn] = right.Worldspawn;

            matchedRight.Add(right.Worldspawn);
        }

        var result = new List<EntityMatch>(left.Entities.Count + 16);

        foreach (var entity in left.Entities)
        {
            if (pairs.TryGetValue(entity, out var same))
            {
                result.Add(new EntityMatch(ChangeKind.Same, entity, same));
            }
            else if (changed.TryGetValue(entity, out var other))
            {
                result.Add(new EntityMatch(ChangeKind.Changed, entity, other)
                {
                    KeyChanges = CompareKeyValues(entity, other),
                    Primitives = ComparePrimitives(entity.Primitives, other.Primitives, options),
                });
            }
            else
            {
                result.Add(new EntityMatch(ChangeKind.Removed, entity, null));
            }
        }

        foreach (var entity in right.Entities)
        {
            if (!matchedRight.Contains(entity))
                result.Add(new EntityMatch(ChangeKind.Added, null, entity));
        }

        return new MapComparison(left, right, result);
    }

    /// <summary>
    /// Matches primitives by contents, then pairs the leftovers that share at least half of their faces as changed.
    /// Result is in the left order, followed by the added ones in the right order.
    /// </summary>
    public static List<PrimitiveMatch> ComparePrimitives(
        IReadOnlyList<MapPrimitive> left,
        IReadOnlyList<MapPrimitive> right,
        CompareOptions? options = null)
    {
        options ??= CompareOptions.Default;

        var (leftToRight, rightToLeft) = Matcher.MatchExact(left, right, p => p.Hash);

        var changedLeft = new Dictionary<int, int>();
        var changedRight = new HashSet<int>();

        if (options.DetectChanges)
        {
            var leftovers = Enumerable.Range(0, left.Count).Where(i => leftToRight[i] < 0).ToList();
            var rightLeftovers = Enumerable.Range(0, right.Count).Where(i => rightToLeft[i] < 0).ToList();

            foreach (var (l, r) in Matcher.PairPrimitives(left, leftovers, right, rightLeftovers))
            {
                changedLeft[l] = r;
                changedRight.Add(r);
            }

            if (options.DetectMoves)
            {
                leftovers.RemoveAll(changedLeft.ContainsKey);
                rightLeftovers.RemoveAll(changedRight.Contains);

                foreach (var (l, r) in Matcher.PairMovedPrimitives(left, leftovers, right, rightLeftovers))
                {
                    changedLeft[l] = r;
                    changedRight.Add(r);
                }
            }
        }

        var result = new List<PrimitiveMatch>(Math.Max(left.Count, right.Count));

        for (int i = 0; i < left.Count; i++)
        {
            if (leftToRight[i] >= 0)
                result.Add(new PrimitiveMatch(ChangeKind.Same, left[i], right[leftToRight[i]]));
            else if (changedLeft.TryGetValue(i, out int r))
                result.Add(new PrimitiveMatch(ChangeKind.Changed, left[i], right[r]));
            else
                result.Add(new PrimitiveMatch(ChangeKind.Removed, left[i], null));
        }

        for (int i = 0; i < right.Count; i++)
        {
            if (rightToLeft[i] < 0 && !changedRight.Contains(i))
                result.Add(new PrimitiveMatch(ChangeKind.Added, null, right[i]));
        }

        return result;
    }

    /// <summary>Keys whose values differ, in the left order followed by keys only in the right.</summary>
    public static List<KeyChange> CompareKeyValues(MapEntity left, MapEntity right)
    {
        var leftValues = ToDictionary(left);
        var rightValues = ToDictionary(right);
        var result = new List<KeyChange>();

        foreach (var (key, (name, value)) in leftValues)
        {
            if (!rightValues.TryGetValue(key, out var other))
                result.Add(new KeyChange(name, value, null));
            else if (!string.Equals(value, other.Value, StringComparison.Ordinal))
                result.Add(new KeyChange(name, value, other.Value));
        }

        foreach (var (key, (name, value)) in rightValues)
        {
            if (!leftValues.ContainsKey(key))
                result.Add(new KeyChange(name, null, value));
        }

        return result;
    }

    /// <summary>Keys ignoring case, the last value of a duplicated key; in the order the keys first appear.</summary>
    internal static OrderedDictionary<string, (string Key, string Value)> ToDictionary(MapEntity entity)
    {
        var result = new OrderedDictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

        foreach (var kv in entity.KeyValues)
        {
            if (result.TryGetValue(kv.Key, out var existing))
                result[kv.Key] = (existing.Item1, kv.Value);
            else
                result.Add(kv.Key, (kv.Key, kv.Value));
        }

        return result;
    }
}
