using System.Reflection;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Kemra.Api.Endpoints;

/// <summary>
/// OpenAPI schema transformer for <see cref="Optional{T}"/> properties. The runtime converter
/// (<see cref="OptionalJsonConverterFactory"/>) intentionally has no JSON-schema description, so
/// the exporter emits an empty schema for each property. This transformer replaces that empty
/// schema with the underlying JSON type and explicit nullability. It does not affect runtime
/// deserialization or serialization.
/// </summary>
public sealed class OptionalOpenApiSchemaTransformer : IOpenApiSchemaTransformer
{
    private static readonly HashSet<string> ClearableStringProperties = new(StringComparer.Ordinal)
    {
        "brand",
        "description",
        "seoTitle",
        "seoDescription",
        "seoHandle",
        "tags"
    };

    public Task TransformAsync(
        OpenApiSchema schema,
        OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken)
    {
        if (context.JsonPropertyInfo is null)
        {
            // Every PATCH field is optional; no field is required by the payload contract.
            if (context.JsonTypeInfo.Type == typeof(AdminPatchProductRequest))
            {
                schema.Required?.Clear();
            }

            return Task.CompletedTask;
        }

        if (context.JsonPropertyInfo.AttributeProvider is not PropertyInfo property
            || (property.DeclaringType != typeof(AdminPatchProductRequest)
                && property.DeclaringType != typeof(AdminSaveDiscountRequest))
            || !TryGetOptionalValueType(context.JsonPropertyInfo.PropertyType, out var valueType)
            || !TryMapValueType(valueType, out var schemaType))
        {
            return Task.CompletedTask;
        }

        var allowsNull = Nullable.GetUnderlyingType(valueType) is not null
            || (valueType == typeof(string) && ClearableStringProperties.Contains(context.JsonPropertyInfo.Name));

        schema.Type = allowsNull ? schemaType | JsonSchemaType.Null : schemaType;
        schema.Default = null;

        // The exporter marks custom-converter schemas with x-schema-id. Without removal,
        // ASP.NET Core would replace these property schemas with shared $refs (for example,
        // OptionalOfdecimal) and collapse non-null Price with clearable CompareAtPrice.
        schema.Metadata?.Remove("x-schema-id");
        return Task.CompletedTask;
    }

    private static bool TryGetOptionalValueType(Type propertyType, out Type valueType)
    {
        if (propertyType.IsGenericType
            && propertyType.GetGenericTypeDefinition() == typeof(Optional<>))
        {
            valueType = propertyType.GetGenericArguments()[0];
            return true;
        }

        valueType = typeof(object);
        return false;
    }

    private static bool TryMapValueType(Type valueType, out JsonSchemaType schemaType)
    {
        var underlyingType = Nullable.GetUnderlyingType(valueType) ?? valueType;
        if (underlyingType == typeof(string))
        {
            schemaType = JsonSchemaType.String;
            return true;
        }

        if (underlyingType == typeof(int))
        {
            schemaType = JsonSchemaType.Integer;
            return true;
        }

        if (underlyingType == typeof(decimal))
        {
            schemaType = JsonSchemaType.Number;
            return true;
        }

        schemaType = default;
        return false;
    }
}
