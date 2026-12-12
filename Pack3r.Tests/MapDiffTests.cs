using System.Text;
using Pack3r.MapDiff;

namespace Pack3r.Tests;

public static class MapDiffTests
{
    // ---------- helpers ----------

    private static string Brush(double x, double y, double z, double size = 16, string texture = "pgm/wall", int? texturedFace = null, string? otherTexture = null)
    {
        double x2 = x + size, y2 = y + size, z2 = z + size;
        (double, double, double)[][] planes =
        [
            [(x, y, z2), (x2, y, z2), (x, y2, z2)],
            [(x, y, z), (x, y2, z), (x2, y, z)],
            [(x, y, z), (x2, y, z), (x, y, z2)],
            [(x, y2, z), (x, y2, z2), (x2, y2, z)],
            [(x, y, z), (x, y, z2), (x, y2, z)],
            [(x2, y, z), (x2, y2, z), (x2, y, z2)],
        ];

        var sb = new StringBuilder("{\nbrushDef\n{\n");

        for (int i = 0; i < planes.Length; i++)
        {
            foreach (var (px, py, pz) in planes[i])
                sb.Append(FormattableString.Invariant($"( {px} {py} {pz} ) "));

            string tex = i == texturedFace ? otherTexture! : texture;
            sb.Append($"( ( 0.015625 0 0 ) ( 0 0.015625 0 ) ) {tex} 0 0 0\n");
        }

        sb.Append("}\n}");
        return sb.ToString();
    }

    private static string Patch(double x, string shader = "pgm/patch") =>
        $$"""
        {
        patchDef2
        {
        {{shader}}
        ( 3 3 0 0 0 )
        (
        ( ( {{x}} 0 0 0 0 ) ( {{x}} 0 8 0 0.5 ) ( {{x}} 0 16 0 1 ) )
        ( ( {{x}} 8 0 0.5 0 ) ( {{x}} 8 8 0.5 0.5 ) ( {{x}} 8 16 0.5 1 ) )
        ( ( {{x}} 16 0 1 0 ) ( {{x}} 16 8 1 0.5 ) ( {{x}} 16 16 1 1 ) )
        )
        }
        }
        """;

    private static string Entity(string keyValues, params string[] primitives) => keyValues.Trim() + "\n" + string.Join("\n", primitives);

    private static string Worldspawn(params string[] primitives) => Entity("\"classname\" \"worldspawn\"", primitives);

    private static string Map(params string[] entities)
    {
        var sb = new StringBuilder();

        for (int i = 0; i < entities.Length; i++)
        {
            sb.Append($"// entity {i}\n{{\n");
            int brush = 0;
            int depth = 0;

            foreach (var line in entities[i].Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line == "{" && depth++ == 0)
                    sb.Append($"// brush {brush++}\n");
                else if (line == "}")
                    depth--;

                sb.Append(line).Append('\n');
            }

            sb.Append("}\n");
        }

