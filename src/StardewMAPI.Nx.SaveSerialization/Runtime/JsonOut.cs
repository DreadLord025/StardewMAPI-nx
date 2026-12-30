#nullable enable
// Minimal allocation-free UTF-8 JSON writer (no System.Text.Json dependency: STJ is not in the trimmed
// game/AOT module set and does not fit the CALL26 .text budget). Compiled into the generated
// SaveSerialization helper assembly together with GeneratedSaveJson.g.cs.
using System;
using System.Buffers.Text;
using System.Text;

namespace StardewMAPI.Nx.SaveSerialization
{
    /// <summary>Growable UTF-8 JSON writer with direct primitive formatting.</summary>
    public sealed class JsonOut
    {
        private byte[] _buf;
        private int _len;
        private int _depth;
        private readonly int[] _counts = new int[JsonIn.MaxNesting + 1];
        private bool _afterKey;

        public JsonOut(int capacity = 1 << 16)
        {
            _buf = new byte[capacity < 64 ? 64 : capacity];
        }

        public int Length => _len;

        public byte[] ToArray()
        {
            var result = new byte[_len];
            Buffer.BlockCopy(_buf, 0, result, 0, _len);
            return result;
        }

        public ArraySegment<byte> Segment => new ArraySegment<byte>(_buf, 0, _len);

        private void Ensure(int extra)
        {
            if (_len + extra > _buf.Length)
            {
                int size = _buf.Length;
                while (size < _len + extra)
                {
                    size <<= 1;
                }

                Array.Resize(ref _buf, size);
            }
        }

        private void Raw(byte b)
        {
            Ensure(1);
            _buf[_len++] = b;
        }

        private void BeforeValue()
        {
            if (_afterKey)
            {
                _afterKey = false;
                return;
            }

            if (_depth > 0)
            {
                if (_counts[_depth] > 0)
                {
                    Raw((byte)',');
                }

                _counts[_depth]++;
            }
        }

        public void BeginObj()
        {
            if (_depth >= JsonIn.MaxNesting) throw new SaveJsonFormatException("JSON nesting too deep.");
            BeforeValue();
            Raw((byte)'{');
            _depth++;
            _counts[_depth] = 0;
        }

        public void EndObj()
        {
            _depth--;
            Raw((byte)'}');
        }

        public void BeginArr()
        {
            if (_depth >= JsonIn.MaxNesting) throw new SaveJsonFormatException("JSON nesting too deep.");
            BeforeValue();
            Raw((byte)'[');
            _depth++;
            _counts[_depth] = 0;
        }

        public void EndArr()
        {
            _depth--;
            Raw((byte)']');
        }

        /// <summary>Writes an object member name (must be followed by a value).</summary>
        public void Key(string key)
        {
            if (_depth > 0 && _counts[_depth] > 0)
            {
                Raw((byte)',');
            }

            if (_depth > 0)
            {
                _counts[_depth]++;
            }

            WriteStringRaw(key);
            Raw((byte)':');
            _afterKey = true;
        }

        public void Null()
        {
            BeforeValue();
            Ensure(4);
            _buf[_len++] = (byte)'n';
            _buf[_len++] = (byte)'u';
            _buf[_len++] = (byte)'l';
            _buf[_len++] = (byte)'l';
        }

        public void Bool(bool value)
        {
            BeforeValue();
            if (value)
            {
                Ensure(4);
                _buf[_len++] = (byte)'t';
                _buf[_len++] = (byte)'r';
                _buf[_len++] = (byte)'u';
                _buf[_len++] = (byte)'e';
            }
            else
            {
                Ensure(5);
                _buf[_len++] = (byte)'f';
                _buf[_len++] = (byte)'a';
                _buf[_len++] = (byte)'l';
                _buf[_len++] = (byte)'s';
                _buf[_len++] = (byte)'e';
            }
        }

        public void Int64(long value)
        {
            BeforeValue();
            Ensure(24);
            Utf8Formatter.TryFormat(value, _buf.AsSpan(_len), out int written);
            _len += written;
        }

        public void UInt64(ulong value)
        {
            BeforeValue();
            Ensure(24);
            Utf8Formatter.TryFormat(value, _buf.AsSpan(_len), out int written);
            _len += written;
        }

        public void Float(float value)
        {
            BeforeValue();
            Ensure(32);
            if (float.IsNaN(value) || float.IsInfinity(value))
            {
                // JSON has no NaN/Infinity: write as a string; the reader accepts both.
                Raw((byte)'"');
                string text = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                Ensure(text.Length);
                for (int i = 0; i < text.Length; i++)
                {
                    _buf[_len++] = (byte)text[i];
                }

                Raw((byte)'"');
                return;
            }

            if (!Utf8Formatter.TryFormat(value, _buf.AsSpan(_len), out int written))
            {
                string text = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                Ensure(text.Length);
                for (int i = 0; i < text.Length; i++)
                {
                    _buf[_len++] = (byte)text[i];
                }

                return;
            }

            _len += written;
        }

