using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace decrypt_spm.Core.Common
{
    /// <summary>
    /// Minimal allocation-free JSON scalar extractor handling escaped quotes, unicode escapes, and null literals.
    /// </summary>
    public static class JsonReader
    {
        public static string ExtractJsonValue(string json, string key)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key))
                return string.Empty;

            int len = json.Length;
            int i = 0;

            while (i < len)
            {
                if (json[i] != '"')
                {
                    i++;
                    continue;
                }

                string token = ReadJsonString(json, ref i);

                while (i < len && char.IsWhiteSpace(json[i])) i++;

                if (i >= len || json[i] != ':')
                {
                    continue;
                }

                i++; // consume ':'
                while (i < len && char.IsWhiteSpace(json[i])) i++;
                if (i >= len) return string.Empty;

                if (!string.Equals(token, key, StringComparison.Ordinal))
                {
                    continue;
                }

                if (json[i] == '"')
                {
                    return ReadJsonString(json, ref i);
                }

                if (json[i] == '{' || json[i] == '[')
                {
                    return string.Empty;
                }

                int start = i;
                while (i < len && json[i] != ',' && json[i] != '}' && json[i] != ']' && !char.IsWhiteSpace(json[i]))
                {
                    i++;
                }

                string raw = json.Substring(start, i - start).Trim();
                if (string.Equals(raw, "null", StringComparison.Ordinal))
                {
                    return string.Empty;
                }

                return raw;
            }

            return string.Empty;
        }

        public static List<string> ExtractJsonStringArray(string? json)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(json)) return result;

            int i = 0;
            int len = json!.Length;
            while (i < len && char.IsWhiteSpace(json[i])) i++;
            if (i >= len || json[i] != '[') return result;
            i++;

            while (i < len)
            {
                while (i < len && (char.IsWhiteSpace(json[i]) || json[i] == ',')) i++;
                if (i >= len || json[i] == ']') break;
                if (json[i] == '"')
                {
                    result.Add(ReadJsonString(json, ref i));
                }
                else
                {
                    i++;
                }
            }
            return result;
        }

        private static string ReadJsonString(string json, ref int index)
        {
            int len = json.Length;
            if (index >= len || json[index] != '"') return string.Empty;
            index++; // consume opening '"'

            var sb = new StringBuilder();
            while (index < len)
            {
                char c = json[index++];
                if (c == '"')
                {
                    return sb.ToString();
                }

                if (c == '\\' && index < len)
                {
                    char esc = json[index++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (index + 4 <= len &&
                                ushort.TryParse(json.Substring(index, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort code))
                            {
                                sb.Append((char)code);
                                index += 4;
                            }
                            break;
                        default:
                            sb.Append(esc);
                            break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }
    }
}
