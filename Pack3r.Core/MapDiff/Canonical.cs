using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.IO.Hashing;
using System.Text;
using Pack3r.Extensions;

namespace Pack3r.MapDiff;

/// <summary>
/// Canonical forms of map items for hashing. Numbers are compared by value (<c>64</c>, <c>64.0</c> and
/// <c>64.000000</c> are the same, <c>-0</c> is <c>0</c>), names ignore case, and whitespace doesn't matter.
/// </summary>
internal static class Canonical
{
    private const byte NumberTag = (byte)'n';
    private const byte TextTag = (byte)'s';

    /// <summary>Hashes a brush face, or a line of a patch.</summary>
    public static UInt128 HashLine(ReadOnlySpan<byte> line) => HashLine(line, out _);

    /// <summary>
    /// Hashes a brush face, or a line of a patch. Also hashes the first 15 tokens, which are the plane points of a
    /// brush face: <c>( x y z ) ( x y z ) ( x y z )</c>.
    /// </summary>
    public static UInt128 HashLine(ReadOnlySpan<byte> line, out UInt128 planeHash)
    {
        // canonical bytes: parentheses as is, numbers as a tag and a double, text as a tag, lowercase and a terminator.
        // a one character number is the most growth, 9 bytes
        int maxLength = line.Length * 9 + 2;
        byte[]? rented = null;
        Span<byte> buffer = maxLength <= 2048 ? stackalloc byte[2048] : (rented = ArrayPool<byte>.Shared.Rent(maxLength));

        int position = 0;
        int count = 0;
        int planeEnd = -1;

        foreach (var token in Tokenize(line))
        {
            if (count++ == 15)
                planeEnd = position;

            if (token.Length == 1 && token[0] is (byte)'(' or (byte)')')
            {
                buffer[position++] = token[0];
            }
            else if (TryParseNumber(token, out double number))
            {
                buffer[position++] = NumberTag;
                BinaryPrimitives.WriteDoubleLittleEndian(buffer[position..], number == 0 ? 0 : number); // -0 to 0
                position += 8;
            }
            else
            {
                buffer[position++] = TextTag;
                System.Text.Ascii.ToLower(token, buffer[position..], out int written);
                position += written;
                buffer[position++] = 0;
            }
        }

        planeHash = XxHash128.HashToUInt128(buffer[..(planeEnd < 0 ? position : planeEnd)]);
        UInt128 result = XxHash128.HashToUInt128(buffer[..position]);

        if (rented is not null)
            ArrayPool<byte>.Shared.Return(rented);

        return result;
    }

    /// <summary>Parses a number, plain integers (most plane points) without the slower floating point parsing.</summary>
    private static bool TryParseNumber(ReadOnlySpan<byte> token, out double number)
    {
        if (token.Length is > 0 and <= 15)
        {
            int start = token[0] == '-' ? 1 : 0;
            long value = 0;
            int i = start;

            while (i < token.Length && (uint)(token[i] - '0') <= 9)
                value = value * 10 + (token[i++] - '0');

            if (i == token.Length && i > start)
            {
                number = start == 1 ? -value : value;
                return true;
            }
        }

        return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }

    /// <summary>Hashes key/value pairs regardless of their order. Keys ignore case, values don't.</summary>
    public static UInt128 HashKeyValues(IEnumerable<MapKeyValue> keyValues)
    {
        var pairs = keyValues
            .Select(kv => (Key: kv.Key.ToLowerInvariant(), kv.Value))
            .Order()
            .ToList();

        var hash = new XxHash128();
        hash.Append("K"u8);

        foreach (var (key, value) in pairs)
        {
            AppendText(hash, Encoding.ASCII.GetBytes(key));
            AppendText(hash, Encoding.ASCII.GetBytes(value), lower: false);
        }

        return hash.GetCurrentHashAsUInt128();
    }

    public static UInt128 HashUnordered(char tag, IEnumerable<UInt128> hashes)
    {
        var sorted = hashes.ToArray();
        Array.Sort(sorted);
        return HashOrdered(tag, sorted);
    }

    public static UInt128 HashOrdered(char tag, IEnumerable<UInt128> hashes)
    {
        var hash = new XxHash128();
        Span<byte> buffer = stackalloc byte[16];
        buffer[0] = (byte)tag;
        hash.Append(buffer[..1]);

        foreach (var value in hashes)
        {
            BinaryPrimitives.WriteUInt128LittleEndian(buffer, value);
            hash.Append(buffer);
        }

        return hash.GetCurrentHashAsUInt128();
    }

    public static UInt128 Combine(char tag, UInt128 first, UInt128 second) => HashOrdered(tag, [first, second]);

    /// <summary>Shader of a brush face line, the first token after the last closing parenthesis.</summary>
    public static string GetFaceShader(ReadOnlySpan<byte> line) => GetFaceShaderSpan(line).ToAsciiString();

    /// <inheritdoc cref="GetFaceShader"/>
    public static ReadOnlySpan<byte> GetFaceShaderSpan(ReadOnlySpan<byte> line)
    {
        int lastParen = line.LastIndexOf((byte)')');
        ReadOnlySpan<byte> rest = lastParen >= 0 ? line[(lastParen + 1)..] : line;
        var tokens = Tokenize(rest);
        return tokens.MoveNext() ? tokens.Current : default;
    }

