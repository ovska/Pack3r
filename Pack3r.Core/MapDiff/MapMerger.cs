namespace Pack3r.MapDiff;

public enum ConflictResolution
{
    /// <summary>Conflicts prevent the merge.</summary>
    None,

    /// <summary>Conflicts are resolved by taking our version.</summary>
    Ours,

    /// <summary>Conflicts are resolved by taking their version.</summary>
    Theirs,
}

public enum ConflictKind
{
    /// <summary>An entity changed on one side and removed on the other.</summary>
    Entity,

    /// <summary>A key of an entity changed differently on both sides.</summary>
    KeyValue,

    /// <summary>A brush or patch changed differently on both sides, or changed on one side and removed on the other.</summary>
    Primitive,

    /// <summary>An entity added by them has the same <c>scriptname</c> as another entity.</summary>
    Name,
}

public enum MergeSide { Base, Ours, Theirs }

public sealed class MergeConflict
{
    public required ConflictKind Kind { get; init; }
    public required string Message { get; init; }

    /// <summary>The entity on each side, or the entity owning the conflicting key or primitive.</summary>
    public MapEntity? BaseEntity { get; init; }
    public MapEntity? OursEntity { get; init; }
    public MapEntity? TheirsEntity { get; init; }

    public MapPrimitive? BasePrimitive { get; init; }
    public MapPrimitive? OursPrimitive { get; init; }
    public MapPrimitive? TheirsPrimitive { get; init; }

    public string? Key { get; init; }
    public string? BaseValue { get; init; }
    public string? OursValue { get; init; }
    public string? TheirsValue { get; init; }

    public MapEntity? Entity(MergeSide side) => side switch
    {
        MergeSide.Base => BaseEntity,
        MergeSide.Ours => OursEntity,
        _ => TheirsEntity,
    };

    public MapPrimitive? Primitive(MergeSide side) => side switch
    {
        MergeSide.Base => BasePrimitive,
        MergeSide.Ours => OursPrimitive,
        _ => TheirsPrimitive,
    };
}

/// <summary>Changes of one side, counted relative to the base (or to ours in a two-way merge).</summary>
public sealed class MergeStats
{
    public int EntitiesAdded { get; internal set; }
    public int EntitiesRemoved { get; internal set; }
    public int EntitiesChanged { get; internal set; }
    public int PrimitivesAdded { get; internal set; }
    public int PrimitivesRemoved { get; internal set; }
    public int PrimitivesChanged { get; internal set; }

    public override string ToString() =>
        $"entities +{EntitiesAdded} -{EntitiesRemoved} ~{EntitiesChanged}, " +
        $"brushes/patches +{PrimitivesAdded} -{PrimitivesRemoved} ~{PrimitivesChanged}";
}

public sealed class MergeResult
{
    public required IReadOnlyList<OutputEntity> Entities { get; init; }
    public required IReadOnlyList<MergeConflict> Conflicts { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }

    /// <summary>Changes taken from their map.</summary>
    public required MergeStats Theirs { get; init; }

    public bool IsThreeWay { get; init; }
    public bool HasConflicts => Conflicts.Count > 0;

