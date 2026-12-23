using System;
using System.Globalization;
using System.Text;

namespace decrypt_spm.Core.Common
{
    /// <summary>
    /// Zero-dependency, InvariantCulture-safe JSON writer for netstandard2.0 / Tizen Mono compatibility.
    /// Eliminates comma mistakes and culture-dependent decimal separators.
    /// </summary>
    public sealed class JsonObjectBuilder
    {
        private readonly StringBuilder _sb;
        private bool _hasFields;

        public JsonObjectBuilder(int capacity = 256)
        {
            _sb = new StringBuilder(capacity);
            _sb.Append('{');
        }

        private void BeginField(string name)
        {
            if (_hasFields) _sb.Append(',');
            _hasFields = true;
            _sb.Append('"');
            AppendEscaped(_sb, name);
            _sb.Append("\":");
        }

        public JsonObjectBuilder Field(string name, string? value)
        {
            BeginField(name);
            if (value == null)
            {
                _sb.Append("null");
            }
            else
            {
                _sb.Append('"');
                AppendEscaped(_sb, value);
                _sb.Append('"');
            }
            return this;
        }

        public JsonObjectBuilder Field(string name, bool value)
        {
            BeginField(name);
            _sb.Append(value ? "true" : "false");
            return this;
        }

        public JsonObjectBuilder Field(string name, int value)
        {
            BeginField(name);
            _sb.Append(value.ToString(CultureInfo.InvariantCulture));
            return this;
        }

        public JsonObjectBuilder Field(string name, long value)
        {
            BeginField(name);
            _sb.Append(value.ToString(CultureInfo.InvariantCulture));
            return this;
        }

        public JsonObjectBuilder Field(string name, double value)
        {
            BeginField(name);
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                _sb.Append("null");
            }
            else
            {
                _sb.Append(value.ToString(CultureInfo.InvariantCulture));
            }
            return this;
        }

        public JsonObjectBuilder RawField(string name, string rawJsonValue)
        {
            BeginField(name);
            _sb.Append(string.IsNullOrEmpty(rawJsonValue) ? "null" : rawJsonValue);
            return this;
        }

        public override string ToString()
        {
            return _sb.ToString() + "}";
        }

        public static string Escape(string? s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new StringBuilder(s!.Length + 8);
            AppendEscaped(sb, s);
            return sb.ToString();
        }

        public static void AppendEscaped(StringBuilder sb, string? s)
        {
            if (string.IsNullOrEmpty(s)) return;
            foreach (char c in s!)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '\"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < ' ')
                        {
                            sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:x4}", (int)c);
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
        }
    }
}
