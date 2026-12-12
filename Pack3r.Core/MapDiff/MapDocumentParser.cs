using System.Diagnostics.CodeAnalysis;
using Pack3r.Extensions;
using Pack3r.IO;

namespace Pack3r.MapDiff;

/// <summary>
/// Reads a .map file in brush primitives format (<c>brushDef</c> and <c>patchDef2</c>) into a
/// <see cref="MapDocument"/>, keeping every line so the items can be written back as they were.
/// </summary>
public sealed class MapDocumentParser(ILineReader reader)
{
    public MapDocumentParser() : this(new FSLineReader()) { }

    /// <exception cref="InvalidDataException">The file isn't a valid brush primitives map</exception>
    public MapDocument Parse(string path, CancellationToken cancellationToken = default)
    {
        var entities = new List<MapEntity>();
        var pending = new List<byte[]>(); // comment lines waiting for the item they're in front of

        // entity being read
        int entityLine = 0;
        bool inEntity = false;
        bool expectEntityBrace = false;
        List<MapKeyValue> keyValues = [];
        List<MapPrimitive> primitives = [];
        List<byte[]> entityPrefix = [];

        // primitive being read
        int primitiveLine = 0;
        bool expectPrimitiveBrace = false;
        List<byte[]>? primitiveLines = null;
        List<byte[]> primitivePrefix = [];
        int depth = 0;
        PrimitiveKind kind = default;
        List<UInt128> parts = [];
        List<UInt128> geometry = [];
        List<string> shaders = [];

        // most faces have the same shader as the previous one, so the string is reused
        byte[] previousShader = [];
        string previousShaderString = "";

        foreach (var line in reader.ReadRawLines(path, cancellationToken))
        {
            ReadOnlySpan<byte> value = line.RawSpan.TrimWhitespace();

            if (value.IsEmpty)
                continue;

            if (primitiveLines is not null)
            {
                ReadPrimitiveLine(in line, value);
                continue;
            }

            bool isComment = value.StartsWith("//"u8);

            if (expectEntityBrace || expectPrimitiveBrace)
            {
                if (isComment)
                {
                    pending.Add(line.RawSpan.ToArray());
                    continue;
                }

                if (value is not [(byte)'{'])
                    Throw(in line, "Expected '{'");

                if (expectEntityBrace)
                {
                    expectEntityBrace = false;
                    inEntity = true;
                }
                else
                {
                    expectPrimitiveBrace = false;
                    StartPrimitive(in line);
                }

                continue;
            }

            if (!inEntity)
            {
                if (value.StartsWith("// entity"u8))
                {
                    StartEntity(line.Index);
                    expectEntityBrace = true;
                }
                else if (isComment)
                {
                    pending.Add(line.RawSpan.ToArray());
                }
                else if (value is [(byte)'{'])
                {
                    StartEntity(line.Index);
                    inEntity = true;
                }
                else
                {
                    Throw(in line, "Expected an entity");
                }

                continue;
            }

            // inside an entity
            if (value[0] == '"')
            {
                if (!value.TryReadKeyValue(out var key, out var kvValue))
                    Throw(in line, "Invalid key/value pair");

                keyValues.Add(new MapKeyValue(key.ToAsciiString(), kvValue.ToAsciiString(), line.RawSpan.ToArray(), line.Index));
            }
            else if (value.StartsWith("// brush"u8))
            {
                primitiveLine = line.Index;
                primitivePrefix = TakePending();
                expectPrimitiveBrace = true;
            }
            else if (isComment)
            {
                pending.Add(line.RawSpan.ToArray());
            }
            else if (value is [(byte)'{'])
            {
                primitiveLine = line.Index;
                primitivePrefix = TakePending();
                StartPrimitive(in line);
            }
            else if (value is [(byte)'}'])
            {
                entities.Add(new MapEntity(path, entities.Count, entityLine, entityPrefix, keyValues, primitives, TakePending()));
                inEntity = false;
            }
            else
            {
                Throw(in line, "Unexpected line in entity");
            }
        }

        if (inEntity || expectEntityBrace || expectPrimitiveBrace || primitiveLines is not null)
        {
            throw new InvalidDataException($"Unexpected end of file in '{path}', an entity or a brush is not closed");
        }

        return new MapDocument(path, entities, TakePending());

        void StartEntity(int index)
        {
            entityLine = index;
            entityPrefix = TakePending();
            keyValues = [];
            primitives = [];
        }

        void StartPrimitive(in LineRef line)
        {
            if (primitiveLine == 0)
                primitiveLine = line.Index;

            primitiveLines = [line.RawSpan.ToArray()];
            depth = 1;
            kind = default;
            parts = [];
            geometry = [];
            shaders = [];
        }

        void ReadPrimitiveLine(in LineRef line, ReadOnlySpan<byte> value)
        {
            primitiveLines!.Add(line.RawSpan.ToArray());

            if (value.StartsWith("//"u8))
                return;

            if (value is [(byte)'{'])
            {
                depth++;

                if (depth > 2 || kind == default)
                    Throw(in line, "Unexpected '{' in brush");

                return;
            }

            if (value is [(byte)'}'])
            {
                depth--;

                if (depth == 0)
                {
                    if (kind == default)
                        Throw(in line, "Empty brush");

                    primitives.Add(new MapPrimitive(kind, primitiveLine, primitivePrefix, primitiveLines, [.. parts], [.. geometry], [.. shaders]));
                    primitiveLines = null;
                    primitiveLine = 0;
                }

                return;
            }

            if (depth == 1)
            {
                if (kind != default)
                    Throw(in line, "Unexpected line in brush");

                if (value.SequenceEqual("brushDef"u8))
                {
                    kind = PrimitiveKind.Brush;
                }
                else if (value.SequenceEqual("patchDef2"u8))
                {
                    kind = PrimitiveKind.Patch;
                }
                else if (value[0] == '(')
                {
                    Throw(in line, "Brush is not in brush primitives format (brushDef), convert the map in the editor first");
                }
                else
                {
                    Throw(in line, "Unsupported primitive type");
                }

                return;
            }

            // depth 2: a face of a brush, or a line of a patch
            parts.Add(Canonical.HashLine(value, out var planeHash));

            if (kind == PrimitiveKind.Brush)
            {
                geometry.Add(planeHash);

                var shader = Canonical.GetFaceShaderSpan(value);

                if (!shader.SequenceEqual(previousShader))
                {
                    previousShader = shader.ToArray();
                    previousShaderString = shader.ToAsciiString();
                }

                shaders.Add(previousShaderString);
            }
            else if (parts.Count == 1)
            {
                shaders.Add(value.ToAsciiString());
            }
            else if (value.StartsWith("( ("u8) || value.StartsWith("(("u8))
            {
                // a row of control points
                geometry.Add(parts[^1]);
            }
        }

        List<byte[]> TakePending()
        {
            if (pending.Count == 0)
                return [];

            var result = pending;
            pending = [];
            return result;
        }
    }

    [DoesNotReturn]
    private static void Throw(in LineRef line, string message)
    {
        throw new InvalidDataException($"{message} in '{line.Path}' on line {line.Index}: {line.Raw.Trim()}");
    }
}
