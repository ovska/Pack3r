using System.Diagnostics;
using System.Text;

namespace Pack3r.MapDiff;

/// <summary>
/// A .map file in brush primitives format, kept as the original lines of each entity and primitive so it can be
/// written back without changes. Items are compared by their contents (<see cref="MapEntity.Hash"/>,
/// <see cref="MapPrimitive.Hash"/>), not by their entity or brush numbers.
/// </summary>
public sealed class MapDocument
{
    public MapDocument(string path, IReadOnlyList<MapEntity> entities, IReadOnlyList<byte[]> trailer)
    {
        Path = path;
        Entities = entities;
        Trailer = trailer;
        Worldspawn = entities.FirstOrDefault(e => e.IsWorldspawn);
    }

    public string Path { get; }

    /// <summary>Entities in file order.</summary>
    public IReadOnlyList<MapEntity> Entities { get; }

    /// <summary>First entity with <c>classname worldspawn</c>, normally the first entity.</summary>
    public MapEntity? Worldspawn { get; }

    /// <summary>Comment lines after the last entity.</summary>
    public IReadOnlyList<byte[]> Trailer { get; }
}

public enum PrimitiveKind : byte
{
    Brush = 1,
    Patch = 2,
}

/// <summary>A key/value pair of an entity.</summary>
/// <param name="Raw">The line as it was in the file, <see langword="null"/> if the pair was created by a merge</param>
public sealed record MapKeyValue(string Key, string Value, byte[]? Raw, int Line)
{
    public override string ToString() => $"\"{Key}\" \"{Value}\"";
}

[DebuggerDisplay("{Description,nq}")]
public sealed class MapEntity
{
    public MapEntity(
        string path,
        int index,
        int line,
        IReadOnlyList<byte[]> prefix,
        IReadOnlyList<MapKeyValue> keyValues,
        IReadOnlyList<MapPrimitive> primitives,
        IReadOnlyList<byte[]> trailer)
    {
        Path = path;
        Index = index;
        Line = line;
        Prefix = prefix;
        KeyValues = keyValues;
        Primitives = primitives;
        Trailer = trailer;

        ClassName = Get("classname") ?? "";
        IsWorldspawn = ClassName.Equals("worldspawn", StringComparison.OrdinalIgnoreCase);
        KeyValueHash = Canonical.HashKeyValues(keyValues);
        GeometryHash = Canonical.HashUnordered('G', primitives.Select(p => p.Hash));
        Hash = Canonical.Combine('E', KeyValueHash, GeometryHash);
    }

    /// <summary>File the entity was read from.</summary>
    public string Path { get; }

    /// <summary>Position of the entity in the file, the number in its <c>// entity N</c> comment.</summary>
    public int Index { get; }

    /// <summary>1-based line number where the entity starts.</summary>
    public int Line { get; }

    /// <summary>Comment lines before the entity, other than <c>// entity N</c>.</summary>
    public IReadOnlyList<byte[]> Prefix { get; }

    /// <summary>Key/value pairs in file order.</summary>
    public IReadOnlyList<MapKeyValue> KeyValues { get; }

    /// <summary>Brushes and patches in file order.</summary>
    public IReadOnlyList<MapPrimitive> Primitives { get; }

    /// <summary>Comment lines after the last primitive.</summary>
    public IReadOnlyList<byte[]> Trailer { get; }

    public string ClassName { get; }
    public bool IsWorldspawn { get; }

    /// <summary>Hash of the key/value pairs, regardless of their order. Keys ignore case, values don't.</summary>
    public UInt128 KeyValueHash { get; }

    /// <summary>Hash of the primitives, regardless of their order.</summary>
    public UInt128 GeometryHash { get; }

    /// <summary>Hash of the key/value pairs and the primitives.</summary>
    public UInt128 Hash { get; }