    /// <summary>
    /// The conflicting items of one side as a map, for reviewing them in the editor. Conflicting brushes of the
    /// worldspawn are in the worldspawn, other primitives in a copy of their entity that has only them.
    /// Conflicting keys of the worldspawn can't be shown in a map.
    /// </summary>
    public List<OutputEntity> GetConflictMap(MergeSide side)
    {
        var worldspawn = new List<MapPrimitive>();
        var entities = new List<OutputEntity>();
        var partial = new Dictionary<MapEntity, List<MapPrimitive>>(ReferenceEqualityComparer.Instance);
        var whole = new HashSet<MapEntity>(ReferenceEqualityComparer.Instance);

        foreach (var conflict in Conflicts)
        {
            var entity = conflict.Entity(side);

            if (entity is null)
                continue;

            if (conflict.Kind == ConflictKind.Primitive)
            {
                if (conflict.Primitive(side) is not { } primitive)
                    continue;

                if (entity.IsWorldspawn)
                {
                    worldspawn.Add(primitive);
                }
                else
                {
                    if (!partial.TryGetValue(entity, out var list))
                        partial[entity] = list = [];

                    list.Add(primitive);
                }
            }
            else if (!entity.IsWorldspawn && whole.Add(entity))
            {
                entities.Add(OutputEntity.From(entity));
            }
        }

        foreach (var (entity, primitives) in partial)
        {
            if (!whole.Contains(entity))
                entities.Add(OutputEntity.From(entity, primitives));
        }

        entities.Insert(0, new OutputEntity
        {
            KeyValues = [new MapKeyValue("classname", "worldspawn", null, 0)],
            Primitives = worldspawn,
        });

        return entities;
    }
}

/// <summary>
/// Merges two maps edited from the same base map. Changes made on only one side are taken as is: additions,
/// removals and modifications of entities, keys and brushes. A conflict is an item changed differently on both
/// sides, or changed on one side and removed on the other.
/// <para/>
/// Without a base, our map is used as the base and only their additions are merged: items missing from their map
/// are kept, and items they changed are conflicts.
/// </summary>
public sealed class MapMerger
{
    private readonly bool _twoWay;
    private readonly MergeOptions _options;
    private readonly List<MergeConflict> _conflicts = [];
    private readonly List<string> _warnings = [];
    private readonly MergeStats _stats = new();
    private CompareOptions _compare = CompareOptions.Default;

    private MapMerger(bool twoWay, MergeOptions options)
    {
        _twoWay = twoWay;
        _options = options;
    }

    public static MergeResult Merge(MapDocument? @base, MapDocument ours, MapDocument theirs, MergeOptions? options = null)
    {
        return new MapMerger(@base is null, options ?? new MergeOptions()).Run(@base ?? ours, ours, theirs);
    }

    private MergeResult Run(MapDocument @base, MapDocument ours, MapDocument theirs)
    {
        // without a base, a brush that looks moved is more likely another one of the same shape added by both
        var compareOptions = _twoWay
            ? new CompareOptions { DetectChanges = _options.Compare.DetectChanges, DetectMoves = false }
            : _options.Compare;
        _compare = compareOptions;
        var oursCmp = MapComparison.Compare(@base, ours, compareOptions);
        var theirsCmp = MapComparison.Compare(@base, theirs, compareOptions);

        var output = new List<OutputEntity>();
        var theirsAdded = new List<(OutputEntity output, MapEntity source)>();
        var oursAdded = new List<MapEntity>();

        foreach (var entity in ours.Entities)
        {
            var oursMatch = oursCmp.ForRight(entity);

            if (oursMatch.Kind == ChangeKind.Added)
            {
                oursAdded.Add(entity);
                output.Add(OutputEntity.From(entity));
                continue;
            }

            var theirsMatch = theirsCmp.ForLeft(oursMatch.Left!);

            if (MergeEntity(oursMatch, theirsMatch) is { } merged)
                output.Add(merged);
        }

        // base entities removed by us
        foreach (var match in oursCmp.Entities)
        {
            if (match.Kind != ChangeKind.Removed)
                continue;

            var theirsMatch = theirsCmp.ForLeft(match.Left!);

            if (theirsMatch.Kind != ChangeKind.Changed)
                continue;

            Conflict(new MergeConflict
            {
                Kind = ConflictKind.Entity,
                Message = $"{match.Left!.Description} was removed in ours but changed in theirs",
                BaseEntity = match.Left,
                TheirsEntity = theirsMatch.Right,
            });

            if (_options.Resolve == ConflictResolution.Theirs)
                output.Add(OutputEntity.From(theirsMatch.Right!));
        }

        // their additions, except the ones we added identically
        var oursAddedHashes = oursAdded.CountBy(e => e.Hash).ToDictionary();

        foreach (var match in theirsCmp.Entities)
        {
            if (match.Kind != ChangeKind.Added)
                continue;

            var entity = match.Right!;

            if (oursAddedHashes.TryGetValue(entity.Hash, out int count) && count > 0)
            {
                oursAddedHashes[entity.Hash] = count - 1;
                continue;
            }

            _stats.EntitiesAdded++;
            var added = OutputEntity.From(entity);
            theirsAdded.Add((added, entity));
            output.Add(added);
        }

        CheckNames(output, theirsAdded, oursAdded);

        return new MergeResult
        {
            Entities = output,
            Conflicts = _conflicts,
            Warnings = _warnings,
            Theirs = _stats,
            IsThreeWay = !_twoWay,
        };
    }

