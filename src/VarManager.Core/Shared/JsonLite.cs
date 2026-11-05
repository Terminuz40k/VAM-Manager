using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace VarManager.Core.Shared
{
    /// <summary>
    /// A small, forgiving JSON reader for the plugin, which has no System.Text.Json. Objects become
    /// Dictionary&lt;string, object&gt; (keys case-insensitive), arrays List&lt;object&gt;, numbers double,
    /// plus string, bool and null. Comments and trailing commas are allowed, as VaM's own files have them.
    /// </summary>
    /// <remarks>Plugin-compatible: pure string logic, no System.IO, C# 7.3.</remarks>
    public sealed class JsonLite
    {
        private readonly string _text;
        private int _at;

        private JsonLite(string text)
        {
            _text = text;
        }

        /// <summary>Parses <paramref name="text"/>; throws <see cref="FormatException"/> with the position on bad JSON.</summary>
        public static object Parse(string text)
        {
            if (text == null)
                throw new FormatException("There is no JSON to read.");
            var reader = new JsonLite(text);
            if (reader._text.Length > 0 && reader._text[0] == '\uFEFF')
                reader._at = 1;
            var value = reader.ReadValue();
            reader.SkipSpace();
            if (reader._at < reader._text.Length)
                throw reader.Error("Unexpected text after the JSON value");
            return value;
        }

        private object ReadValue()
        {
            SkipSpace();
            if (_at >= _text.Length)
                throw Error("The JSON ends too early");
            var c = _text[_at];
            if (c == '{')
                return ReadObject();
            if (c == '[')
                return ReadArray();
            if (c == '"')
                return ReadString();
            if (c == '-' || (c >= '0' && c <= '9'))
                return ReadNumber();
            if (Match("true"))
                return true;
            if (Match("false"))
                return false;
            if (Match("null"))
                return null;
            throw Error("Unexpected character '" + c + "'");
        }

        private Dictionary<string, object> ReadObject()
        {
            var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            _at++;
            while (true)
            {
                SkipSpace();
                if (Peek() == '}')
                {
                    _at++;
                    return result;
                }
                if (Peek() != '"')
                    throw Error("Expected a property name");
                var name = ReadString();
                SkipSpace();
                if (Peek() != ':')
                    throw Error("Expected ':'");
                _at++;
                result[name] = ReadValue();
                SkipSpace();
                if (Peek() == ',')
                {
                    _at++;
                    continue;
                }
                if (Peek() != '}')
                    throw Error("Expected ',' or '}'");
            }
        }

        private List<object> ReadArray()
        {
            var result = new List<object>();
            _at++;
            while (true)
            {
                SkipSpace();
                if (Peek() == ']')
                {
                    _at++;
                    return result;
                }
                result.Add(ReadValue());
                SkipSpace();
                if (Peek() == ',')
                {
                    _at++;
                    continue;
                }
                if (Peek() != ']')
                    throw Error("Expected ',' or ']'");
            }
        }

        private string ReadString()
        {
            var text = new StringBuilder();
            _at++;
            while (_at < _text.Length)
            {
                var c = _text[_at++];
                if (c == '"')
                    return text.ToString();
                if (c != '\\')
                {
                    text.Append(c);
                    continue;
                }
                if (_at >= _text.Length)
                    break;
                var e = _text[_at++];
                switch (e)
                {
                    case 'n': text.Append('\n'); break;
                    case 'r': text.Append('\r'); break;
                    case 't': text.Append('\t'); break;
                    case 'b': text.Append('\b'); break;
                    case 'f': text.Append('\f'); break;
                    case 'u':
                        if (_at + 4 > _text.Length)
                            throw Error("A \\u escape is cut short");
                        text.Append((char)int.Parse(_text.Substring(_at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        _at += 4;
                        break;
                    default: text.Append(e); break;
                }
            }
            throw Error("A string isn't closed");
        }

        private double ReadNumber()
        {
            var start = _at;
            while (_at < _text.Length && "+-0123456789.eE".IndexOf(_text[_at]) >= 0)
                _at++;
            double value;
            if (!double.TryParse(_text.Substring(start, _at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                throw Error("Not a number");
            return value;
        }

        private bool Match(string word)
        {
            if (string.CompareOrdinal(_text, _at, word, 0, word.Length) != 0)
                return false;
            _at += word.Length;
            return true;
        }

        private char Peek()
        {
            return _at < _text.Length ? _text[_at] : '\0';
        }

        /// <summary>Skips whitespace and // or /* */ comments.</summary>
        private void SkipSpace()
        {
            while (_at < _text.Length)
            {
                var c = _text[_at];
                if (char.IsWhiteSpace(c))
                {
                    _at++;
                }
                else if (c == '/' && _at + 1 < _text.Length && _text[_at + 1] == '/')
                {
                    while (_at < _text.Length && _text[_at] != '\n')
                        _at++;
                }
                else if (c == '/' && _at + 1 < _text.Length && _text[_at + 1] == '*')
                {
                    var end = _text.IndexOf("*/", _at + 2, StringComparison.Ordinal);
                    _at = end < 0 ? _text.Length : end + 2;
                }
                else
                {
                    return;
                }
            }
        }

        private FormatException Error(string message)
        {
            return new FormatException(message + " at character " + _at.ToString(CultureInfo.InvariantCulture) + ".");
        }
    }
}
