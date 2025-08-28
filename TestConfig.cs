using System.Text.Json;

public sealed record TestConfig(
    string BaseUrl,
    string SwaggerJsonUrl,
    string FunctionCode,
    string[]? IncludeMethods,
    int TimeoutSeconds = 60,
    string[]? IncludeAPI = null
)
{
    public static  TestConfig Load()
    {
        var json = File.ReadAllText("appsettings.json");
        var cfg = JsonSerializer.Deserialize<TestConfig>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                  ?? throw new InvalidOperationException("Cannot read appsettings.json");
        return cfg with
        {
            IncludeMethods = cfg.IncludeMethods is { Length: > 0 } ? cfg.IncludeMethods : new[] { "GET" },
            IncludeAPI = cfg.IncludeAPI is { Length: > 0 } ? cfg.IncludeAPI : [],
        };
    }
}
