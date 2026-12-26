using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Checkme.API;

/// <summary>
/// Shapes the generated OpenAPI document (<c>/openapi/v2.json</c>, committed as <c>docs/openapi-v2.json</c>) so it
/// says what the API does (api-v2.md), for clients generated from it:
/// <list type="bullet">
/// <item>An optional field of a wire shape (a nullable member of a record in Contracts.cs or StoreContracts.cs) is not required and not
/// <c>null</c>: responses leave absent fields out, and requests may leave them out. A nullable member that the
/// API needs anyway carries <see cref="RequiredAttribute"/> and stays required.</item>
/// <item>Every <c>/api/v2</c> operation lists the problem documents of the HTTP edge: <c>429</c>, and <c>413</c>
/// where it takes a body.</item>
/// <item>A picture's body, in and out, is <c>image/jpeg</c> or <c>image/webp</c>.</item>
/// <item>The event stream is described as <c>text/event-stream</c>.</item>
/// <item>The <c>ETag</c> of a store is described on its <c>200</c> and <c>304</c>.</item>
/// <item>The document carries no <c>servers</c> entry (it would name whichever host served it) and a title taken from <see cref="BrandingOptions"/>.</item>
/// </list>
/// </summary>
public static class OpenApiContract
{
    public const string DocumentName = "v2";

    public static IServiceCollection AddCheckmeOpenApi(this IServiceCollection services) =>
        services.AddOpenApi(DocumentName, options =>
        {
            options.AddDocumentTransformer((document, context, _) =>
            {
                document.Info = new OpenApiInfo
                {
                    Title = context.ApplicationServices.ServiceTitle(),
                    Version = "2",
                    Description = "Shared checklists and stores. The contract in prose is docs/api-v2.md and docs/stores-v2.md.",
                };
                document.Servers = [];
                return Task.CompletedTask;
            });
            options.AddSchemaTransformer(OptionalFields);
            options.AddOperationTransformer(PictureBodies); // before EdgeProblems, which looks for a body
            options.AddOperationTransformer(EdgeProblems);
            options.AddOperationTransformer(EventStream);
            options.AddOperationTransformer(StoreETag);
            options.AddDocumentTransformer(NoNullInWireShapes);
        });

    private static Task OptionalFields(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken _)
    {
        var type = context.JsonTypeInfo.Type;

        // Nullable enums used by request shapes add a null member to the shared enum schema.
        if (type.IsEnum || Nullable.GetUnderlyingType(type)?.IsEnum == true)
        {
            schema.Enum = schema.Enum?.Where(value => value is not null).ToList();
            return Task.CompletedTask;
        }

        if (type.Namespace != typeof(OpenApiContract).Namespace || schema.Properties is null)
        {
            return Task.CompletedTask;
        }

        foreach (var property in context.JsonTypeInfo.Properties)
        {
            if (!IsNullable(property.PropertyType, property.AttributeProvider)
                || !schema.Properties.TryGetValue(property.Name, out var propertySchema))
            {
                continue;
            }

            var required = property.AttributeProvider?.IsDefined(typeof(RequiredAttribute), inherit: true) == true;
            if (!required)
            {
                schema.Required?.Remove(property.Name);
            }
        }

        return Task.CompletedTask;
    }

    private static bool IsNullable(Type type, ICustomAttributeProvider? member)
    {
        if (Nullable.GetUnderlyingType(type) is not null)
        {
            return true;
        }

        if (type.IsValueType)
        {
            return false;
        }

        var info = member switch
        {
            PropertyInfo p => new NullabilityInfoContext().Create(p).ReadState,
            ParameterInfo p => new NullabilityInfoContext().Create(p).ReadState,
            _ => NullabilityState.Unknown,
        };
        return info == NullabilityState.Nullable;
    }

    /// <summary>
    /// Runs after the schema transformers, once nullable references have become <c>oneOf: [null, $ref]</c>: every
    /// property of a wire shape loses its <c>null</c> (the API never writes one; an absent field is left out).
    /// </summary>
    private static Task NoNullInWireShapes(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken _)
    {
        foreach (var (name, component) in document.Components?.Schemas ?? new Dictionary<string, IOpenApiSchema>())
        {
            if (component is OpenApiSchema { Properties: { } properties }
                && typeof(OpenApiContract).Assembly.GetType($"{typeof(OpenApiContract).Namespace}.{name}") is not null)
            {
                foreach (var key in properties.Keys.ToList())
                {
                    properties[key] = WithoutNull(properties[key]);
                }
            }
        }

        return Task.CompletedTask;
    }

