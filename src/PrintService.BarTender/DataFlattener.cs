using System.Text.Json;

namespace PrintService.BarTender;

public static class DataFlattener
{
    public static Dictionary<string, string> Flatten(JsonElement data)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (data.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        FlattenObject(data, prefix: "", result);
        return result;
    }

    private static void FlattenObject(JsonElement element, string prefix, Dictionary<string, string> target)
    {
        foreach (var prop in element.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(prop.Name)) continue;
            var key = string.IsNullOrEmpty(prefix) ? prop.Name : $"{prefix}.{prop.Name}";

            switch (prop.Value.ValueKind)
            {
                case JsonValueKind.String:
                    target[key] = prop.Value.GetString() ?? "";
                    break;
                case JsonValueKind.Number:
                    target[key] = prop.Value.GetRawText();
                    break;
                case JsonValueKind.True:
                    target[key] = "true";
                    break;
                case JsonValueKind.False:
                    target[key] = "false";
                    break;
                case JsonValueKind.Null:
                    target[key] = "";
                    break;
                case JsonValueKind.Object:
                    FlattenObject(prop.Value, key, target);
                    break;
                case JsonValueKind.Array:
                case JsonValueKind.Undefined:
                    // Arrays and undefined values are skipped per protocol spec.
                    break;
            }
        }
    }
}
