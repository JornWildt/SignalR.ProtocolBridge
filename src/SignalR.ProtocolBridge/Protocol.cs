using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;

namespace SignalR.ProtocolBridge
{
    internal sealed class MessageFramer
    {
        private readonly MemoryStream buffer = new MemoryStream();
        private readonly int limit;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        internal MessageFramer(int limit) { this.limit = limit; }

        internal IEnumerable<string> Feed(byte[] bytes, int count)
        {
            int start = 0;
            while (start < count)
            {
                int end = Array.IndexOf(bytes, (byte)30, start, count - start);
                int length = (end < 0 ? count : end) - start;
                if (buffer.Length + length > limit) throw new InvalidDataException("Message too large.");
                buffer.Write(bytes, start, length);
                if (end < 0) yield break;
                string record = Utf8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
                buffer.SetLength(0);
                yield return record;
                start = end + 1;
            }
        }
    }

    internal sealed class Json
    {
        private readonly HubConnectionOptions options;
        internal Json(HubConnectionOptions options) { this.options = options; }
        private JavaScriptSerializer Serializer() => new JavaScriptSerializer
        {
            MaxJsonLength = options.MaximumMessageSize,
            RecursionLimit = options.RecursionLimit
        };

        // Normalize application values only. Protocol field names are fixed.
        internal object Normalize(object value, int depth = 0)
        {
            if (depth > options.RecursionLimit) throw new InvalidDataException("Object nesting limit.");
            if (value == null || value is string || value.GetType().IsPrimitive ||
                value is decimal || value is Enum || value is Guid || value is Uri) return value;
            if (value is DateTime date) return date.ToString("O");
            if (value is DateTimeOffset offset) return offset.ToString("O");
            if (value is byte[] bytes) return Convert.ToBase64String(bytes);
            var fields = new Dictionary<string, object>();
            if (value is IDictionary map)
            {
                foreach (string key in map.Keys) fields.Add(key, Normalize(map[key], depth + 1));
                return fields;
            }
            if (value is IEnumerable list)
                return list.Cast<object>().Select(x => Normalize(x, depth + 1)).ToArray();
            foreach (var p in value.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
                if (p.GetGetMethod() != null && p.GetIndexParameters().Length == 0 &&
                    !p.IsDefined(typeof(ScriptIgnoreAttribute), true))
                    fields.Add(options.PropertyName(p.Name), Normalize(p.GetValue(value), depth + 1));
            return fields;
        }

        internal byte[] Encode(object message) => Encoding.UTF8.GetBytes(Serializer().Serialize(message) + "\x1e");

        internal Dictionary<string, object> Parse(string record)
        {
            try
            {
                var message = Serializer().DeserializeObject(record) as Dictionary<string, object>;
                if (message != null) return message;
            }
            catch (Exception) { }
            throw new InvalidDataException("Invalid JSON object.");
        }

        internal object ConvertValue(object value, Type type)
        {
            if (type == typeof(byte[]) && value is string data) return Convert.FromBase64String(data);
            return Serializer().ConvertToType(value, type);
        }

        internal void Handshake(string record)
        {
            var message = Parse(record);
            if (message.ContainsKey("error") || message.ContainsKey("type"))
                throw new InvalidDataException("Handshake rejected.");
        }
    }
}