        return sb.ToString();
    }

    private static MapDocument Parse(string text, string path = "test.map")
        => new MapDocumentParser(new StringLineReader(text)).Parse(path);

    private static string Write(IEnumerable<OutputEntity> entities)
    {
        using var stream = new MemoryStream();
        MapWriter.Write(stream, entities);
        return Encoding.ASCII.GetString(stream.ToArray());
    }

    private static MapComparison Compare(string a, string b, CompareOptions? options = null)
        => MapComparison.Compare(Parse(a, "a.map"), Parse(b, "b.map"), options);

    private static void AssertSameContents(string expected, IEnumerable<OutputEntity> actual)
    {
        var comparison = Compare(expected, Write(actual));

        if (!comparison.IsIdentical)
        {
            var report = new StringWriter();
            DiffReport.Write(report, comparison);
            Assert.Fail(report.ToString());
        }
    }

    private const string Light1 = "\"classname\" \"light\"\n\"origin\" \"0 0 64\"\n\"light\" \"300\"";
    private const string Light2 = "\"classname\" \"light\"\n\"origin\" \"128 0 64\"\n\"light\" \"300\"\n\"_color\" \"1 0 0\"";

    // ---------- parsing ----------

    [Fact]
    public static void Should_Parse_Brushes_Patches_And_Entities()
    {
        var map = Parse(Map(Worldspawn(Brush(0, 0, 0), Patch(100)), Light1, Entity("\"classname\" \"func_door\"", Brush(0, 100, 0))));

        Assert.Equal(3, map.Entities.Count);
        Assert.Same(map.Entities[0], map.Worldspawn);
        Assert.Equal([PrimitiveKind.Brush, PrimitiveKind.Patch], map.Worldspawn!.Primitives.Select(p => p.Kind));
        Assert.Equal(6, map.Worldspawn.Primitives[0].PartHashes.Length);
        Assert.Equal(["pgm/wall"], map.Worldspawn.Primitives[0].Shaders);
        Assert.Equal(["pgm/patch"], map.Worldspawn.Primitives[1].Shaders);
        Assert.Equal((new Vec3(100, 0, 0), new Vec3(100, 16, 16)), map.Worldspawn.Primitives[1].Bounds);
        Assert.Equal((new Vec3(0, 0, 0), new Vec3(16, 16, 16)), map.Worldspawn.Primitives[0].Bounds);
        Assert.Equal("300", map.Entities[1].Get("LIGHT"));
        Assert.Single(map.Entities[2].Primitives);
    }

    [Fact]
    public static void Should_Write_Parsed_Map_As_It_Was()
    {
        string text = Map(Worldspawn(Brush(0, 0, 0), Patch(100)), Light1, Entity("\"classname\" \"func_door\"", Brush(0, 100, 0)));
        var map = Parse(text);
        Assert.Equal(text, Write(map.Entities.Select(e => OutputEntity.From(e))));
    }

    [Fact]
    public static void Should_Keep_Layer_Comments()
    {
        string text = "// entity 0\n{\n\"classname\" \"worldspawn\"\n//@$&layer stuff\n// brush 0\n" + Brush(0, 0, 0) + "\n}\n";
        var map = Parse(text);
        Assert.Equal(text, Write(map.Entities.Select(e => OutputEntity.From(e))));
    }

    [Fact]
    public static void Should_Reject_Legacy_Brush_Format()
    {
        string text = "// entity 0\n{\n\"classname\" \"worldspawn\"\n// brush 0\n{\n( 0 0 0 ) ( 1 0 0 ) ( 0 1 0 ) common/caulk 0 0 0 0.5 0.5 0 0 0\n}\n}\n";
        var ex = Assert.Throws<InvalidDataException>(() => Parse(text));
        Assert.Contains("brush primitives", ex.Message);
    }

    [Fact]
    public static void Should_Reject_Unclosed_Entity()
    {
        Assert.Throws<InvalidDataException>(() => Parse("// entity 0\n{\n\"classname\" \"worldspawn\"\n"));
    }

    // ---------- identity ----------

    [Fact]
    public static void Should_Ignore_Order_And_Numbering()
    {
        string a = Map(Worldspawn(Brush(0, 0, 0), Brush(32, 0, 0), Patch(100)), Light1, Light2);
        string b = Map(Worldspawn(Patch(100), Brush(32, 0, 0), Brush(0, 0, 0)), Light2, Light1);
        Assert.True(Compare(a, b).IsIdentical);
    }

    [Fact]
    public static void Should_Ignore_Face_And_Key_Order()
    {
        string brush = Brush(0, 0, 0);
        var lines = brush.Split('\n');
        string reversed = string.Join('\n', lines[..3].Concat(lines[3..9].Reverse()).Concat(lines[9..]));

        string a = Map(Worldspawn(brush), Light1);
        string b = Map(Worldspawn(reversed), string.Join('\n', Light1.Split('\n').Reverse()));
        Assert.True(Compare(a, b).IsIdentical);
    }

    [Fact]
    public static void Should_Compare_Numbers_By_Value_And_Shaders_Ignoring_Case()
    {
        string a = Map(Worldspawn(Brush(0, 0, 0)));
        string b = Map(Worldspawn(Brush(0, 0, 0)
            .Replace("( 16 ", "( 16.000000 ")
            .Replace("0.015625", "1.5625e-2")
            .Replace("( 0 ", "( -0 ")
            .Replace("pgm/wall", "PGM/Wall")));
        Assert.True(Compare(a, b).IsIdentical);
    }

    [Fact]
    public static void Should_Treat_Small_Float_Differences_As_Changes()
    {
        string a = Map(Worldspawn(Brush(0, 0, 0)));
        string b = Map(Worldspawn(Brush(0, 0, 0).Replace("( ( 0.015625 0 0 )", "( ( 0.0156250056 0 0 )")));
        var comparison = Compare(a, b);
        Assert.False(comparison.IsIdentical);
        Assert.Equal(ChangeKind.Changed, Assert.Single(comparison.Entities[0].Primitives).Kind);
    }

    [Fact]
    public static void Should_Compare_Values_Case_Sensitively_And_Keys_Not()
    {
        string a = Map(Worldspawn(), "\"classname\" \"light\"\n\"targetname\" \"Lamp\"");
        Assert.True(Compare(a, Map(Worldspawn(), "\"classname\" \"light\"\n\"TargetName\" \"Lamp\"")).IsIdentical);
        Assert.False(Compare(a, Map(Worldspawn(), "\"classname\" \"light\"\n\"targetname\" \"lamp\"")).IsIdentical);
    }

    [Fact]
    public static void Should_Count_Duplicates()
    {
        string a = Map(Worldspawn(Brush(0, 0, 0), Brush(0, 0, 0)), Light1, Light1);
        string b = Map(Worldspawn(Brush(0, 0, 0)), Light1);
        var comparison = Compare(a, b, new CompareOptions { DetectChanges = false });

        Assert.Equal(1, comparison.Entities[0].Primitives.Count(p => p.Kind == ChangeKind.Removed));
        Assert.Equal(1, comparison.Entities.Count(e => e.Kind == ChangeKind.Removed));
        Assert.Equal(1, comparison.Entities.Count(e => e.Kind == ChangeKind.Same && !e.Left!.IsWorldspawn));
    }

    // ---------- changes ----------

    [Fact]
    public static void Should_Pair_Brush_With_One_Face_Retextured()
    {
        var comparison = Compare(
            Map(Worldspawn(Brush(0, 0, 0), Brush(32, 0, 0))),
            Map(Worldspawn(Brush(0, 0, 0), Brush(32, 0, 0, texturedFace: 2, otherTexture: "pgm/other"))));

        var changed = Assert.Single(comparison.Entities[0].Primitives, p => p.Kind != ChangeKind.Same);
        Assert.Equal(ChangeKind.Changed, changed.Kind);
        Assert.Equal(32, changed.Left!.Bounds.Min.X);
    }

    [Fact]
    public static void Should_Pair_Fully_Retextured_Brush()
    {
        var comparison = Compare(
            Map(Worldspawn(Brush(0, 0, 0))),
            Map(Worldspawn(Brush(0, 0, 0, texture: "pgm/floor"))));

        Assert.Equal(ChangeKind.Changed, Assert.Single(comparison.Entities[0].Primitives).Kind);
    }

    [Fact]
    public static void Should_Pair_Moved_Brush_With_Nearest()
    {
        var comparison = Compare(
            Map(Worldspawn(Brush(0, 0, 0), Brush(1000, 0, 0))),
            Map(Worldspawn(Brush(8, 0, 0), Brush(1008, 0, 0))));

        var pairs = comparison.Entities[0].Primitives;
        Assert.All(pairs, p => Assert.Equal(ChangeKind.Changed, p.Kind));
        Assert.All(pairs, p => Assert.Equal(p.Left!.Bounds.Min.X + 8, p.Right!.Bounds.Min.X));

        var report = new StringWriter();
        DiffReport.Write(report, comparison);
        Assert.Contains("moved by (8 0 0)", report.ToString());
    }

    [Fact]
    public static void Should_Not_Pair_Different_Brushes()
    {
        var comparison = Compare(
            Map(Worldspawn(Brush(0, 0, 0))),
            Map(Worldspawn(Brush(500, 0, 0, size: 64, texture: "pgm/floor"))));

        Assert.Equal([ChangeKind.Removed, ChangeKind.Added], comparison.Entities[0].Primitives.Select(p => p.Kind));
    }

    [Fact]
    public static void Should_Pair_Changed_Entities()
    {
        var comparison = Compare(
            Map(Worldspawn(), Light1, "\"classname\" \"func_door\"\n\"targetname\" \"door1\"\n\"speed\" \"100\"\n" + Brush(0, 100, 0)),
            Map(Worldspawn(), Light1.Replace("300", "500"), "\"classname\" \"func_door\"\n\"targetname\" \"door1\"\n\"speed\" \"200\"\n" + Brush(0, 100, 0)));

        var changed = comparison.Entities.Where(e => e.Kind == ChangeKind.Changed).ToList();
        Assert.Equal(2, changed.Count);
        Assert.Equal(new KeyChange("light", "300", "500"), Assert.Single(changed[0].KeyChanges));
        Assert.Equal(new KeyChange("speed", "100", "200"), Assert.Single(changed[1].KeyChanges));
    }

    [Fact]
    public static void Should_Pair_Moved_Light()
    {
        var comparison = Compare(Map(Worldspawn(), Light1), Map(Worldspawn(), Light1.Replace("0 0 64", "0 0 128")));
        var change = Assert.Single(comparison.Entities, e => e.Kind != ChangeKind.Same);
        Assert.Equal(ChangeKind.Changed, change.Kind);
        Assert.Equal(new KeyChange("origin", "0 0 64", "0 0 128"), Assert.Single(change.KeyChanges));
    }

    [Fact]
    public static void Should_Not_Pair_Unrelated_Entities()
    {
        var comparison = Compare(
            Map(Worldspawn(), Light1),
            Map(Worldspawn(), "\"classname\" \"light\"\n\"origin\" \"512 0 64\"\n\"light\" \"100\""));

        Assert.Equal([ChangeKind.Same, ChangeKind.Removed, ChangeKind.Added], comparison.Entities.Select(e => e.Kind));
    }

    [Fact]
    public static void Should_Pair_Func_Group_And_Diff_Its_Brushes()
    {
        var comparison = Compare(
            Map(Worldspawn(), Entity("\"classname\" \"func_group\"", Brush(0, 0, 0), Brush(32, 0, 0), Brush(64, 0, 0))),
            Map(Worldspawn(), Entity("\"classname\" \"func_group\"", Brush(0, 0, 0), Brush(32, 0, 0), Brush(96, 96, 96, size: 8))));

        var group = Assert.Single(comparison.Entities, e => e.Kind == ChangeKind.Changed);
        Assert.Empty(group.KeyChanges);
        Assert.Equal(
            [ChangeKind.Same, ChangeKind.Same, ChangeKind.Removed, ChangeKind.Added],
            group.Primitives.Select(p => p.Kind));
    }

    // ---------- except ----------

    [Fact]
    public static void Except_Should_Keep_Only_What_Other_Map_Lacks()
    {
        string group = "\"classname\" \"func_group\"";
        string a = Map(
            Worldspawn(Brush(0, 0, 0), Brush(32, 0, 0), Brush(500, 0, 0)),
            Light1,
            Light2,
            Entity(group, Brush(0, 100, 0), Brush(32, 100, 0, texture: "pgm/new")));
        string b = Map(
            Worldspawn(Brush(0, 0, 0), Brush(32, 0, 0)),
            Light1,
            Entity(group, Brush(0, 100, 0), Brush(32, 100, 0)));

        var result = MapExcept.Except(Compare(a, b));

        AssertSameContents(
            Map(Worldspawn(Brush(500, 0, 0)), Light2, Entity(group, Brush(32, 100, 0, texture: "pgm/new"))),
            result);
    }

    [Fact]
    public static void Except_Of_Identical_Maps_Should_Be_Empty_Worldspawn()
    {
        string a = Map(Worldspawn(Brush(0, 0, 0)), Light1);
        var result = MapExcept.Except(Compare(a, a));
        AssertSameContents(Map(Worldspawn()), result);
    }

    // ---------- merge ----------

    private static MergeResult Merge(string? @base, string ours, string theirs, ConflictResolution resolve = ConflictResolution.None)
    {
        return MapMerger.Merge(
            @base is null ? null : Parse(@base, "base.map"),
            Parse(ours, "ours.map"),
            Parse(theirs, "theirs.map"),
            new MergeOptions { Resolve = resolve });
    }

    [Fact]
    public static void Merge_Should_Combine_Changes_Of_Both()
    {
        string door = "\"classname\" \"func_door\"\n\"targetname\" \"door1\"\n\"speed\" \"100\"\n";
        string @base = Map(
            Worldspawn(Brush(0, 0, 0), Brush(32, 0, 0), Brush(64, 0, 0), Brush(96, 0, 0)),
            Light1,
            door + Brush(0, 100, 0));

        // ours: adds a brush, removes one, moves one, changes the door's speed
        string ours = Map(
            Worldspawn(Brush(0, 0, 0), Brush(32, 0, 8), Brush(96, 0, 0), Brush(1000, 0, 0)),
            Light1,
            door.Replace("100", "200") + Brush(0, 100, 0));

        // theirs: retextures a brush, removes another one, changes the light, adds an entity, adds a key to the door
        string theirs = Map(
            Worldspawn(Brush(0, 0, 0, texture: "pgm/floor"), Brush(32, 0, 0), Brush(64, 0, 0)),
            Light1.Replace("300", "500"),
            door + "\"wait\" \"2\"\n" + Brush(0, 100, 0),
            Light2);

        var result = Merge(@base, ours, theirs);

        Assert.Empty(result.Conflicts);
        AssertSameContents(
            Map(
                Worldspawn(Brush(0, 0, 0, texture: "pgm/floor"), Brush(32, 0, 8), Brush(1000, 0, 0)),
                Light1.Replace("300", "500"),
                door.Replace("100", "200") + "\"wait\" \"2\"\n" + Brush(0, 100, 0),
                Light2),
            result.Entities);
    }

    [Fact]
    public static void Merge_Should_Keep_Ours_As_Is_When_Theirs_Is_Base()
    {
        string @base = Map(Worldspawn(Brush(0, 0, 0)), Light1);
        string ours = Map(Worldspawn(Brush(0, 0, 0), Brush(32, 0, 0)), Light2, Light1);
        var result = Merge(@base, ours, @base);
        Assert.Equal(ours, Write(result.Entities));
    }

    [Fact]
    public static void Merge_Should_Add_Identical_Additions_Once()
    {
        string @base = Map(Worldspawn(Brush(0, 0, 0)));
        string both = Map(Worldspawn(Brush(0, 0, 0), Brush(32, 0, 0)), Light1);
        var result = Merge(@base, both, both);
        Assert.Empty(result.Conflicts);
        AssertSameContents(both, result.Entities);
    }

    [Fact]
    public static void Merge_Should_Allow_Same_Change_On_Both_Sides()
    {
        string @base = Map(Worldspawn(Brush(0, 0, 0)), Light1);
        string changed = Map(Worldspawn(Brush(0, 0, 0, texture: "pgm/x")), Light1.Replace("300", "400"));
        var result = Merge(@base, changed, changed);
        Assert.Empty(result.Conflicts);
        AssertSameContents(changed, result.Entities);
    }

    [Fact]
    public static void Merge_Should_Conflict_On_Brush_Changed_Differently()
    {
        string @base = Map(Worldspawn(Brush(0, 0, 0), Brush(64, 0, 0)));
        string ours = Map(Worldspawn(Brush(0, 0, 0, texture: "pgm/ours"), Brush(64, 0, 0)));
        string theirs = Map(Worldspawn(Brush(0, 0, 8), Brush(64, 0, 0), Brush(500, 0, 0)));

        var result = Merge(@base, ours, theirs);

        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal(ConflictKind.Primitive, conflict.Kind);
        Assert.NotNull(conflict.OursPrimitive);
        Assert.NotNull(conflict.TheirsPrimitive);
        Assert.NotNull(conflict.BasePrimitive);

        AssertSameContents(Map(Worldspawn(Brush(0, 0, 0, texture: "pgm/ours"))), result.GetConflictMap(MergeSide.Ours));
        AssertSameContents(Map(Worldspawn(Brush(0, 0, 8))), result.GetConflictMap(MergeSide.Theirs));
        AssertSameContents(Map(Worldspawn(Brush(0, 0, 0))), result.GetConflictMap(MergeSide.Base));

        AssertSameContents(
            Map(Worldspawn(Brush(0, 0, 8), Brush(64, 0, 0), Brush(500, 0, 0))),
            Merge(@base, ours, theirs, ConflictResolution.Theirs).Entities);
        AssertSameContents(
            Map(Worldspawn(Brush(0, 0, 0, texture: "pgm/ours"), Brush(64, 0, 0), Brush(500, 0, 0))),
            Merge(@base, ours, theirs, ConflictResolution.Ours).Entities);
    }

    [Fact]
    public static void Merge_Should_Conflict_On_Both_Moving_Same_Brush()
    {
        string @base = Map(Worldspawn(Brush(0, 0, 0)));
        var result = Merge(@base, Map(Worldspawn(Brush(0, 0, 8))), Map(Worldspawn(Brush(0, 0, 16))));
        Assert.Equal(ConflictKind.Primitive, Assert.Single(result.Conflicts).Kind);
    }

    [Fact]
    public static void Merge_Should_Conflict_On_Change_And_Removal()
    {
        string @base = Map(Worldspawn(Brush(0, 0, 0)), Light1);
        string ours = Map(Worldspawn(Brush(0, 0, 0, texture: "pgm/x")), Light1.Replace("300", "400"));
        string theirs = Map(Worldspawn());

        var result = Merge(@base, ours, theirs);

        Assert.Equal([ConflictKind.Entity, ConflictKind.Primitive], result.Conflicts.Select(c => c.Kind).Order());
        AssertSameContents(Map(Worldspawn()), Merge(@base, ours, theirs, ConflictResolution.Theirs).Entities);
        AssertSameContents(ours, Merge(@base, ours, theirs, ConflictResolution.Ours).Entities);

        // the other way around
        var reverse = Merge(@base, theirs, ours);
        Assert.Equal(2, reverse.Conflicts.Count);
        AssertSameContents(ours, Merge(@base, theirs, ours, ConflictResolution.Theirs).Entities);
    }

    [Fact]
    public static void Merge_Should_Conflict_On_Key_Changed_Differently()
    {
        string @base = Map(Worldspawn(), Light1);
        var result = Merge(@base, Map(Worldspawn(), Light1.Replace("300", "400")), Map(Worldspawn(), Light1.Replace("300", "500")));

        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal(ConflictKind.KeyValue, conflict.Kind);
        Assert.Equal(("light", "300", "400", "500"), (conflict.Key, conflict.BaseValue, conflict.OursValue, conflict.TheirsValue));
    }

    [Fact]
    public static void Merge_Should_Merge_Different_Keys_Of_Worldspawn()
    {
        string @base = Map("\"classname\" \"worldspawn\"\n\"_minlight\" \"10\"\n\"gravity\" \"800\"");
        string ours = Map("\"classname\" \"worldspawn\"\n\"_minlight\" \"20\"\n\"gravity\" \"800\"");
        string theirs = Map("\"classname\" \"worldspawn\"\n\"_minlight\" \"10\"\n\"_ambient\" \"5\"");

        var result = Merge(@base, ours, theirs);

        Assert.Empty(result.Conflicts);
        AssertSameContents(Map("\"classname\" \"worldspawn\"\n\"_minlight\" \"20\"\n\"_ambient\" \"5\""), result.Entities);
    }

    [Fact]
    public static void Merge_Should_Conflict_On_Duplicate_Scriptname()
    {
        string mover = "\"classname\" \"script_mover\"\n\"scriptname\" \"mover1\"\n";
        string @base = Map(Worldspawn());
        string ours = Map(Worldspawn(), mover + Brush(0, 0, 0));
        string theirs = Map(Worldspawn(), mover + Brush(500, 0, 0));

        var result = Merge(@base, ours, theirs);

        Assert.Equal(ConflictKind.Name, Assert.Single(result.Conflicts).Kind);
        AssertSameContents(ours, Merge(@base, ours, theirs, ConflictResolution.Ours).Entities);
    }

    [Fact]
    public static void TwoWay_Merge_Should_Add_Theirs_And_Keep_Ours()
    {
        string ours = Map(Worldspawn(Brush(0, 0, 0), Brush(32, 0, 0)), Light1);
        string theirs = Map(Worldspawn(Brush(0, 0, 0), Brush(-500, 0, 0)), Light2);

        var result = Merge(null, ours, theirs);

        Assert.Empty(result.Conflicts);
        AssertSameContents(
            Map(Worldspawn(Brush(0, 0, 0), Brush(32, 0, 0), Brush(-500, 0, 0)), Light1, Light2),
            result.Entities);
    }

    [Fact]
    public static void TwoWay_Merge_Should_Conflict_On_Changed_Items()
    {
        string ours = Map(Worldspawn(Brush(0, 0, 0)), Light1);
        string theirs = Map(Worldspawn(Brush(0, 0, 0, texture: "pgm/x")), Light1.Replace("300", "400"));

        var result = Merge(null, ours, theirs);

        Assert.Equal([ConflictKind.KeyValue, ConflictKind.Primitive], result.Conflicts.Select(c => c.Kind).Order());
        Assert.False(result.IsThreeWay);
    }
}
