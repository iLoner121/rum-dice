using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RumDice.Framework;

[DataFileType("ReplyTable")]
[JsonConverter(typeof(Converter))]
internal sealed class ReplyTable {
    internal Dictionary<string, string?> Entries { get; } = new(StringComparer.Ordinal);

    private sealed class Converter : JsonConverter<ReplyTable> {
        public override ReplyTable ReadJson(JsonReader reader, Type type, ReplyTable? existing, bool hasExisting,
            JsonSerializer serializer) {
            if (JObject.Load(reader)["table"] is not JObject table)
                throw new JsonSerializationException("Invalid reply table");
            var result = new ReplyTable();
            foreach (var property in table.Properties())
                result.Entries.Add(property.Name, property.Value.Type == JTokenType.String ? (string?)property.Value : null);
            return result;
        }

        public override void WriteJson(JsonWriter writer, ReplyTable? value, JsonSerializer serializer) =>
            throw new NotSupportedException();
    }
}