    /// <summary><c>type: [null, X]</c> becomes <c>type: X</c>; <c>oneOf: [null, $ref]</c> becomes the reference.</summary>
    private static IOpenApiSchema WithoutNull(IOpenApiSchema propertySchema)
    {
        if (propertySchema is not OpenApiSchema inline)
        {
            return propertySchema;
        }

        if (inline.OneOf is { Count: > 0 } oneOf)
        {
            var rest = oneOf.Where(s => s is not OpenApiSchema { Type: JsonSchemaType.Null }).ToList();
            if (rest.Count == 1)
            {
                return rest[0];
            }

            inline.OneOf = rest;
        }

        if (inline.Type is { } t)
        {
            inline.Type = t & ~JsonSchemaType.Null;
        }

        return inline;
    }

    private static Task EdgeProblems(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken _)
    {
        if (context.Description.RelativePath?.StartsWith("api/v2/", StringComparison.Ordinal) != true)
        {
            return Task.CompletedTask;
        }

        var problems = new List<(string Status, string Description)>();
        if (operation.RequestBody is not null)
        {
            problems.Add(("413", $"Request body larger than {(operation.OperationId == "PutPicture" ? "1 MB" : "256 KB")}."));
        }

        problems.Add(("429", "Rate limit for this client exceeded; see Retry-After."));
        operation.Responses ??= [];
        foreach (var (status, description) in problems)
        {
            operation.Responses.TryAdd(status, new OpenApiResponse
            {
                Description = description,
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/problem+json"] = new()
                    {
                        Schema = new OpenApiSchemaReference("ProblemDetails", context.Document),
                    },
                },
            });
        }

        return Task.CompletedTask;
    }

    /// <summary>The bytes of a picture (api-v2.md, Pictures), not JSON.</summary>
    private static Task PictureBodies(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken _)
    {
        if (operation.OperationId == "PutPicture")
        {
            operation.RequestBody = new OpenApiRequestBody { Required = true, Content = PictureContent() };
        }
        else if (operation.OperationId == "GetPicture"
            && operation.Responses?.TryGetValue("200", out var ok) == true && ok is OpenApiResponse response)
        {
            response.Content = PictureContent();
        }

        return Task.CompletedTask;

        static Dictionary<string, OpenApiMediaType> PictureContent() => new[] { "image/jpeg", "image/webp" }.ToDictionary(
            type => type,
            _ => new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" } });
    }

    /// <summary>The store's version travels as <c>ETag</c> too (stores-v2.md).</summary>
    private static Task StoreETag(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken _)
    {
        if (operation.OperationId == "GetStore")
        {
            foreach (var status in new[] { "200", "304" })
            {
                if (operation.Responses?.TryGetValue(status, out var found) == true && found is OpenApiResponse response)
                {
                    response.Headers = new Dictionary<string, IOpenApiHeader>
                    {
                        ["ETag"] = new OpenApiHeader
                        {
                            Description = "The store's version in double quotes.",
                            Schema = new OpenApiSchema { Type = JsonSchemaType.String },
                        },
                    };
                }
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>The event stream's <c>200</c> is <c>text/event-stream</c> (api-v2.md), not JSON.</summary>
    private static Task EventStream(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken _)
    {
        if (operation.OperationId == "ListEvents" && operation.Responses?.TryGetValue("200", out var ok) == true
            && ok is OpenApiResponse response)
        {
            response.Description = "Server-sent events: `event: version` with `data: {\"version\":N}` on connect and after "
                + "every change; a comment line every 25 s as heartbeat.";
            response.Content = new Dictionary<string, OpenApiMediaType>
            {
                ["text/event-stream"] = new() { Schema = new OpenApiSchema { Type = JsonSchemaType.String } },
            };
        }

        return Task.CompletedTask;
    }
}
