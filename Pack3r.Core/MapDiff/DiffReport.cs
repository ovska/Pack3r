namespace Pack3r.MapDiff;

/// <summary>Counts of a comparison. Primitives are counted in the worldspawn and in changed entities.</summary>
public sealed record DiffSummary(
    int EntitiesAdded,
    int EntitiesRemoved,
    int EntitiesChanged,
    int KeysChanged,
    int PrimitivesAdded,
    int PrimitivesRemoved,
    int PrimitivesChanged)
{
    public static DiffSummary From(MapComparison comparison)
    {
        int ea = 0, er = 0, ec = 0, kc = 0, pa = 0, pr = 0, pc = 0;

        foreach (var match in comparison.Entities)
        {
            bool worldspawn = (match.Left ?? match.Right)!.IsWorldspawn;

            switch (match.Kind)
            {
                case ChangeKind.Added when !worldspawn: ea++; break;
                case ChangeKind.Removed when !worldspawn: er++; break;
                case ChangeKind.Changed:
                    if (!worldspawn) ec++;
                    kc += match.KeyChanges.Count;

                    foreach (var p in match.Primitives)
                    {
                        if (p.Kind == ChangeKind.Added) pa++;
                        else if (p.Kind == ChangeKind.Removed) pr++;
                        else if (p.Kind == ChangeKind.Changed) pc++;
                    }
                    break;
            }
        }

        return new DiffSummary(ea, er, ec, kc, pa, pr, pc);
    }

    public override string ToString() =>
        $"entities +{EntitiesAdded} -{EntitiesRemoved} ~{EntitiesChanged}, keys ~{KeysChanged}, " +
        $"brushes/patches +{PrimitivesAdded} -{PrimitivesRemoved} ~{PrimitivesChanged}";
}

/// <summary>
/// Writes a comparison as text. <c>+</c> is only in the right (new) map, <c>-</c> only in the left (old) map,
/// <c>~</c> changed. Line numbers are prefixed with <c>a:</c> for the left map and <c>b:</c> for the right.
/// </summary>
public static class DiffReport
{
    public static void Write(TextWriter writer, MapComparison comparison, bool summaryOnly = false)
    {
        writer.WriteLine($"a: {comparison.Left.Path}");
        writer.WriteLine($"b: {comparison.Right.Path}");

        if (comparison.IsIdentical)
        {
            writer.WriteLine();
            writer.WriteLine("The maps are identical.");
            return;
        }

        if (!summaryOnly)
        {
            foreach (var match in comparison.Entities.OrderByDescending(m => (m.Left ?? m.Right)!.IsWorldspawn))
            {
                if (match.Kind == ChangeKind.Same)
                    continue;

                writer.WriteLine();
                WriteEntity(writer, match);
            }
        }

        writer.WriteLine();
        writer.WriteLine($"Summary: {DiffSummary.From(comparison)}");
    }

    private static void WriteEntity(TextWriter writer, EntityMatch match)
    {
        switch (match.Kind)
        {
            case ChangeKind.Added:
                writer.WriteLine($"+ {match.Right!.Description} (b:{match.Right.Line})");
                return;
            case ChangeKind.Removed:
                writer.WriteLine($"- {match.Left!.Description} (a:{match.Left.Line})");
                return;
        }

        var left = match.Left!;
        var right = match.Right!;
        writer.WriteLine($"~ {right.Description} (a:{left.Line} -> b:{right.Line})");

        foreach (var change in match.KeyChanges)
        {
            if (change.Old is null)
                writer.WriteLine($"    + \"{change.Key}\" \"{change.New}\"");
            else if (change.New is null)
                writer.WriteLine($"    - \"{change.Key}\" \"{change.Old}\"");
            else
                writer.WriteLine($"    ~ \"{change.Key}\" \"{change.Old}\" -> \"{change.New}\"");
        }

        foreach (var primitive in match.Primitives)
        {
            switch (primitive.Kind)
            {
                case ChangeKind.Added:
                    writer.WriteLine($"    + {primitive.Right!.Description} (b:{primitive.Right.Line})");
                    break;
                case ChangeKind.Removed:
                    writer.WriteLine($"    - {primitive.Left!.Description} (a:{primitive.Left.Line})");
                    break;
                case ChangeKind.Changed:
                    writer.WriteLine($"    ~ {primitive.Right!.Description} (a:{primitive.Left!.Line} -> b:{primitive.Right.Line}){Details(primitive.Left, primitive.Right)}");
                    break;
            }
        }
    }

    /// <summary>How a changed primitive differs, e.g. <c>: 2 of 6 faces, shaders a -> b</c>.</summary>
    private static string Details(MapPrimitive left, MapPrimitive right)
    {
        if (left.ShapeHash == right.ShapeHash && left.Bounds.Min != right.Bounds.Min)
        {
            var (a, b) = (left.Bounds.Min, right.Bounds.Min);
            return $": moved by ({new Vec3(b.X - a.X, b.Y - a.Y, b.Z - a.Z)})";
        }

        string unit = left.Kind == PrimitiveKind.Brush ? "faces" : "lines";
        var (leftToRight, _) = Matcher.MatchExact(left.PartHashes, right.PartHashes, h => h);
        int total = Math.Max(left.PartHashes.Length, right.PartHashes.Length);
        int different = total - leftToRight.Count(i => i >= 0);
        string result = $": {different} of {total} {unit} differ";

        var removed = left.Shaders.Except(right.Shaders, StringComparer.OrdinalIgnoreCase).ToList();
        var added = right.Shaders.Except(left.Shaders, StringComparer.OrdinalIgnoreCase).ToList();

        if (removed.Count > 0 || added.Count > 0)
            result += $", shaders {string.Join(", ", removed)} -> {string.Join(", ", added)}";

        if (left.GeometryHashes.Order().SequenceEqual(right.GeometryHashes.Order()))
            result += ", same shape";

        return result;
    }
}