    private OutputEntity? MergeEntity(EntityMatch oursMatch, EntityMatch theirsMatch)
    {
        var ours = oursMatch.Right!;

        switch (theirsMatch.Kind)
        {
            case ChangeKind.Same:
                return OutputEntity.From(ours);

            case ChangeKind.Removed:
                if (_twoWay)
                    return OutputEntity.From(ours);

                if (oursMatch.Kind == ChangeKind.Same)
                {
                    _stats.EntitiesRemoved++;
                    return null;
                }

                Conflict(new MergeConflict
                {
                    Kind = ConflictKind.Entity,
                    Message = $"{ours.Description} was changed in ours but removed in theirs",
                    BaseEntity = oursMatch.Left,
                    OursEntity = ours,
                });

                return _options.Resolve == ConflictResolution.Theirs ? null : OutputEntity.From(ours);

            default: // changed in theirs
                var theirs = theirsMatch.Right!;

                if (theirs.Hash == ours.Hash)
                    return OutputEntity.From(ours);

                _stats.EntitiesChanged++;

                if (oursMatch.Kind == ChangeKind.Same && !_twoWay)
                    return OutputEntity.From(theirs);

                return MergeChangedEntity(oursMatch, theirsMatch);
        }
    }

    /// <summary>Merges an entity changed in both, key by key and primitive by primitive.</summary>
    private OutputEntity MergeChangedEntity(EntityMatch oursMatch, EntityMatch theirsMatch)
    {
        var @base = oursMatch.Left!;
        var ours = oursMatch.Right!;
        var theirs = theirsMatch.Right!;

        return new OutputEntity
        {
            Prefix = ours.Prefix,
            KeyValues = MergeKeyValues(@base, ours, theirs),
            Primitives = MergePrimitives(@base, ours, theirs, PrimitiveMatches(oursMatch), PrimitiveMatches(theirsMatch)),
            Trailer = ours.Trailer,
        };
    }

    private List<MapKeyValue> MergeKeyValues(MapEntity @base, MapEntity ours, MapEntity theirs)
    {
        var baseValues = MapComparison.ToDictionary(@base);
        var oursValues = MapComparison.ToDictionary(ours);
        var theirsValues = MapComparison.ToDictionary(theirs);

        var result = new List<MapKeyValue>();
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var kv in ours.KeyValues)
        {
            if (!written.Add(kv.Key))
                continue;

            string? value = Resolve(kv.Key);

            if (value is not null)
                result.Add(string.Equals(value, kv.Value, StringComparison.Ordinal) ? kv : kv with { Value = value, Raw = null });
        }

        foreach (var kv in theirs.KeyValues)
        {
            if (!written.Add(kv.Key))
                continue;

            string? value = Resolve(kv.Key);

            if (value is not null)
                result.Add(string.Equals(value, kv.Value, StringComparison.Ordinal) ? kv : kv with { Value = value, Raw = null });
        }

        return result;

