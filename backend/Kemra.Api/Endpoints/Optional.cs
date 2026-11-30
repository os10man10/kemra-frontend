using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kemra.Api.Endpoints;

/// <summary>
/// Presence-aware value for JSON Merge Patch. Explicitly distinguishes three states,
/// independent of whether <typeparamref name="T"/> is a reference or value type:
/// <list type="bullet">
/// <item><see cref="IsPresent"/> = false (absent): property not in JSON; <see cref="Value"/> is <see langword="default"/>.</item>
/// <item><see cref="IsPresent"/> = true, <see cref="IsNull"/> = true (explicit JSON null): clear nullable; reject required; <see cref="Value"/> is <see langword="default"/>.</item>
/// <item><see cref="IsPresent"/> = true, <see cref="IsNull"/> = false: non-null value; <see cref="Value"/> is the supplied value.</item>
/// </list>
/// <see cref="Value"/> is non-null only when <see cref="IsPresent"/> &amp;&amp; !<see cref="IsNull"/>; always check state, never rely on C# nullability of <see cref="Value"/>.
/// Unconstrained generic <c>T?</c> is NOT used to hold null for value types.
/// </summary>
public readonly struct Optional<T>
{
    private Optional(bool isPresent, bool isNull, T value)
    {
        IsPresent = isPresent;
        IsNull = isNull;
        Value = value;
    }

    /// <summary>True when the JSON property was present (with either null or a non-null value).</summary>
    public bool IsPresent { get; }

    /// <summary>True when present AND explicit JSON null. Only valid to clear nullable; rejected for required.</summary>
    public bool IsNull { get; }

    /// <summary>Supplied non-null value. <see langword="default"/> when absent or null. Check <see cref="IsPresent"/>/<see cref="IsNull"/> first.</summary>
    public T Value { get; }

    /// <summary>Property absent from JSON.</summary>
    public static Optional<T> None => default;

    /// <summary>Property present with explicit JSON null.</summary>
    public static Optional<T> PresentNull => new(true, true, default!);

    /// <summary>Property present with a non-null value.</summary>
    public static Optional<T> Present(T value) => new(true, false, value);
}

/// <summary>
/// System.Text.Json converter factory for <see cref="Optional{T}"/>. The converter is invoked
/// only when the property is present, so absent properties keep <see cref="Optional{T}.None"/>;
/// explicit JSON null becomes <see cref="Optional{T}.PresentNull"/>; any non-null value becomes
/// <see cref="Optional{T}.Present(T)"/>. Works for <c>Optional&lt;int&gt;</c>, <c>Optional&lt;int?&gt;</c>,
/// <c>Optional&lt;decimal&gt;</c>, <c>Optional&lt;decimal?&gt;</c>, <c>Optional&lt;string&gt;</c>, etc.
/// Compatible with the app's existing System.Text.Json web defaults (camelCase, case-insensitive
/// matching, unknown-property skipping); passes the same <see cref="JsonSerializerOptions"/> through.
/// Server-managed/unknown properties have no corresponding member and are ignored.
/// </summary>
public sealed class OptionalJsonConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsGenericType
        && typeToConvert.GetGenericTypeDefinition() == typeof(Optional<>);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var innerType = typeToConvert.GetGenericArguments()[0];
        var converterType = typeof(OptionalConverter<>).MakeGenericType(innerType);
        return (JsonConverter)Activator.CreateInstance(converterType)!;
    }

    private sealed class OptionalConverter<TValue> : JsonConverter<Optional<TValue>>
    {
        public override Optional<TValue> Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
            {
                return Optional<TValue>.PresentNull;
            }

            var value = JsonSerializer.Deserialize<TValue>(ref reader, options);
            return value is null
                ? Optional<TValue>.PresentNull
                : Optional<TValue>.Present(value);
        }

        public override void Write(
            Utf8JsonWriter writer,
            Optional<TValue> value,
            JsonSerializerOptions options)
        {
            if (!value.IsPresent || value.IsNull)
            {
                writer.WriteNullValue();
                return;
            }

            JsonSerializer.Serialize(writer, value.Value, options);
        }
    }
}