    public static (Vec3, Vec3) GetBounds(MapPrimitive primitive)
    {
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        bool any = false;

        foreach (var (_, points) in GetPoints(primitive))
        {
            foreach (var p in points)
            {
                any = true;
                minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
                minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
                minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z);
            }
        }

        return any ? (new Vec3(minX, minY, minZ), new Vec3(maxX, maxY, maxZ)) : (default, default);
    }

    /// <summary>
    /// Hash of the shape and shaders relative to the primitive's bounds, the same for a primitive that was moved
    /// without other changes. Texture alignment is ignored, as texture lock changes it when moving.
    /// </summary>
    public static UInt128 GetShapeHash(MapPrimitive primitive)
    {
        var min = primitive.Bounds.Min;
        var lineHashes = new List<UInt128>();
        Span<byte> buffer = stackalloc byte[8];

        foreach (var (line, points) in GetPoints(primitive))
        {
            var hash = new XxHash128();

            foreach (var p in points)
            {
                foreach (double value in (ReadOnlySpan<double>)[p.X - min.X, p.Y - min.Y, p.Z - min.Z])
                {
                    double rounded = Math.Round(value, 3);
                    BinaryPrimitives.WriteDoubleLittleEndian(buffer, rounded == 0 ? 0 : rounded);
                    hash.Append(buffer);
                }
            }

            if (primitive.Kind == PrimitiveKind.Brush)
                AppendText(hash, Encoding.ASCII.GetBytes(GetFaceShader(primitive.Lines[line])));

            lineHashes.Add(hash.GetCurrentHashAsUInt128());
        }

        if (primitive.Kind == PrimitiveKind.Brush)
            return HashUnordered('S', lineHashes);

        lineHashes.Add(HashLine(Encoding.ASCII.GetBytes(primitive.PartShaders.FirstOrDefault() ?? "")));
        return HashOrdered('S', lineHashes);
    }

    /// <summary>
    /// The plane points of each face of a brush, or the control points of each row of a patch (without texture
    /// coordinates), with the index of the line in <see cref="MapPrimitive.Lines"/>.
    /// </summary>
    private static List<(int line, List<Vec3> points)> GetPoints(MapPrimitive primitive)
    {
        // brush plane points are groups of three numbers at depth 1, the texture matrix is at depth 2.
        // patch control points are groups of five at depth 2, the size line is five numbers at depth 1
        int pointDepth = primitive.Kind == PrimitiveKind.Brush ? 1 : 2;
        int groupSize = primitive.Kind == PrimitiveKind.Brush ? 3 : 5;

        var result = new List<(int, List<Vec3>)>();
        Span<double> group = stackalloc double[5];

        for (int i = 0; i < primitive.Lines.Count; i++)
        {
            List<Vec3>? points = null;
            int depth = 0;
            int count = 0;
            bool valid = false;

            foreach (var token in Tokenize(primitive.Lines[i]))
            {
                if (token.Length == 1 && token[0] == '(')
                {
                    depth++;
                    count = 0;
                    valid = depth == pointDepth;
                }
                else if (token.Length == 1 && token[0] == ')')
                {
                    if (valid && depth == pointDepth && count == groupSize)
                        (points ??= []).Add(new Vec3(group[0], group[1], group[2]));

                    depth--;
                    valid = false;
                }
                else if (valid)
                {
                    if (count < group.Length && double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                        group[count++] = value;
                    else
                        valid = false;
                }
            }

            if (points is not null)
                result.Add((i, points));
        }

        return result;
    }

    private static void AppendText(XxHash128 hash, ReadOnlySpan<byte> text, bool lower = true)
    {
        byte[]? rented = null;
        Span<byte> buffer = text.Length + 2 <= 256 ? stackalloc byte[256] : (rented = ArrayPool<byte>.Shared.Rent(text.Length + 2));

        buffer[0] = TextTag;

        if (lower)
            System.Text.Ascii.ToLower(text, buffer[1..], out _);
        else
            text.CopyTo(buffer[1..]);

        buffer[text.Length + 1] = 0;
        hash.Append(buffer[..(text.Length + 2)]);

        if (rented is not null)
            ArrayPool<byte>.Shared.Return(rented);
    }

    /// <summary>Splits on whitespace, parentheses are always tokens of their own.</summary>
    public static ParenTokenizer Tokenize(ReadOnlySpan<byte> line) => new(line);

    public ref struct ParenTokenizer(ReadOnlySpan<byte> value)
    {
        private readonly ReadOnlySpan<byte> _value = value;
        private int _position;

        public ReadOnlySpan<byte> Current { get; private set; }

        public readonly ParenTokenizer GetEnumerator() => this;

        public bool MoveNext()
        {
            while (_position < _value.Length && AsciiExtensions.IsWhitespace(_value[_position]))
                _position++;

            if (_position >= _value.Length)
            {
                Current = default;
                return false;
            }

            int start = _position;

            if (_value[start] is (byte)'(' or (byte)')')
            {
                _position++;
            }
            else
            {
                while (_position < _value.Length &&
                    !AsciiExtensions.IsWhitespace(_value[_position]) &&
                    _value[_position] is not ((byte)'(' or (byte)')'))
                {
                    _position++;
                }
            }

            Current = _value[start.._position];
            return true;
        }
    }
}
