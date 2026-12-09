using System.Text.Json;
using VarManager.Core.TextureSets;

namespace VarManager.Core.Packages;

/// <summary>Person atoms and props in a scene; see <see cref="SceneScanner"/>.</summary>
public readonly record struct SceneCounts(int Persons, int Props);

/// <summary>
/// Counts Person atoms and props in a VaM scene by streaming its JSON token by token, so a scene of any
/// size is read through a small buffer instead of being loaded whole. A Person atom is an entry of
/// the root "atoms" array whose "type" is "Person". A prop is any other atom except staging: VaM's
/// built-in CoreControl, WindowCamera, PlayerNavigationPanel and VRController, and lights.
/// </summary>
public static class SceneScanner
{
    private const int InitialBuffer = 64 * 1024;

    private static readonly JsonReaderOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 512,
    };

    private static ReadOnlySpan<byte> Atoms => "atoms"u8;

    private static ReadOnlySpan<byte> Type => "type"u8;

    private static ReadOnlySpan<byte> Person => "Person"u8;

    private static readonly HashSet<string> Staging = new(StringComparer.Ordinal)
    {
        "CoreControl", "WindowCamera", "PlayerNavigationPanel", "VRController",
    };

    /// <summary>Returns the number of Person atoms. Throws <see cref="JsonException"/> on malformed JSON.</summary>
    public static int CountPersonAtoms(Stream scene) => Count(scene).Persons;

    /// <summary>
    /// Returns the Person atoms and props. With <paramref name="wearableUses"/>, every string value
    /// that names a hair or clothing item (ends in ".vam") is added to it too (D15-1). Throws
    /// <see cref="JsonException"/> on malformed JSON. With <paramref name="textures"/>, every token
    /// also goes to it, so texture sets are found in the same pass (T8-1).
    /// </summary>
    public static SceneCounts Count(Stream scene, ISet<string>? wearableUses = null, TextureSlotCollector? textures = null)
    {
        var buffer = new byte[InitialBuffer];
        var length = 0;
        var endOfStream = false;
        var state = new JsonReaderState(Options);
        var walker = new Walker(wearableUses);
        var first = true;

        while (true)
        {
            if (!endOfStream)
            {
                var read = FillFrom(scene, buffer, ref length);
                endOfStream = read == 0 && length < buffer.Length;
            }

            var span = buffer.AsSpan(0, length);
            if (first)
            {
                if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
                    span = span[3..];
                first = false;
            }

            var reader = new Utf8JsonReader(span, endOfStream, state);
            while (reader.Read())
            {
                walker.Visit(ref reader);
                textures?.Visit(ref reader);
            }

            if (endOfStream)
                return new SceneCounts(walker.Persons, walker.Props);

            state = reader.CurrentState;
            var consumed = (int)reader.BytesConsumed + (length - span.Length);
            var remaining = length - consumed;
            if (remaining == buffer.Length)
            {
                // One token is bigger than the buffer (a huge string): grow it.
                Array.Resize(ref buffer, buffer.Length * 2);
            }
            else
            {
                Buffer.BlockCopy(buffer, consumed, buffer, 0, remaining);
            }
            length = remaining;
        }
    }

    private static int FillFrom(Stream source, byte[] buffer, ref int length)
    {
        var total = 0;
        while (length < buffer.Length)
        {
            var n = source.Read(buffer, length, buffer.Length - length);
            if (n == 0)
                break;
            length += n;
            total += n;
        }
        return total;
    }

    /// <summary>
    /// Tracks where the reader is. Depths: root object 0, its properties 1, the atoms array 1,
    /// each atom object 2, an atom's properties 3.
    /// </summary>
    private sealed class Walker
    {
        private readonly ISet<string>? _uses;
        private bool _nextIsAtomsArray;
        private bool _inAtoms;
        private bool _nextIsAtomType;

        public Walker(ISet<string>? uses)
        {
            _uses = uses;
        }

        public int Persons { get; private set; }

        public int Props { get; private set; }

        public void Visit(ref Utf8JsonReader reader)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.PropertyName:
                    if (reader.CurrentDepth == 1)
                    {
                        _nextIsAtomsArray = reader.ValueTextEquals(Atoms);
                    }
                    else if (_inAtoms && reader.CurrentDepth == 3)
                    {
                        _nextIsAtomType = reader.ValueTextEquals(Type);
                    }
                    break;

                case JsonTokenType.StartArray:
                    if (_nextIsAtomsArray && reader.CurrentDepth == 1)
                        _inAtoms = true;
                    _nextIsAtomsArray = false;
                    _nextIsAtomType = false;
                    break;

                case JsonTokenType.EndArray:
                    if (_inAtoms && reader.CurrentDepth == 1)
                        _inAtoms = false;
                    break;

                case JsonTokenType.String:
                    if (_uses is not null && IsWearable(ref reader))
                        _uses.Add(reader.GetString()!);
                    if (_nextIsAtomType)
                    {
                        if (reader.ValueTextEquals(Person))
                            Persons++;
                        else if (IsProp(reader.GetString()!))
                            Props++;
                    }
                    _nextIsAtomType = false;
                    _nextIsAtomsArray = false;
                    break;

                default:
                    _nextIsAtomType = false;
                    _nextIsAtomsArray = false;
                    break;
            }
        }

        /// <summary>A string ending in ".vam", checked on the raw bytes so other strings cost nothing.</summary>
        private static bool IsWearable(ref Utf8JsonReader reader)
        {
            if (reader.ValueIsEscaped)
                return reader.GetString()!.EndsWith(".vam", StringComparison.OrdinalIgnoreCase);
            var span = reader.ValueSpan;
            return span.Length > 4
                && span[^4] == (byte)'.'
                && (span[^3] | 0x20) == 'v'
                && (span[^2] | 0x20) == 'a'
                && (span[^1] | 0x20) == 'm';
        }

        private static bool IsProp(string type) =>
            !Staging.Contains(type) && !type.EndsWith("Light", StringComparison.Ordinal);
    }
}
