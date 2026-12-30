// Minimal stand-in for Newtonsoft.Json.Linq used by the baked catalog generated source in tests.
// The real generated project resolves Newtonsoft.Json.dll next to StardewModdingAPI.dll; the test stub
// compiles into StardewModdingAPI.dll so generated JToken.Parse calls compile and produce JObject/JArray
// shaped values at runtime.
using System.Text.Json;

namespace Newtonsoft.Json.Linq
{
    public class JToken
    {
        private readonly string _rawJson;

        protected JToken(string rawJson)
        {
            _rawJson = rawJson;
        }

        public static JToken Parse(string json)
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement.Clone();
            return root.ValueKind switch
            {
                JsonValueKind.Object => new JObject(root, json),
                JsonValueKind.Array => new JArray(root, json),
                _ => new JValue(root, json),
            };
        }

        public override string ToString() => _rawJson;

        internal static JToken From(JsonElement element) => Parse(element.GetRawText());
    }

    public sealed class JObject : JToken
    {
        private readonly JsonElement _element;

        internal JObject(JsonElement element, string rawJson)
            : base(rawJson)
        {
            _element = element;
        }

        public JToken? this[string key]
        {
            get
            {
                foreach (JsonProperty property in _element.EnumerateObject())
                {
                    if (property.Name == key)
                        return JToken.From(property.Value);
                }

                return null;
            }
        }
    }

    public sealed class JArray : JToken
    {
        private readonly JsonElement _element;

        internal JArray(JsonElement element, string rawJson)
            : base(rawJson)
        {
            _element = element;
        }

        public int Count => _element.GetArrayLength();

        public JToken this[int index] => JToken.From(_element[index]);
    }

    public sealed class JValue : JToken
    {
        public JValue(JsonElement element, string rawJson)
            : base(rawJson)
        {
            Value = element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.Number when element.TryGetInt64(out long integral) => integral,
                JsonValueKind.Number => element.GetDouble(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            };
        }

        public object? Value { get; }
    }
}
