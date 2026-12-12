using System.Diagnostics;
using DotMake.CommandLine;
using Pack3r.MapDiff;

namespace Pack3r.Console;

/// <summary>Root of the map tools, run instead of <see cref="RootCommand"/> when the first argument is one of them.</summary>
[CliCommand(
    Description = "Tools to compare and merge .map files by their contents",
    NameCasingConvention = CliNameCasingConvention.LowerCase,
    ShortFormAutoGenerate = false)]
public class MapToolsCommand
{
    public static bool IsCommand(string arg) => arg is "diff" or "except" or "merge";
}

[CliCommand(
    Name = "diff",
    Parent = typeof(MapToolsCommand),
    Description = "Compare two .map files by contents: lists added, removed and changed entities and brushes, regardless of their numbers. Exit code is 0 if the maps are identical and 1 if they differ",
    NameCasingConvention = CliNameCasingConvention.LowerCase,
    ShortFormAutoGenerate = false)]
public class DiffCommand
{
    [CliArgument(Description = "The old map", ValidationRules = CliValidationRules.ExistingFile)]
    public FileInfo A { get; set; } = null!;

    [CliArgument(Description = "The new map", ValidationRules = CliValidationRules.ExistingFile)]
    public FileInfo B { get; set; } = null!;

    [CliOption(Description = "Print only the counts of changes", Aliases = ["-s"])]
    public bool Summary { get; set; }

    [CliOption(Description = "Don't recognize modified items, list them as removed and added")]
    public bool NoPair { get; set; }

    public int Run()
    {
        return MapCommand.Run(() =>
        {
            var comparison = MapComparison.Compare(
                MapCommand.Parse(A),
                MapCommand.Parse(B),
                new CompareOptions { DetectChanges = !NoPair });

            DiffReport.Write(System.Console.Out, comparison, Summary);
            return comparison.IsIdentical ? 0 : 1;
        });
    }
}

[CliCommand(
    Name = "except",
    Parent = typeof(MapToolsCommand),
    Description = "Write what the first map has that the second doesn't (added and changed brushes and entities) as a new map, e.g. to import as a prefab",
    NameCasingConvention = CliNameCasingConvention.LowerCase,
    ShortFormAutoGenerate = false)]
public class ExceptCommand
{
    [CliArgument(Description = "The map to take brushes and entities from", ValidationRules = CliValidationRules.ExistingFile)]
    public FileInfo A { get; set; } = null!;

    [CliArgument(Description = "The map whose brushes and entities are left out", ValidationRules = CliValidationRules.ExistingFile)]
    public FileInfo B { get; set; } = null!;

    [CliOption(Description = "Path of the .map to write", Aliases = ["-o"], ValidationRules = CliValidationRules.LegalPath)]
    public required FileInfo Output { get; set; }

    [CliOption(Description = "Overwrite the output file if it exists", Aliases = ["-f"])]
    public bool Force { get; set; }

    [CliOption(Description = "Don't recognize modified items: a changed func_group is written whole instead of only its changed brushes")]
    public bool NoPair { get; set; }

    public int Run()
    {
        return MapCommand.Run(() =>
        {
            MapCommand.CheckOutput(Output, Force, A, B);

            var comparison = MapComparison.Compare(
                MapCommand.Parse(A),
                MapCommand.Parse(B),
                new CompareOptions { DetectChanges = !NoPair });

            var entities = MapExcept.Except(comparison);
            MapWriter.WriteFile(Output.FullName, entities, MapWriter.DetectNewline(A.FullName));

            int primitives = entities.Sum(e => e.Primitives.Count);
            System.Console.WriteLine($"Wrote {entities.Count - 1} entities and {primitives} brushes/patches to '{Output.FullName}'");
            return 0;
        });
    }
}

[CliCommand(
    Name = "merge",
    Parent = typeof(MapToolsCommand),
    Description = "Merge the changes of two maps. With --base (the map both were copied from), additions, removals and modifications of both are merged. Without it, only their additions are added to ours. On conflicts nothing is written unless --resolve is given, and the conflicting items of each side are written next to the output for review",
    NameCasingConvention = CliNameCasingConvention.LowerCase,
    ShortFormAutoGenerate = false)]
public class MergeCommand
{
    [CliArgument(Description = "Our map, its order and formatting are kept", ValidationRules = CliValidationRules.ExistingFile)]
    public FileInfo Ours { get; set; } = null!;