    /// <summary>Value of the key (ignoring case), the last one if the key is duplicated.</summary>
    public string? Get(string key)
    {
        string? value = null;

        foreach (var kv in KeyValues)
        {
            if (kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                value = kv.Value;
        }

        return value;
    }

    /// <summary>Short description for reports, e.g. <c>light "lamp1" at (0 0 64)</c>.</summary>
    public string Description
    {
        get
        {
            var sb = new StringBuilder(ClassName.Length > 0 ? ClassName : "<no classname>");

            if (Get("targetname") is { Length: > 0 } targetname)
                sb.Append($" \"{targetname}\"");

            if (Get("scriptname") is { Length: > 0 } scriptname)
                sb.Append($" scriptname \"{scriptname}\"");

            if (Get("origin") is { Length: > 0 } origin)
                sb.Append($" at ({origin})");

            if (Primitives.Count > 0)
            {
                int brushes = Primitives.Count(p => p.Kind == PrimitiveKind.Brush);
                int patches = Primitives.Count - brushes;
                sb.Append(" with ");
                sb.Append(Plural(brushes, "brush", "brushes"));

                if (patches > 0)
                    sb.Append($", {Plural(patches, "patch", "patches")}");
            }

            return sb.ToString();
        }
    }

    internal static string Plural(int count, string one, string many) => $"{count} {(count == 1 ? one : many)}";
}

[DebuggerDisplay("{Description,nq}")]
public sealed class MapPrimitive
{
    private string[]? _shaders;
    private (Vec3 min, Vec3 max)? _bounds;
    private UInt128? _shapeHash;

    public MapPrimitive(
        PrimitiveKind kind,
        int line,
        IReadOnlyList<byte[]> prefix,
        IReadOnlyList<byte[]> lines,
        UInt128[] partHashes,
        UInt128[] geometryHashes,
        string[] partShaders)
    {
        GeometryHashes = geometryHashes;
        Kind = kind;
        Line = line;
        Prefix = prefix;
        Lines = lines;
        PartHashes = partHashes;
        PartShaders = partShaders;
        Hash = kind == PrimitiveKind.Brush
            ? Canonical.HashUnordered('B', partHashes)
            : Canonical.HashOrdered('P', partHashes);
    }

    public PrimitiveKind Kind { get; }

    /// <summary>1-based line number where the primitive starts.</summary>
    public int Line { get; }

    /// <summary>Comment lines before the primitive, other than <c>// brush N</c>.</summary>
    public IReadOnlyList<byte[]> Prefix { get; }

    /// <summary>The primitive's lines as they were in the file, from the opening brace to the closing one.</summary>
    public IReadOnlyList<byte[]> Lines { get; }

    /// <summary>
    /// Hashes of the brush's faces, or the lines of a patch (shader, size and control point rows), in file order.
    /// </summary>
    public UInt128[] PartHashes { get; }

    /// <summary>
    /// Hashes of the plane points of each face of a brush, or the control point rows of a patch: the shape without
    /// textures, used to recognize a primitive that was modified.
    /// </summary>
    public UInt128[] GeometryHashes { get; }

    /// <summary>Shader of each face of a brush (same order as <see cref="PartHashes"/>), or the patch's shader.</summary>
    public string[] PartShaders { get; }

    /// <summary>Hash of the faces regardless of their order for brushes, the lines in order for patches.</summary>
    public UInt128 Hash { get; }

    /// <summary>Distinct shaders of the primitive.</summary>
    public string[] Shaders => _shaders ??= PartShaders.Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>
    /// Approximate bounds: the brush's plane points or the patch's control points, which are on or near the
    /// primitive in maps saved by NetRadiant.
    /// </summary>
    public (Vec3 Min, Vec3 Max) Bounds => _bounds ??= Canonical.GetBounds(this);

    /// <summary>
    /// Hash of the shape and the shaders relative to the bounds, the same for a primitive that was only moved,
    /// see <see cref="Canonical.GetShapeHash"/>.
    /// </summary>
    public UInt128 ShapeHash => _shapeHash ??= Canonical.GetShapeHash(this);

    public string Description
    {
        get
        {
            var (min, max) = Bounds;
            string kind = Kind == PrimitiveKind.Brush ? "brush" : "patch";
            string shaders = Shaders.Length switch
            {
                0 => "",
                <= 3 => $" [{string.Join(", ", Shaders)}]",
                _ => $" [{string.Join(", ", Shaders.Take(3))}, +{Shaders.Length - 3}]",
            };
            return $"{kind} ({min})-({max}){shaders}";
        }
    }
}

public readonly record struct Vec3(double X, double Y, double Z)
{
    public override string ToString() => FormattableString.Invariant($"{X:0.##} {Y:0.##} {Z:0.##}");
}
