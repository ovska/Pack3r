using System.Text;

namespace Pack3r.MapDiff;

/// <summary>An entity to write: key/value pairs and primitives taken from parsed entities.</summary>
public sealed class OutputEntity
{
    public IReadOnlyList<byte[]> Prefix { get; init; } = [];
    public required IReadOnlyList<MapKeyValue> KeyValues { get; init; }
    public IReadOnlyList<MapPrimitive> Primitives { get; init; } = [];
    public IReadOnlyList<byte[]> Trailer { get; init; } = [];

    public bool IsWorldspawn => KeyValues.Any(kv =>
        kv.Key.Equals("classname", StringComparison.OrdinalIgnoreCase) &&
        kv.Value.Equals("worldspawn", StringComparison.OrdinalIgnoreCase));

    /// <summary>The entity as it is, or with other primitives.</summary>
    public static OutputEntity From(MapEntity entity, IEnumerable<MapPrimitive>? primitives = null) => new()
    {
        Prefix = entity.Prefix,
        KeyValues = entity.KeyValues,
        Primitives = primitives?.ToList() ?? entity.Primitives,
        Trailer = entity.Trailer,
    };
}

/// <summary>
/// Writes entities as a .map file. Lines are written as they were in the source files, only the
/// <c>// entity N</c> and <c>// brush N</c> comments are numbered again.
/// </summary>
public static class MapWriter
{
    public static void WriteFile(string path, IEnumerable<OutputEntity> entities, string newline = "\n")
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        Write(stream, entities, newline);
    }

    public static void Write(Stream stream, IEnumerable<OutputEntity> entities, string newline = "\n")
    {
        using var writer = new BufferedStream(stream, 64 * 1024);
        byte[] nl = Encoding.ASCII.GetBytes(newline);
        int entityIndex = 0;

        foreach (var entity in entities)
        {
            WriteLines(entity.Prefix);
            WriteText($"// entity {entityIndex++}");
            WriteText("{");

            foreach (var kv in entity.KeyValues)
            {
                if (kv.Raw is not null)
                    WriteLine(kv.Raw);
                else
                    WriteText($"\"{kv.Key}\" \"{kv.Value}\"");
            }

            int brushIndex = 0;

            foreach (var primitive in entity.Primitives)
            {
                WriteLines(primitive.Prefix);
                WriteText($"// brush {brushIndex++}");
                WriteLines(primitive.Lines);
            }

            WriteLines(entity.Trailer);
            WriteText("}");
        }

        writer.Flush();

        void WriteLines(IReadOnlyList<byte[]> lines)
        {
            foreach (var line in lines)
                WriteLine(line);
        }

        void WriteText(string text) => WriteLine(Encoding.ASCII.GetBytes(text));

        void WriteLine(ReadOnlySpan<byte> line)
        {
            writer.Write(line);
            writer.Write(nl);
        }
    }

    /// <summary>The line break used in the file, <c>\r\n</c> or <c>\n</c>.</summary>
    public static string DetectNewline(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> buffer = stackalloc byte[4096];
        int read = stream.Read(buffer);
        int lf = buffer[..read].IndexOf((byte)'\n');
        return lf > 0 && buffer[lf - 1] == '\r' ? "\r\n" : "\n";
    }
}