    [CliArgument(Description = "Their map, whose changes are merged into ours", ValidationRules = CliValidationRules.ExistingFile)]
    public FileInfo Theirs { get; set; } = null!;

    [CliOption(Description = "The map both maps were copied from", Aliases = ["-b"], Required = false, ValidationRules = CliValidationRules.ExistingFile)]
    public FileInfo? Base { get; set; }

    [CliOption(Description = "Path of the merged .map to write", Aliases = ["-o"], ValidationRules = CliValidationRules.LegalPath)]
    public required FileInfo Output { get; set; }

    [CliOption(Description = "Overwrite the output files if they exist", Aliases = ["-f"])]
    public bool Force { get; set; }

    [CliOption(Description = "Write the merge even if there are conflicts, taking our or their version of each", Required = false)]
    public ConflictResolution Resolve { get; set; } = ConflictResolution.None;

    public int Run()
    {
        return MapCommand.Run(() =>
        {
            FileInfo[] inputs = Base is null ? [Ours, Theirs] : [Ours, Theirs, Base];
            MapCommand.CheckOutput(Output, Force, inputs);

            var timer = Stopwatch.StartNew();
            var result = MapMerger.Merge(
                Base is null ? null : MapCommand.Parse(Base),
                MapCommand.Parse(Ours),
                MapCommand.Parse(Theirs),
                new MergeOptions { Resolve = Resolve });

            string newline = MapWriter.DetectNewline(Ours.FullName);

            System.Console.WriteLine(result.IsThreeWay
                ? $"Three-way merge, changes taken from theirs: {result.Theirs}"
                : $"Two-way merge (no base), additions taken from theirs: {result.Theirs}");

            foreach (var warning in result.Warnings)
                MapCommand.Write(ConsoleColor.Yellow, $"Warning: {warning}");

            if (result.HasConflicts)
            {
                MapCommand.Write(ConsoleColor.Red, $"{result.Conflicts.Count} conflict(s):");

                foreach (var conflict in result.Conflicts)
                    System.Console.WriteLine($"  {conflict.Message}");

                MergeSide[] sides = result.IsThreeWay ? [MergeSide.Base, MergeSide.Ours, MergeSide.Theirs] : [MergeSide.Ours, MergeSide.Theirs];

                foreach (var side in sides)
                {
                    string path = ConflictPath(side);

                    if (File.Exists(path) && !Force)
                    {
                        MapCommand.Write(ConsoleColor.Red, $"Conflict file already exists, use -f to overwrite: '{path}'");
                        continue;
                    }

                    MapWriter.WriteFile(path, result.GetConflictMap(side), newline);
                    System.Console.WriteLine($"Conflicting items of {side.ToString().ToLowerInvariant()} written to '{path}'");
                }

                if (Resolve == ConflictResolution.None)
                {
                    MapCommand.Write(ConsoleColor.Red, "Merge not written, resolve the conflicts or use --resolve ours/theirs");
                    return 1;
                }

                System.Console.WriteLine($"Conflicts resolved with the version of {Resolve.ToString().ToLowerInvariant()}");
            }

            MapWriter.WriteFile(Output.FullName, result.Entities, newline);
            System.Console.WriteLine($"Merged map written to '{Output.FullName}' in {timer.ElapsedMilliseconds} ms");
            return 0;
        });
    }

    private string ConflictPath(MergeSide side)
    {
        string directory = Output.DirectoryName ?? ".";
        string name = Path.GetFileNameWithoutExtension(Output.Name);
        return Path.Combine(directory, $"{name}.conflicts.{side.ToString().ToLowerInvariant()}.map");
    }
}

internal static class MapCommand
{
    public static int Run(Func<int> action)
    {
        try
        {
            return action();
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Write(ConsoleColor.Red, e.Message);
            return 2;
        }
    }

    public static MapDocument Parse(FileInfo file) => new MapDocumentParser().Parse(file.FullName);

    public static void CheckOutput(FileInfo output, bool force, params FileInfo[] inputs)
    {
        foreach (var input in inputs)
        {
            if (string.Equals(Path.GetFullPath(input.FullName), Path.GetFullPath(output.FullName), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Output can't be one of the input files: '{output.FullName}'");
        }

        if (output.Exists && !force)
            throw new ArgumentException($"Output file already exists, use -f to overwrite: '{output.FullName}'");
    }

    public static void Write(ConsoleColor color, string message)
    {
        System.Console.ForegroundColor = color;
        System.Console.WriteLine(message);
        System.Console.ResetColor();
    }
}
