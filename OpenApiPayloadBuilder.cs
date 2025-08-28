using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using System.Text.Json;

public static class OpenApiPayloadBuilder
{
    public static object? ExampleForSchema(OpenApiSchema schema, OpenApiDocument doc, HashSet<string>? seen = null)
    {
        seen ??= new HashSet<string>();
        schema = Deref(schema, doc);

        if (schema.Example is not null)
        {
            try { return ConvertOpenApiAny(schema.Example); } catch {}
        }
        if (schema.Enum is { Count: > 0 })
        {
            return ConvertOpenApiAny(schema.Enum.First());
        }
        if (schema.Default is not null)
        {
            return ConvertOpenApiAny(schema.Default);
        }

        var key = schema.Reference is not null ? schema.Reference.Id : $"{schema.Type}:{schema.Format}:{schema.Title}";
        if (!string.IsNullOrEmpty(key))
        {
            if (seen.Contains(key)) return null;
            seen.Add(key);
        }

        if (schema.OneOf is { Count: > 0 })
        {
            var first = schema.OneOf.FirstOrDefault();
            if (first is not null) return ExampleForSchema(first, doc, seen);
        }
        if (schema.AnyOf is { Count: > 0 })
        {
            var first = schema.AnyOf.FirstOrDefault();
            if (first is not null) return ExampleForSchema(first, doc, seen);
        }
        if (schema.AllOf is { Count: > 0 })
        {
            var obj = new Dictionary<string, object?>();
            foreach (var part in schema.AllOf)
            {
                var ex = ExampleForSchema(part, doc, seen);
                if (ex is Dictionary<string, object?> dict)
                {
                    foreach (var kv in dict) obj[kv.Key] = kv.Value;
                }
            }
            return obj;
        }

        switch (schema.Type)
        {
            case "string":
                if (schema.Format == "date-time") return DateTime.UtcNow.ToString("o");
                if (schema.Format == "date") return DateTime.UtcNow.ToString("yyyy-MM-dd");
                if (schema.Format == "uuid") return Guid.NewGuid().ToString();
                if (schema.Format == "byte") return Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("sample"));
                if (schema.Format == "email") return "user@example.com";
                return "sample";
            case "integer":
            case "number":
                return 1;
            case "boolean":
                return true;
            case "array":
                if (schema.Items is null) return Array.Empty<object>();
                var item = ExampleForSchema(schema.Items, doc, seen);
                return new List<object?> { item };
            case "object":
            default:
                var result = new Dictionary<string, object?>();
                if (schema.Properties is not null)
                {
                    foreach (var p in schema.Properties)
                    {
                        var propName = p.Key;
                        var propSchema = Deref(p.Value, doc);
                        var value = ExampleForSchema(propSchema, doc, seen);
                        if (schema.Required?.Contains(propName) == true || value is not null)
                        {
                            result[propName] = value;
                        }
                    }
                }
                return result;
        }
    }

    public static OpenApiSchema Deref(OpenApiSchema schema, OpenApiDocument doc)
    {
        if (schema?.Reference is not null && schema.Reference.Type == ReferenceType.Schema)
        {
            var key = schema.Reference.Id;
            if (doc.Components.Schemas.TryGetValue(key, out var resolved))
            {
                return resolved;
            }
        }
        return schema;
    }

    public static object? ConvertOpenApiAny(IOpenApiAny any)
    {
        return any switch
        {
            OpenApiString s => s.Value,
            OpenApiInteger i => i.Value,
            OpenApiLong l => l.Value,
            OpenApiFloat f => f.Value,
            OpenApiDouble d => d.Value,
            OpenApiBoolean b => b.Value,
            OpenApiByte by => by.Value,
            OpenApiDate date => date.Value.ToString("yyyy-MM-dd"),
            OpenApiDateTime dt => dt.Value.ToString("o"),
            OpenApiPassword pw => pw.Value,
            OpenApiArray arr => arr.Select(ConvertOpenApiAny).ToList(),
            OpenApiObject obj => obj.ToDictionary(k => k.Key, v => ConvertOpenApiAny(v.Value)),
            _ => null
        };
    }
}