        string? Resolve(string key)
        {
            string? b = baseValues.TryGetValue(key, out var bv) ? bv.Value : null;
            string? o = oursValues.TryGetValue(key, out var ov) ? ov.Value : null;
            string? t = theirsValues.TryGetValue(key, out var tv) ? tv.Value : null;

            if (o == t)
                return o;

            if (_twoWay)
            {
                if (t is null) return o; // not added by them
                if (o is null) return t; // added by them
            }
            else
            {
                if (o == b) return t;
                if (t == b) return o;
            }

            Conflict(new MergeConflict
            {
                Kind = ConflictKind.KeyValue,
                Message = $"{ours.Description}: key \"{key}\" is {Quote(o)} in ours and {Quote(t)} in theirs" +
                    (_twoWay ? "" : $" (base: {Quote(b)})"),
                BaseEntity = _twoWay ? null : @base,
                OursEntity = ours,
                TheirsEntity = theirs,
                Key = key,
                BaseValue = b,
                OursValue = o,
                TheirsValue = t,
            });

            return _options.Resolve == ConflictResolution.Theirs ? t : o;
        }

        static string Quote(string? value) => value is null ? "missing" : $"\"{value}\"";
    }

    private List<MapPrimitive> MergePrimitives(
        MapEntity @base,
        MapEntity ours,
        MapEntity theirs,
        IReadOnlyList<PrimitiveMatch> oursMatches,
        IReadOnlyList<PrimitiveMatch> theirsMatches)
    {
        var theirsByBase = new Dictionary<MapPrimitive, PrimitiveMatch>(ReferenceEqualityComparer.Instance);

        foreach (var match in theirsMatches)
        {
            if (match.Left is not null)
                theirsByBase[match.Left] = match;
        }

        var result = new List<MapPrimitive>(ours.Primitives.Count);
        var oursAdded = new List<MapPrimitive>();

        foreach (var match in oursMatches)
        {
            if (match.Kind == ChangeKind.Added)
            {
                oursAdded.Add(match.Right!);
                result.Add(match.Right!);
                continue;
            }

            var theirsMatch = theirsByBase[match.Left!];
            var oursPrimitive = match.Right;
            var theirsPrimitive = theirsMatch.Right;

            if (match.Kind == ChangeKind.Removed)
            {
                if (theirsMatch.Kind == ChangeKind.Changed)
                {
                    PrimitiveConflict("removed in ours but changed in theirs", match.Left, null, theirsPrimitive);

                    if (_options.Resolve == ConflictResolution.Theirs)
                        result.Add(theirsPrimitive!);
                }

                continue;
            }

            switch (theirsMatch.Kind)
            {
                case ChangeKind.Same:
                    result.Add(oursPrimitive!);
                    break;

                case ChangeKind.Removed:
                    if (_twoWay)
                    {
                        result.Add(oursPrimitive!);
                    }
                    else if (match.Kind == ChangeKind.Same)
                    {
                        _stats.PrimitivesRemoved++;
                    }
                    else
                    {
                        PrimitiveConflict("changed in ours but removed in theirs", match.Left, oursPrimitive, null);

                        if (_options.Resolve != ConflictResolution.Theirs)
                            result.Add(oursPrimitive!);
                    }
                    break;

                default: // changed in theirs
                    if (theirsPrimitive!.Hash == oursPrimitive!.Hash)
                    {
                        result.Add(oursPrimitive);
                    }
                    else if (match.Kind == ChangeKind.Same && !_twoWay)
                    {
                        _stats.PrimitivesChanged++;
                        result.Add(theirsPrimitive);
                    }
                    else
                    {
                        PrimitiveConflict(
                            _twoWay ? "differs in ours and theirs" : "changed differently in ours and theirs",
                            _twoWay ? null : match.Left,
                            oursPrimitive,
                            theirsPrimitive);

                        result.Add(_options.Resolve == ConflictResolution.Theirs ? theirsPrimitive : oursPrimitive);
                    }
                    break;
            }
        }

        var oursAddedHashes = oursAdded.CountBy(p => p.Hash).ToDictionary();

        foreach (var match in theirsMatches)
        {
            if (match.Kind != ChangeKind.Added)
                continue;

            if (oursAddedHashes.TryGetValue(match.Right!.Hash, out int count) && count > 0)
            {
                oursAddedHashes[match.Right.Hash] = count - 1;
                continue;
            }

            _stats.PrimitivesAdded++;
            result.Add(match.Right);
        }

        return result;

        void PrimitiveConflict(string what, MapPrimitive? basePrimitive, MapPrimitive? oursPrimitive, MapPrimitive? theirsPrimitive)
        {
            var any = oursPrimitive ?? theirsPrimitive ?? basePrimitive!;
            string owner = ours.IsWorldspawn ? "" : $" of {ours.Description}";

            Conflict(new MergeConflict
            {
                Kind = ConflictKind.Primitive,
                Message = $"{any.Description}{owner} {what} (ours line {oursPrimitive?.Line.ToString() ?? "-"}, " +
                    $"theirs line {theirsPrimitive?.Line.ToString() ?? "-"})",
                BaseEntity = _twoWay ? null : @base,
                OursEntity = ours,
                TheirsEntity = theirs,
                BasePrimitive = basePrimitive,
                OursPrimitive = oursPrimitive,
                TheirsPrimitive = theirsPrimitive,
            });
        }
    }

    /// <summary>
    /// A <c>scriptname</c> must be unique for the mapscript to work, so an entity of theirs that uses an existing
    /// one is a conflict. Their new entities using a <c>targetname</c> that we also added is a warning.
    /// </summary>
    private void CheckNames(List<OutputEntity> output, List<(OutputEntity output, MapEntity source)> theirsAdded, List<MapEntity> oursAdded)
    {
        if (theirsAdded.Count == 0)
            return;

        var addedSet = new HashSet<OutputEntity>(theirsAdded.Select(x => x.output), ReferenceEqualityComparer.Instance);
        var scriptnames = new Dictionary<string, OutputEntity>(StringComparer.Ordinal);

        foreach (var entity in output)
        {
            if (!addedSet.Contains(entity) && Get(entity, "scriptname") is { Length: > 0 } name)
                scriptnames.TryAdd(name, entity);
        }

        var oursTargetnames = oursAdded
            .Select(e => e.Get("targetname"))
            .Where(n => !string.IsNullOrEmpty(n))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var (added, source) in theirsAdded)
        {
            if (source.Get("scriptname") is { Length: > 0 } scriptname && scriptnames.ContainsKey(scriptname))
            {
                Conflict(new MergeConflict
                {
                    Kind = ConflictKind.Name,
                    Message = $"{source.Description} added in theirs (line {source.Line}) uses scriptname \"{scriptname}\" that is already in use",
                    TheirsEntity = source,
                });

                if (_options.Resolve != ConflictResolution.Theirs)
                    output.Remove(added);
            }

            if (source.Get("targetname") is { Length: > 0 } targetname && oursTargetnames.Contains(targetname))
            {
                _warnings.Add($"{source.Description} added in theirs (line {source.Line}) uses targetname \"{targetname}\" that was also added in ours");
            }
        }

        static string? Get(OutputEntity entity, string key) => entity.KeyValues
            .LastOrDefault(kv => kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase))?.Value;
    }

    private IReadOnlyList<PrimitiveMatch> PrimitiveMatches(EntityMatch match)
    {
        return match.Kind == ChangeKind.Changed
            ? match.Primitives
            : MapComparison.ComparePrimitives(match.Left!.Primitives, match.Right!.Primitives, _compare);
    }

    private void Conflict(MergeConflict conflict) => _conflicts.Add(conflict);
}

public sealed class MergeOptions
{
    public ConflictResolution Resolve { get; init; } = ConflictResolution.None;
    public CompareOptions Compare { get; init; } = CompareOptions.Default;
}