        public void Double(double value)
        {
            BeforeValue();
            Ensure(32);
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                Raw((byte)'"');
                string text = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                Ensure(text.Length);
                for (int i = 0; i < text.Length; i++)
                {
                    _buf[_len++] = (byte)text[i];
                }

                Raw((byte)'"');
                return;
            }

            if (!Utf8Formatter.TryFormat(value, _buf.AsSpan(_len), out int written))
            {
                string text = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                Ensure(text.Length);
                for (int i = 0; i < text.Length; i++)
                {
                    _buf[_len++] = (byte)text[i];
                }

                return;
            }

            _len += written;
        }

        public void Guid(Guid value)
        {
            BeforeValue();
            Ensure(40);
            Raw((byte)'"');
            Utf8Formatter.TryFormat(value, _buf.AsSpan(_len), out int written);
            _len += written;
            Raw((byte)'"');
        }

        /// <summary>Writes pre-formatted JSON (used to preserve unknown dynamic values verbatim).</summary>
        public void RawJson(string json)
        {
            BeforeValue();
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            Ensure(bytes.Length);
            Buffer.BlockCopy(bytes, 0, _buf, _len, bytes.Length);
            _len += bytes.Length;
        }

        public void Str(string? value)
        {
            BeforeValue();
            if (value is null)
            {
                // No trailing comma handling needed: BeforeValue already ran.
                Ensure(4);
                _buf[_len++] = (byte)'n';
                _buf[_len++] = (byte)'u';
                _buf[_len++] = (byte)'l';
                _buf[_len++] = (byte)'l';
                return;
            }

            WriteStringRaw(value);
        }

        private void WriteStringRaw(string value)
        {
            // Fast path: no characters needing escaping.
            bool needsEscape = false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c < 0x20 || c == '"' || c == '\\')
                {
                    needsEscape = true;
                    break;
                }
            }

            if (!needsEscape)
            {
                Ensure(value.Length * 3 + 2);
                _buf[_len++] = (byte)'"';
                _len += Encoding.UTF8.GetBytes(value, 0, value.Length, _buf, _len);
                _buf[_len++] = (byte)'"';
                return;
            }

            Ensure(value.Length * 6 + 2);
            _buf[_len++] = (byte)'"';
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '"':
                        _buf[_len++] = (byte)'\\';
                        _buf[_len++] = (byte)'"';
                        break;
                    case '\\':
                        _buf[_len++] = (byte)'\\';
                        _buf[_len++] = (byte)'\\';
                        break;
                    case '\n':
                        _buf[_len++] = (byte)'\\';
                        _buf[_len++] = (byte)'n';
                        break;
                    case '\r':
                        _buf[_len++] = (byte)'\\';
                        _buf[_len++] = (byte)'r';
                        break;
                    case '\t':
                        _buf[_len++] = (byte)'\\';
                        _buf[_len++] = (byte)'t';
                        break;
                    case '\b':
                        _buf[_len++] = (byte)'\\';
                        _buf[_len++] = (byte)'b';
                        break;
                    case '\f':
                        _buf[_len++] = (byte)'\\';
                        _buf[_len++] = (byte)'f';
                        break;
                    default:
                        if (c < 0x20)
                        {
                            _buf[_len++] = (byte)'\\';
                            _buf[_len++] = (byte)'u';
                            _buf[_len++] = (byte)'0';
                            _buf[_len++] = (byte)'0';
                            int hi = (c >> 4) & 0xF;
                            int lo = c & 0xF;
                            _buf[_len++] = (byte)(hi < 10 ? '0' + hi : 'a' + hi - 10);
                            _buf[_len++] = (byte)(lo < 10 ? '0' + lo : 'a' + lo - 10);
                        }
                        else if (c < 0x80)
                        {
                            _buf[_len++] = (byte)c;
                        }
                        else if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                        {
                            _len += Encoding.UTF8.GetBytes(value, i, 2, _buf, _len);
                            i++;
                        }
                        else if (char.IsSurrogate(c))
                        {
                            // Lone surrogate: write U+FFFD like JSON encoders do.
                            _buf[_len++] = 0xEF;
                            _buf[_len++] = 0xBF;
                            _buf[_len++] = 0xBD;
                        }
                        else
                        {
                            _len += Encoding.UTF8.GetBytes(value, i, 1, _buf, _len);
                        }

                        break;
                }
            }

            _buf[_len++] = (byte)'"';
        }
    }
}
