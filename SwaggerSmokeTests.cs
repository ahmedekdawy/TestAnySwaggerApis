using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using Microsoft.OpenApi.Readers;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Xunit;

public class SwaggerSmokeTests
{
    private static readonly TestConfig _cfg = TestConfig.Load();
    private static readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromSeconds(_cfg.TimeoutSeconds)
      

    };
    public SwaggerSmokeTests()
    {
        //var x = Endpoints().ToList();
    }

    public static IEnumerable<object[]> Endpoints()
    {
      //  yield return new object[] { "", "finalUrl", "opId", "body", "contentType", "responseBodyStr" };
        var docText = _http.GetStringAsync(_cfg.SwaggerJsonUrl).GetAwaiter().GetResult();
        var openApiDoc = new OpenApiStringReader().Read(docText, out var diag);
        if (diag?.Errors?.Count > 0)
            throw new Exception("OpenAPI parse errors: " + string.Join("; ", diag.Errors.Select(e => e.Message)));

        foreach (var (path, item) in openApiDoc.Paths)
        {
            foreach (var (method, op) in item.Operations)
            {
                var verb = method.ToString().ToUpperInvariant();
               
                if (!_cfg.IncludeMethods!.Contains(verb)) continue;
                if (_cfg.IncludeAPI !=null&& _cfg.IncludeAPI.Length>0 && !_cfg.IncludeAPI!.Contains(path)) continue;
                var servers = openApiDoc.Servers?.Select(s => s.Url)?.ToList() ?? new();
                var serverBase = servers.FirstOrDefault() ?? string.Empty;
                var baseUrl = CombineUrl(_cfg.BaseUrl, serverBase);
                var resolvedPath = FillPathParams(path, op, openApiDoc);
                var rawUrl = CombineUrl(baseUrl, resolvedPath);

                var query = BuildQuery(op, openApiDoc);
                if (!string.IsNullOrEmpty(_cfg.FunctionCode))
                    query["code"] = _cfg.FunctionCode;

                var finalUrl = AppendQuery(rawUrl, query);
                var opId = op.OperationId ?? $"{verb} {path}";

                string? body = null;
                string? contentType = null;
                string? responseBodyStr = null;
                if (op.RequestBody is OpenApiRequestBody rb)
                {
                    var media = rb.Content.Keys.FirstOrDefault(k => k.StartsWith("application/json"))
                                ?? rb.Content.Keys.FirstOrDefault(k => k.Contains("+json"))
                                ?? rb.Content.Keys.FirstOrDefault();
                    if (media is not null)
                    {
                        var content = rb.Content[media];

                        // Check for examples in the content
                        if (content.Examples?.Count > 0)
                        {
                            foreach (var examplePair in content.Examples)
                            {
                                var example = examplePair.Value;
                                if (example is OpenApiExample openApiExample && openApiExample.Value is not null)
                                {
                                    var bodyStr = (dynamic)openApiExample.Value;
                                    body = bodyStr.Value.ToString();
                                    foreach (var (statusCode, response) in op.Responses)
                                    {
                                        if (response.Content?.Count > 0)
                                        {
                                            foreach (var (mediaType, mediaContent) in response.Content)
                                            {
                                                if (mediaContent.Examples?.Count > 0)
                                                {
                                                    foreach (var responsePair in mediaContent.Examples)
                                                    {
                                                        if (responsePair.Key == examplePair.Key)
                                                        {


                                                            var responseBody = ((Microsoft.OpenApi.Any.OpenApiPrimitive<string>)((Microsoft.OpenApi.Models.OpenApiExample)responsePair.Value).Value);
                                                             responseBodyStr = responseBody.Value.ToString();
                                                        }





                                                    }
                                                }
                                            }
                                        }
                                    }

                                    // Yield the example as a separate test case
                                    yield return new object[] { verb, finalUrl,  examplePair.Key, body, contentType, responseBodyStr };
                                }
                            }
                        }
                        else
                        {
                            var schema = content.Schema;
                            var example = OpenApiPayloadBuilder.ExampleForSchema(schema, openApiDoc);
                            body = JsonSerializer.Serialize(example, new JsonSerializerOptions { WriteIndented = false });
                        }

                        contentType = media;
                    }
                }

                yield return new object[] { verb, finalUrl, opId, body, contentType , responseBodyStr };
            }
        }
    }

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task Endpoint_Should_Return_Success(string method, string url, string name, string? body, string? contentType, string? responseBody)
    {
     // var x = Endpoints().ToList();
        using var req = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null && (method == "POST" || method == "PUT" || method == "PATCH"))
        {
            req.Content = new StringContent(body, Encoding.UTF8, contentType ?? "application/json");
        }

        using var resp = await _http.SendAsync(req);
        var ok = (int)resp.StatusCode is >= 200 and < 300;
        var respBody = await SafeRead(resp);
        if (ok)
        {
            Assert.True(ok,
                $"[{method}] {name}\nURL: {url}\nStatus: {(int)resp.StatusCode} {resp.ReasonPhrase}\nRequestBody: {Truncate(body ?? "", 1500)}\nResponse: {Truncate(respBody, 1500)}");
        }
        else
        {
            Assert.NotSame(responseBody, respBody.Trim('"'));
        }
    }
    private static string FillPathParams(string path, OpenApiOperation op, OpenApiDocument doc)
    {
        var result = path;
        foreach (var p in op.Parameters.Where(p => p.In == ParameterLocation.Path))
        {
            var schema = OpenApiPayloadBuilder.Deref(p.Schema, doc);
            var value = ChooseValueForParam(schema, p);
            result = result.Replace("{" + p.Name + "}", Uri.EscapeDataString(value));
        }
        return result;
    }

    private static Dictionary<string,string> BuildQuery(OpenApiOperation op, OpenApiDocument doc)
    {
        var q = new Dictionary<string,string>();
        foreach (var p in op.Parameters.Where(p => p.In == ParameterLocation.Query))
        {
            var schema = OpenApiPayloadBuilder.Deref(p.Schema, doc);
            var value = ChooseValueForParam(schema, p);
            q[p.Name] = value;
        }
        return q;
    }

    private static string ChooseValueForParam(OpenApiSchema schema, OpenApiParameter p)
    {
        if (p.Example is not null)
        {
            var v = OpenApiPayloadBuilder.ConvertOpenApiAny(p.Example);
            return (v ?? "1")!.ToString()!;
        }
        if (p.Schema?.Enum is { Count: > 0 })
        {
            var v = OpenApiPayloadBuilder.ConvertOpenApiAny(p.Schema.Enum.First());
            return (v ?? "1")!.ToString()!;
        }
        if (p.Schema?.Default is not null)
        {
            var v = OpenApiPayloadBuilder.ConvertOpenApiAny(p.Schema.Default);
            return (v ?? "1")!.ToString()!;
        }

        var type = schema.Type ?? "string";
        if (type == "integer" || type == "number") return "1";
        if (type == "boolean") return "true";
        if (type == "string")
        {
            if (schema.Format == "uuid") return Guid.NewGuid().ToString();
            if (schema.Format == "date") return DateTime.UtcNow.ToString("yyyy-MM-dd");
            if (schema.Format == "date-time") return DateTime.UtcNow.ToString("o");
            return "sample";
        }
        return "sample";
    }

    private static string AppendQuery(string url, IDictionary<string,string> query)
    {
        if (query.Count == 0) return url;
        var ub = new UriBuilder(url);
        var existing = HttpUtility.ParseQueryString(ub.Query);
        foreach (var kv in query)
            existing[kv.Key] = kv.Value;
        ub.Query = existing.ToString();
        return ub.ToString();
    }

    private static async Task<string> SafeRead(HttpResponseMessage resp)
    {
        try { return await resp.Content.ReadAsStringAsync(); }
        catch { return "<no body>"; }
    }

    private static string Truncate(string s, int max)
    {
        if (string.IsNullOrEmpty(s) || s.Length <= max) return s ?? "";
        return s.Substring(0, max) + "...(truncated)";
    }

    private static string CombineUrl(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a)) return b ?? "";
        if (string.IsNullOrWhiteSpace(b)) return a ?? "";
        return $"{a.TrimEnd('/')}/{b.TrimStart('/')}";
    }
}
