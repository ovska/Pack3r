namespace Pack3r.MapDiff;

public static class MapExcept
{
    /// <summary>
    /// What the left map has that the right map doesn't: brushes and entities that were removed or changed, in their
    /// left version. A changed entity is included whole if its keys changed, otherwise with only the primitives that
    /// differ (e.g. the modified brushes of a func_group). The worldspawn is always first, with only the brushes that
    /// differ.
    /// </summary>
    public static List<OutputEntity> Except(MapComparison comparison)
    {
        var result = new List<OutputEntity>();

        foreach (var match in comparison.Entities)
        {
            if (match.Left is not { } entity)
                continue;

            if (entity.IsWorldspawn && ReferenceEquals(entity, comparison.Left.Worldspawn))
            {
                result.Insert(0, OutputEntity.From(entity, match.Kind switch
                {
                    ChangeKind.Same => [],
                    ChangeKind.Changed => LeftOnly(match),
                    _ => entity.Primitives,
                }));
                continue;
            }

            switch (match.Kind)
            {
                case ChangeKind.Removed:
                    result.Add(OutputEntity.From(entity));
                    break;
                case ChangeKind.Changed when match.KeyChanges.Count > 0:
                    result.Add(OutputEntity.From(entity));
                    break;
                case ChangeKind.Changed:
                    var primitives = LeftOnly(match);

                    if (primitives.Count > 0)
                        result.Add(OutputEntity.From(entity, primitives));
                    break;
            }
        }

        if (result.Count == 0 || !result[0].IsWorldspawn)
            result.Insert(0, new OutputEntity { KeyValues = [new MapKeyValue("classname", "worldspawn", null, 0)] });

        return result;
    }

    private static List<MapPrimitive> LeftOnly(EntityMatch match) => match.Primitives
        .Where(p => p.Kind is ChangeKind.Removed or ChangeKind.Changed)
        .Select(p => p.Left!)
        .ToList();
}
