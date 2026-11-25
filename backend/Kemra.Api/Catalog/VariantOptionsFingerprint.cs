using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Kemra.Api.Catalog;

/// <summary>Stable identifiers of one selected option, never display labels.</summary>
public sealed record VariantOptionSelection(int GroupId, int OptionValueId);

/// <summary>Canonical key plus hash for a complete Variant option selection.</summary>
public sealed record VariantOptionsFingerprint(string OptionsKey, string OptionsHash);

/// <summary>
/// Builds a deterministic fingerprint from option group and value ids. Because the inputs
/// are ids sorted in one order, renaming a label cannot change an existing Variant hash.
/// </summary>
public static class VariantOptionsFingerprintCalculator
{
    public static VariantOptionsFingerprint Compute(IEnumerable<VariantOptionSelection> selections)
    {
        ArgumentNullException.ThrowIfNull(selections);

        var ordered = selections
            .OrderBy(selection => selection.GroupId)
            .ThenBy(selection => selection.OptionValueId)
            .ToArray();

        if (ordered.Length == 0)
        {
            throw new ArgumentException(
                "A variant must contain at least one option selection.",
                nameof(selections));
        }

        if (ordered.Select(selection => selection.GroupId).Distinct().Count() != ordered.Length)
        {
            throw new ArgumentException(
                "A variant cannot contain two values from the same option group.",
                nameof(selections));
        }

        var optionsKey = string.Join("|", ordered.Select(selection => $"{selection.GroupId}:{selection.OptionValueId}"));
        var canonical = JsonSerializer.Serialize(ordered.Select(selection => new
        {
            groupId = selection.GroupId,
            optionValueId = selection.OptionValueId,
        }));

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        return new VariantOptionsFingerprint(optionsKey, hash);
    }
}
