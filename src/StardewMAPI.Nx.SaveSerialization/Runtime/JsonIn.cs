#nullable enable
// Minimal UTF-8 JSON reader for generated typed save serializers (no System.Text.Json dependency).
using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace StardewMAPI.Nx.SaveSerialization
{
    /// <summary>Thrown when a save JSON document is malformed or truncated.</summary>
    public sealed class SaveJsonFormatException : Exception
    {
        public SaveJsonFormatException(string message) : base(message)
        {
        }
    }

    /// <summary>Recursive-descent UTF-8 JSON reader over a byte array.</summary>
    public sealed class JsonIn
    {
        public const int MaxNesting = 256;

        private readonly byte[] _buf;
        private int _pos;
        private readonly int _len;
        private int _depth;
        private bool _first;
        private bool _iterIsObject;
        private readonly bool[] _savedFirst = new bool[MaxNesting];
        private readonly bool[] _savedIsObject = new bool[MaxNesting];
        private int _iterDepth;

        /// <summary>
        /// True when the last object read was skipped because its <c>$type</c> could not be resolved in a typed slot
        /// (e.g. a removed mod). Lets collection readers drop the element instead of adding <c>null</c>.
        /// </summary>
        public bool LastDropped;

        /// <summary>
        /// True for exceptions caused by a single incompatible member value (wrong JSON kind, unparsable scalar,
        /// unknown enum name). The generated/dynamic readers rewind and skip such a value instead of failing the save.
        /// </summary>
        public static bool IsRecoverableValueError(Exception ex) =>
            ex is SaveJsonFormatException or FormatException or OverflowException or InvalidCastException
                or ArgumentException or IndexOutOfRangeException or NullReferenceException or InvalidOperationException
                or MemberAccessException or TargetInvocationException or TypeInitializationException;

        /// <summary>Snapshot of the reader position/container state, used to rewind after a failed member read.</summary>
        public readonly struct Mark
        {
            internal readonly int Pos;
            internal readonly int Depth;
            internal readonly int IterDepth;
            internal readonly bool First;
            internal readonly bool IterIsObject;

            internal Mark(int pos, int depth, int iterDepth, bool first, bool iterIsObject)
            {
                Pos = pos;
                Depth = depth;
                IterDepth = iterDepth;
                First = first;
                IterIsObject = iterIsObject;
            }
        }

        public Mark Save() => new Mark(_pos, _depth, _iterDepth, _first, _iterIsObject);

        public void Restore(Mark mark)
        {
            _pos = mark.Pos;
            _depth = mark.Depth;
            _iterDepth = mark.IterDepth;
            _first = mark.First;
            _iterIsObject = mark.IterIsObject;
        }

        private void PushIter(bool isObject)
        {
            if (_iterDepth >= MaxNesting) throw new SaveJsonFormatException("JSON nesting too deep.");
            _savedFirst[_iterDepth] = _first;
            _savedIsObject[_iterDepth] = _iterIsObject;
            _iterDepth++;
            _iterIsObject = isObject;
            _first = true;
        }

        private void PopIter(bool expectObject)
        {
            if (!_iterIsObject == expectObject)
            {
                throw new SaveJsonFormatException("Mismatched JSON container at byte " + _pos + ".");
            }

            if (_iterDepth > 0)
            {
                _iterDepth--;
                _first = _savedFirst[_iterDepth];
                _iterIsObject = _savedIsObject[_iterDepth];
            }
        }

        public JsonIn(byte[] buffer, int offset, int length)
        {
            _buf = buffer;
            _pos = offset;
            _len = offset + length;
        }

        public int Position => _pos;

        /// <summary>Raw backing buffer, for slicing a document into independently parsed values (SaveJsonParallel).</summary>
        public byte[] RawBuffer => _buf;

        private byte Peek()
        {
            if (_pos >= _len)
            {
                throw new SaveJsonFormatException("Unexpected end of JSON.");
            }

            return _buf[_pos];
        }

        /// <summary>Returned by <see cref="BeginTypedObj"/> when the value is JSON <c>null</c> (the literal is consumed).</summary>
        public const int TypeNull = -1;

        private int _keyStart;
        private int _keyLen;
        private byte[]? _keyDecoded;
        private int _typeStart;
        private int _typeLen;
        private byte[]? _typeDecoded;
        private int _typedObjStart;

        private static int Fnv1a(byte[] buf, int start, int len)
        {
            uint h = 2166136261u;
            int end = start + len;
            for (int i = start; i < end; i++)
            {
                h = unchecked((h ^ buf[i]) * 16777619u);
            }

            int r = unchecked((int)h);
            return r == 0 ? 1 : r;
        }

        private void SkipWs()
        {
            // Fast path: our writer emits compact JSON, so the next byte is a token character > 0x20.
            if (_pos < _len && _buf[_pos] > 32)
            {
                return;
            }

            while (_pos < _len)
            {
                byte b = _buf[_pos];
                if (b == (byte)' ' || b == (byte)'\n' || b == (byte)'\r' || b == (byte)'\t')
                {
                    _pos++;
                }
                else
                {
                    break;
                }
            }
        }

        private void Expect(byte expected)
        {
            SkipWs();
            if (_pos >= _len || _buf[_pos] != expected)
            {
                throw new SaveJsonFormatException("Expected '" + (char)expected + "' at byte " + _pos + ".");
            }

            _pos++;
        }

        /// <summary>
        /// Starts a typed object: expects <c>{"$type":"..."</c>. Returns <see cref="TypeNull"/> (-1) when the value is
        /// JSON <c>null</c> (consumed), 0 when the object has no <c>$type</c> member (caller reads members from here,
        /// falling back to the declared type), otherwise the FNV-1a hash of the type name (see <see cref="TypeIs"/>).
        /// </summary>
        public int BeginTypedObj()
        {
            SkipWs();
            _typeLen = 0;
            _typeDecoded = null;
            if (Peek() == (byte)'n')
            {
                ConsumeNull();
                return TypeNull;
            }

            _typedObjStart = _pos;
            Expect((byte)'{');
            PushIter(isObject: true);
            SkipWs();
            int p = _pos;
            if (p + 7 <= _len
                && _buf[p] == (byte)'"'
                && _buf[p + 1] == (byte)'$'
                && _buf[p + 2] == (byte)'t'
                && _buf[p + 3] == (byte)'y'
                && _buf[p + 4] == (byte)'p'
                && _buf[p + 5] == (byte)'e'
                && _buf[p + 6] == (byte)'"')
            {
                _pos = p + 7;
                SkipWs();
                Expect((byte)':');
                SkipWs();
                if (Peek() != (byte)'"')
                {
                    throw new SaveJsonFormatException("$type value must be a string at byte " + _pos + ".");
                }

                int start = ++_pos;
                int i = start;
                while (i < _len)
                {
                    byte c = _buf[i];
                    if (c == (byte)'"' || c == (byte)'\\')
                    {
                        break;
                    }

                    i++;
                }

                if (i < _len && _buf[i] == (byte)'\\')
                {
                    // Escaped $type (valid JSON escape sequences): decode via the normal string reader.
                    _pos = start - 1;
                    string decoded = ReadStringValue() ?? string.Empty;
                    byte[] bytes = Encoding.UTF8.GetBytes(decoded);
                    _typeDecoded = bytes;
                    _typeLen = bytes.Length;
                    _depth++;
                    _first = false;
                    return Fnv1a(bytes, 0, bytes.Length);
                }

                if (i >= _len || _buf[i] != (byte)'"')
                {
                    throw new SaveJsonFormatException("Unterminated $type value at byte " + i + ".");
                }

                _typeStart = start;
                _typeLen = i - start;
                _pos = i + 1;
                _depth++;
                _first = false;
                return Fnv1a(_buf, start, _typeLen);
            }

            // No $type member: the caller falls back to the declared type and reads members with NextKeyHash/NextKey.
            _first = true;
            return 0;
        }

        /// <summary>Starts a plain (untyped) object: returns false for <c>null</c> (consumed) or true after consuming '{'.</summary>
        public bool TryBeginObj()
        {
            SkipWs();
            if (Peek() == (byte)'n')
            {
                ConsumeNull();
                return false;
            }

            Expect((byte)'{');
            PushIter(isObject: true);
            return true;
        }

        /// <summary>Reads the next member name of the current object, or returns null after consuming '}' .</summary>
        public string? NextKey()
        {
            SkipWs();
            byte b = Peek();
            if (b == (byte)'}')
            {
                _pos++;
                _depth--;
                PopIter(expectObject: true);
                return null;
            }

            if (_first)
            {
                _first = false;
            }
            else
            {
                Expect((byte)',');
                SkipWs();
            }

            string? key = ReadStringValue();
            if (key is null) throw new SaveJsonFormatException("Null object key.");
            SkipWs();
            Expect((byte)':');
            return key;
        }

        /// <summary>
        /// Reads the next member name of the current object without allocating a string: returns its FNV-1a hash
        /// (non-zero) and keeps the key span for <see cref="KeyIs"/>, or returns 0 after consuming '}'.
        /// </summary>
        public int NextKeyHash()
        {
            SkipWs();
            byte b = Peek();
            if (b == (byte)'}')
            {
                _pos++;
                _depth--;
                PopIter(expectObject: true);
                return 0;
            }

            if (_first)
            {
                _first = false;
            }
            else
            {
                if (b != (byte)',')
                {
                    throw new SaveJsonFormatException("Expected ',' at byte " + _pos + ".");
                }

                _pos++;
                SkipWs();
                b = Peek();
            }

            if (b != (byte)'"')
            {
                throw new SaveJsonFormatException("Expected object key at byte " + _pos + ".");
            }

            int start = _pos + 1;
            int i = start;
            while (i < _len)
            {
                byte c = _buf[i];
                if (c == (byte)'"')
                {
                    break;
                }

                if (c == (byte)'\\')
                {
                    // Escaped object key: decode through the normal string reader, then hash the decoded UTF-8.
                    _pos = start - 1;
                    string decodedKey = ReadStringValue() ?? throw new SaveJsonFormatException("Null object key.");
                    byte[] kb = Encoding.UTF8.GetBytes(decodedKey);
                    _keyDecoded = kb;
                    _keyStart = 0;
                    _keyLen = kb.Length;
                    SkipWs();
                    if (_pos >= _len || _buf[_pos] != (byte)':')
                    {
                        throw new SaveJsonFormatException("Expected ':' at byte " + _pos + ".");
                    }

                    _pos++;
                    return Fnv1a(kb, 0, kb.Length);
                }

                i++;
            }

            if (i >= _len)
            {
                throw new SaveJsonFormatException("Unterminated object key.");
            }

            _keyDecoded = null;
            _keyStart = start;
            _keyLen = i - start;
            _pos = i + 1;
            SkipWs();
            if (_pos >= _len || _buf[_pos] != (byte)':')
            {
                throw new SaveJsonFormatException("Expected ':' at byte " + _pos + ".");
            }

            _pos++;
            return Fnv1a(_buf, start, _keyLen);
        }

        /// <summary>True when the key returned by the last <see cref="NextKeyHash"/> is exactly <paramref name="name"/> (UTF-8 literal).</summary>
        public bool KeyIs(ReadOnlySpan<byte> name)
        {
            if (_keyLen != name.Length)
            {
                return false;
            }

            ReadOnlySpan<byte> key = _keyDecoded is not null ? _keyDecoded.AsSpan(0, _keyLen) : _buf.AsSpan(_keyStart, _keyLen);
            return key.SequenceEqual(name);
        }

        /// <summary>Returns the decoded <c>$type</c> value read by the last <see cref="BeginTypedObj"/>, or null when absent.</summary>
        public string? LastTypeName()
        {
            if (_typeLen <= 0)
            {
                return null;
            }

            return _typeDecoded is not null ? Encoding.UTF8.GetString(_typeDecoded, 0, _typeLen) : Encoding.UTF8.GetString(_buf, _typeStart, _typeLen);
        }

        /// <summary>
        /// Skips the remainder of the current typed object and returns its raw JSON text (including <c>{</c>, the
        /// <c>$type</c> member already consumed by <see cref="BeginTypedObj"/> and <c>}</c>).
        /// </summary>
        public string CaptureRawObject()
        {
            while (NextKey() != null)
            {
                SkipValue();
            }

            return Encoding.UTF8.GetString(_buf, _typedObjStart, _pos - _typedObjStart);
        }

        /// <summary>True when the $type returned by the last <see cref="BeginTypedObj"/> is exactly <paramref name="name"/> (UTF-8 literal).</summary>
        public bool TypeIs(ReadOnlySpan<byte> name)
        {
            if (_typeLen != name.Length)
            {
                return false;
            }

            ReadOnlySpan<byte> type = _typeDecoded is not null ? _typeDecoded.AsSpan(0, _typeLen) : _buf.AsSpan(_typeStart, _typeLen);
            return type.SequenceEqual(name);
        }

        /// <summary>Enters an array and positions the reader at its first item (returns false for an empty array and consumes ']').</summary>
        public bool BeginArr()
        {
            Expect((byte)'[');
            PushIter(isObject: false);
            return NextItem();
        }

        /// <summary>Advances to the next array item: returns false and consumes ']' when the array ends.</summary>
        public bool NextItem()
        {
            SkipWs();
            byte b = Peek();
            if (b == (byte)']')
            {
                _pos++;
                PopIter(expectObject: false);
                return false;
            }

            if (_first)
            {
                _first = false;
            }
            else
            {
                Expect((byte)',');
            }

            return true;
        }

        /// <summary>Drains the remainder of the current array (empty when called after the last item) and consumes ']'.</summary>
        public void EndArr()
        {
            while (NextItem())
            {
                SkipValue();
            }
        }

        /// <summary>Consumes the '}' of an object whose members were read with <see cref="NextKey"/> (it already returned null).</summary>
        public void EndObj()
        {
        }

        /// <summary>Skips the body of an object after <see cref="BeginTypedObj"/> (the reader is inside the object).</summary>
        public void SkipObjectBody()
        {
            while (NextKeyHash() != 0)
            {
                SkipValue();
            }
        }

        private void ConsumeNull()
        {
            if (_pos + 4 > _len || _buf[_pos] != (byte)'n' || _buf[_pos + 1] != (byte)'u' || _buf[_pos + 2] != (byte)'l' || _buf[_pos + 3] != (byte)'l')
            {
                throw new SaveJsonFormatException("Invalid literal at byte " + _pos + ".");
            }

            _pos += 4;
        }

        /// <summary>Returns true (and consumes the literal) when the next value is <c>null</c>.</summary>
        public bool TryNull()
        {
            SkipWs();
            if (_pos < _len && _buf[_pos] == (byte)'n')
            {
                ConsumeNull();
                return true;
            }

            return false;
        }

        /// <summary>Skips any value (object, array, string, number, literal).</summary>
        public void SkipValue()
        {
            SkipWs();
            byte b = Peek();
            switch (b)
            {
                case (byte)'"':
                    SkipString();
                    return;
                case (byte)'{':
                case (byte)'[':
                    {
                        int depth = 0;
                        while (_pos < _len)
                        {
                            byte c = _buf[_pos];
                            if (c == (byte)'"')
                            {
                                SkipString();
                                continue;
                            }

                            _pos++;
                            if (c == (byte)'{' || c == (byte)'[')
                            {
                                depth++;
                            }
                            else if (c == (byte)'}' || c == (byte)']')
                            {
                                depth--;
                                if (depth == 0)
                                {
                                    return;
                                }
                            }
                        }

                        throw new SaveJsonFormatException("Unterminated JSON container.");
                    }

                default:
                    while (_pos < _len)
                    {
                        byte c = _buf[_pos];
                        if (c == (byte)',' || c == (byte)'}' || c == (byte)']' || c == (byte)' ' || c == (byte)'\n' || c == (byte)'\r' || c == (byte)'\t')
                        {
                            break;
                        }

                        _pos++;
                    }

                    return;
            }
        }

        private void SkipString()
        {
            _pos++; // opening quote
            while (_pos < _len)
            {
                byte c = _buf[_pos++];
                if (c == (byte)'"')
                {
                    return;
                }

                if (c == (byte)'\\')
                {
                    _pos++;
                }
            }

            throw new SaveJsonFormatException("Unterminated JSON string.");
        }

        private string DecodeString(int start, int length)
        {
            // ASCII fast path (most save strings): one allocation, char-by-char copy; UTF-8 fallback otherwise.
            byte[] buf = _buf;
            int end = start + length;
            int i = start;
            while (i < end && buf[i] < 0x80)
            {
                i++;
            }

            if (i == end)
            {
                return string.Create(length, (buf, start), static (span, state) =>
                {
                    byte[] src = state.buf;
                    int s = state.start;
                    for (int k = 0; k < span.Length; k++)
                    {
                        span[k] = (char)src[s + k];
                    }
                });
            }

            return Encoding.UTF8.GetString(buf, start, length);
        }

        private string? ReadStringValue()
        {
            SkipWs();
            byte b = Peek();
            if (b == (byte)'n')
            {
                ConsumeNull();
                return null;
            }

            if (b != (byte)'"')
            {
                // Non-string scalar: lenient numeric/boolean-as-string reads only. Containers are a wrong-kind value:
                // throw so the caller's mark/restore/skip path rewinds and skips the whole value intact.
                bool scalarStart = (b >= (byte)'0' && b <= (byte)'9') || b == (byte)'-' || b == (byte)'+' || b == (byte)'t' || b == (byte)'f';
                if (!scalarStart)
                {
                    throw new SaveJsonFormatException("Expected string value at byte " + _pos + ".");
                }

                int start = _pos;
                while (_pos < _len)
                {
                    byte c = _buf[_pos];
                    if (c == (byte)',' || c == (byte)'}' || c == (byte)']' || c == (byte)' ' || c == (byte)'\n' || c == (byte)'\r' || c == (byte)'\t')
                    {
                        break;
                    }

                    if (c == (byte)'{' || c == (byte)'[' || c == (byte)'"' || c == (byte)':')
                    {
                        throw new SaveJsonFormatException("Expected string value at byte " + _pos + ".");
                    }

                    _pos++;
                }

                if (_pos == start)
                {
                    throw new SaveJsonFormatException("Expected string value at byte " + _pos + ".");
                }

                return DecodeString(start, _pos - start);
            }

            _pos++;
            int runStart = _pos;
            while (_pos < _len)
            {
                byte c = _buf[_pos];
                if (c == (byte)'"')
                {
                    string fast = DecodeString(runStart, _pos - runStart);
                    _pos++;
                    return fast;
                }

                if (c == (byte)'\\')
                {
                    break;
                }

                _pos++;
            }

            if (_pos >= _len)
            {
                throw new SaveJsonFormatException("Unterminated JSON string.");
            }

            // Escaped string: decode the prefix then the escape sequences.
            var sb = new StringBuilder();
            sb.Append(DecodeString(runStart, _pos - runStart));
            while (_pos < _len)
            {
                byte c = _buf[_pos++];
                if (c == (byte)'"')
                {
                    return sb.ToString();
                }

                if (c != (byte)'\\')
                {
                    int segStart = _pos - 1;
                    while (_pos < _len && _buf[_pos] != (byte)'"' && _buf[_pos] != (byte)'\\')
                    {
                        _pos++;
                    }

                    sb.Append(Encoding.UTF8.GetString(_buf, segStart, _pos - segStart));
                    continue;
                }

                if (_pos >= _len)
                {
                    throw new SaveJsonFormatException("Unterminated escape.");
                }

                byte e = _buf[_pos++];
                switch (e)
                {
                    case (byte)'"': sb.Append('"'); break;
                    case (byte)'\\': sb.Append('\\'); break;
                    case (byte)'/': sb.Append('/'); break;
                    case (byte)'b': sb.Append('\b'); break;
                    case (byte)'f': sb.Append('\f'); break;
                    case (byte)'n': sb.Append('\n'); break;
                    case (byte)'r': sb.Append('\r'); break;
                    case (byte)'t': sb.Append('\t'); break;
                    case (byte)'u':
                        if (_pos + 4 > _len)
                        {
                            throw new SaveJsonFormatException("Truncated \\u escape.");
                        }

                        int code = 0;
                        for (int i = 0; i < 4; i++)
                        {
                            int h = Hex(_buf[_pos++]);
                            code = (code << 4) | h;
                        }

                        sb.Append((char)code);
                        break;
                    default:
                        throw new SaveJsonFormatException("Invalid escape at byte " + _pos + ".");
                }
            }

            throw new SaveJsonFormatException("Unterminated JSON string.");

            static int Hex(byte h)
            {
                if (h >= (byte)'0' && h <= (byte)'9') return h - '0';
                if (h >= (byte)'a' && h <= (byte)'f') return h - 'a' + 10;
                if (h >= (byte)'A' && h <= (byte)'F') return h - 'A' + 10;
                throw new SaveJsonFormatException("Invalid hex digit in \\u escape.");
            }
        }

        public string? ReadString() => ReadStringValue();

        public string? ReadNullableString()
        {
            SkipWs();
            return Peek() == (byte)'n' ? NullString() : ReadStringValue();

            string? NullString()
            {
                ConsumeNull();
                return null;
            }
        }

        /// <summary>Reads a boolean or a lenient string/number literal ("true"/"false"/0/1).</summary>
        public bool ReadBool()
        {
            SkipWs();
            byte b = Peek();
            if (b == (byte)'t')
            {
                if (_pos + 4 <= _len && _buf[_pos + 1] == (byte)'r' && _buf[_pos + 2] == (byte)'u' && _buf[_pos + 3] == (byte)'e')
                {
                    _pos += 4;
                    return true;
                }
            }
            else if (b == (byte)'f')
            {
                if (_pos + 5 <= _len && _buf[_pos + 1] == (byte)'a' && _buf[_pos + 2] == (byte)'l' && _buf[_pos + 3] == (byte)'s' && _buf[_pos + 4] == (byte)'e')
                {
                    _pos += 5;
                    return false;
                }
            }
            else if (b == (byte)'"')
            {
                string? text = ReadStringValue();
                return text == "true" || text == "True" || text == "1";
            }

            // Numeric literal (0 / 1).
            long n = ReadInt64();
            return n != 0;
        }

        private ReadOnlySpan<byte> ReadNumberSpan()
        {
            SkipWs();
            int start = _pos;
            if (_pos < _len && (_buf[_pos] == (byte)'-' || _buf[_pos] == (byte)'+'))
            {
                _pos++;
            }

            while (_pos < _len)
            {
                byte c = _buf[_pos];
                if ((c >= (byte)'0' && c <= (byte)'9') || c == (byte)'.' || c == (byte)'e' || c == (byte)'E' || c == (byte)'-' || c == (byte)'+')
                {
                    _pos++;
                }
                else
                {
                    break;
                }
            }

            if (_pos == start)
            {
                throw new SaveJsonFormatException("Expected number at byte " + _pos + ".");
            }

            return _buf.AsSpan(start, _pos - start);
        }

        public long ReadInt64()
        {
            SkipWs();
            byte b = Peek();
            if (b == (byte)'"')
            {
                return long.Parse(ReadStringValue() ?? "0", System.Globalization.CultureInfo.InvariantCulture);
            }

            ReadOnlySpan<byte> span = ReadNumberSpan();
            if (Utf8Parser.TryParse(span, out long value, out int consumed) && consumed == span.Length)
            {
                return value;
            }

            // Integral value written with fraction/exponent (e.g. 1.0): parse as double then convert.
            return (long)double.Parse(Encoding.UTF8.GetString(span), System.Globalization.CultureInfo.InvariantCulture);
        }

        public ulong ReadUInt64()
        {
            SkipWs();
            if (Peek() == (byte)'"')
            {
                return ulong.Parse(ReadStringValue() ?? "0", System.Globalization.CultureInfo.InvariantCulture);
            }

            ReadOnlySpan<byte> span = ReadNumberSpan();
            if (Utf8Parser.TryParse(span, out ulong value, out int consumed) && consumed == span.Length)
            {
                return value;
            }

            return (ulong)double.Parse(Encoding.UTF8.GetString(span), System.Globalization.CultureInfo.InvariantCulture);
        }

        public float ReadSingle()
        {
            SkipWs();
            if (Peek() == (byte)'"')
            {
                return float.Parse(ReadStringValue() ?? "NaN", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
            }

            ReadOnlySpan<byte> span = ReadNumberSpan();
            if (Utf8Parser.TryParse(span, out float value, out int consumed) && consumed == span.Length)
            {
                return value;
            }

            throw new SaveJsonFormatException("Invalid Single at byte " + _pos + ".");
        }

        public double ReadDouble()
        {
            SkipWs();
            if (Peek() == (byte)'"')
            {
                return double.Parse(ReadStringValue() ?? "NaN", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
            }

            ReadOnlySpan<byte> span = ReadNumberSpan();
            if (Utf8Parser.TryParse(span, out double value, out int consumed) && consumed == span.Length)
            {
                return value;
            }

            throw new SaveJsonFormatException("Invalid Double at byte " + _pos + ".");
        }

        public Guid ReadGuid()
        {
            SkipWs();
            if (Peek() == (byte)'"')
            {
                return Guid.Parse(ReadStringValue() ?? Guid.Empty.ToString());
            }

            // Object form {"a":..,"b":..,"c":..,"d":..} is never produced; fall back to string parse failure.
            throw new SaveJsonFormatException("Invalid Guid at byte " + _pos + ".");
        }

        public byte ReadByte() => (byte)ReadUInt64();

        /// <summary>Skips whitespace and returns the first byte of the next value ('{', '[', '"', 't', 'f', 'n', digit, '-').</summary>
        public char PeekKind()
        {
            SkipWs();
            return (char)Peek();
        }

        /// <summary>Reads a JSON number as int (when it fits), long or double (for values in dynamic 'object' slots).</summary>
        public object ReadDynamicNumber()
        {
            ReadOnlySpan<byte> span = ReadNumberSpan();
            string text = Encoding.UTF8.GetString(span);
            if (text.IndexOf('.') < 0 && text.IndexOf('e') < 0 && text.IndexOf('E') < 0)
            {
                if (long.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long l))
                {
                    if (l >= int.MinValue && l <= int.MaxValue) return (int)l;
                    return l;
                }
            }

            return double.Parse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
        }    }
}
