using System.Text.Json;

namespace VarManager.Core.TextureSets;

/// <summary>
/// The filled skin slots of one <c>textures</c> storable, with the atom and character they belong to.
/// <see cref="Slots"/> maps the storable key ("faceDiffuseUrl") to its path.
/// </summary>
public sealed record CollectedTextures(string? Atom, string? Character, IReadOnlyDictionary<string, string> Slots);

/// <summary>
/// Finds texture sets in VaM JSON while it streams past (T8-1), token by token, so it can ride along
/// with <see cref="Packages.SceneScanner"/> and a scene is decompressed and read once. A set is a
/// storable with id <c>textures</c> holding at least one filled <c>&lt;zone&gt;&lt;Map&gt;Url</c>
/// slot. Its owner is the object holding the storables list: the root of a preset (no atom), or a
/// Person atom in a scene (its id is the atom). The owner's <c>geometry</c> storable gives the
/// character. Textures of other atom types are ignored.
/// </summary>
public sealed class TextureSlotCollector
{
    private readonly List<Frame> _stack = [];
    private readonly List<CollectedTextures> _found = [];
    private Pending _pending;

    private enum Pending
    {
        None,
        Id,
        Type,
        Character,
        Slot,
    }

    private string? _slotKey;

    /// <summary>Called for every token the reader reads, in order.</summary>
    public void Visit(ref Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                _stack.Add(new Frame(isObject: true, reader.CurrentDepth));
                _pending = Pending.None;
                break;

            case JsonTokenType.StartArray:
                _stack.Add(new Frame(isObject: false, reader.CurrentDepth));
                _pending = Pending.None;
                break;

            case JsonTokenType.EndArray:
                Pop();
                break;

            case JsonTokenType.EndObject:
                EndObject();
                break;

            case JsonTokenType.PropertyName:
                _pending = Pending.None;
                if (_stack.Count == 0 || !_stack[^1].IsObject || reader.CurrentDepth != _stack[^1].Depth + 1)
                    break;
                if (reader.ValueTextEquals("id"u8))
                    _pending = Pending.Id;
                else if (reader.ValueTextEquals("type"u8))
                    _pending = Pending.Type;
                else if (reader.ValueTextEquals("character"u8))
                    _pending = Pending.Character;
                else if (EndsWithUrl(ref reader))
                {
                    var key = TryGetString(ref reader);
                    if (key is not null && TextureSlots.TryParseKey(key, out _, out _))
                    {
                        _slotKey = key;
                        _pending = Pending.Slot;
                    }
                }
                break;

            case JsonTokenType.String:
                if (_pending != Pending.None && _stack.Count > 0)
                {
                    var frame = _stack[^1];
                    var value = TryGetString(ref reader);
                    if (value is null)
                    {
                        _pending = Pending.None;
                        break;
                    }
                    switch (_pending)
                    {
                        case Pending.Id:
                            frame.Id = value;
                            break;
                        case Pending.Type:
                            frame.Type = value;
                            break;
                        case Pending.Character:
                            frame.OwnCharacter = value;
                            break;
                        case Pending.Slot:
                            if (value.Trim().Length > 0)
                                (frame.OwnSlots ??= new Dictionary<string, string>(StringComparer.Ordinal))[_slotKey!] = value.Trim();
                            break;
                    }
                }
                _pending = Pending.None;
                break;

            default:
                _pending = Pending.None;
                break;
        }
    }

    /// <summary>The sets found since the last call, and a clean state for the next file.</summary>
    public IReadOnlyList<CollectedTextures> Take()
    {
        var found = _found.ToList();
        _found.Clear();
        _stack.Clear();
        _pending = Pending.None;
        _slotKey = null;
        return found;
    }

    private void EndObject()
    {
        if (_stack.Count == 0)
            return;
        var frame = _stack[^1];
        _stack.RemoveAt(_stack.Count - 1);
        _pending = Pending.None;

        // A storable (no type): hand textures and character up to the object that holds the storables list.
        if (frame.Type is null && frame.Id is not null)
        {
            var owner = Owner();
            if (owner is not null)
            {
                if (frame.Id == "textures" && frame.OwnSlots is not null)
                {
                    owner.Slots ??= new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var (key, value) in frame.OwnSlots)
                        owner.Slots[key] = value;
                }
                else if (frame.Id == "geometry" && frame.OwnCharacter is not null)
                {
                    owner.Character = frame.OwnCharacter;
                }
            }
        }

        if (frame.Slots is null)
            return;
        if (_stack.Count == 0)
            _found.Add(new CollectedTextures(null, frame.Character, frame.Slots));
        else if (frame.Type == "Person")
            _found.Add(new CollectedTextures(frame.Id, frame.Character, frame.Slots));
    }

    /// <summary>The nearest enclosing object, past the storables array.</summary>
    private Frame? Owner()
    {
        for (var i = _stack.Count - 1; i >= 0; i--)
        {
            if (_stack[i].IsObject)
                return _stack[i];
        }
        return null;
    }

    private void Pop()
    {
        if (_stack.Count > 0)
            _stack.RemoveAt(_stack.Count - 1);
        _pending = Pending.None;
    }

    private static bool EndsWithUrl(ref Utf8JsonReader reader)
    {
        if (reader.ValueIsEscaped)
            return TryGetString(ref reader)?.EndsWith("Url", StringComparison.Ordinal) == true;
        var span = reader.ValueSpan;
        return span.Length > 3 && span[^3] == (byte)'U' && span[^2] == (byte)'r' && span[^1] == (byte)'l';
    }

    /// <summary>The string, or null when it isn't valid UTF-8 (a hand-edited file with a Latin-1 byte): that value is skipped.</summary>
    private static string? TryGetString(ref Utf8JsonReader reader)
    {
        try
        {
            return reader.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private sealed class Frame(bool isObject, int depth)
    {
        public bool IsObject { get; } = isObject;

        public int Depth { get; } = depth;

        public string? Id { get; set; }

        public string? Type { get; set; }

        /// <summary>This object's own "character" value (when it is the geometry storable).</summary>
        public string? OwnCharacter { get; set; }

        /// <summary>This object's own slot values (when it is the textures storable).</summary>
        public Dictionary<string, string>? OwnSlots { get; set; }

        /// <summary>Slots handed up from its textures storable (when it is an owner).</summary>
        public Dictionary<string, string>? Slots { get; set; }

        /// <summary>Character handed up from its geometry storable.</summary>
        public string? Character { get; set; }
    }
}
