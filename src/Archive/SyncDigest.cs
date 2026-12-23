using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Alexish.Archive;

/**
 * Canonical checkpoint shared with the DSH plugin. Every string that reaches
 * JSON is base64url, so JS JSON.stringify and System.Text.Json produce the
 * same bytes regardless of the runtime's Unicode escaping policy. Message and
 * event hashes cover the complete original source content, not just extracted
 * text or an event id.
 */
public static class SyncDigest
{
    public static string Compute(
        IEnumerable<(string Id, string Hash)> messageVersions,
        IEnumerable<(string Id, string Hash)> eventVersions,
        IEnumerable<(string MessageId, string AttachmentId)> attachments)
    {
        var messages = messageVersions
            .GroupBy(item => item.Id, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new object?[]
            {
                Encode(group.Key),
                group.Select(item => item.Hash)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .ToArray(),
            })
            .ToArray();
        var events = eventVersions
            .GroupBy(item => item.Id, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new object?[]
            {
                Encode(group.Key),
                group.Select(item => item.Hash)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .Last(),
            })
            .ToArray();
        var fileEntries = attachments
            .Distinct()
            .OrderBy(item => item.MessageId, StringComparer.Ordinal)
            .ThenBy(item => item.AttachmentId, StringComparer.Ordinal)
            .Select(item => new[] { Encode(item.MessageId), Encode(item.AttachmentId) })
            .ToArray();
        var canonical = JsonSerializer.Serialize(new object?[] { 2, messages, events, fileEntries });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static string Hash(string canonical)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));

    public static string Encode(string value)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(value))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    public static string TextHash(string value)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static string MessageHash(string text, JsonElement? raw)
        => Hash($"a[{CanonicalString("message")},{CanonicalString(text ?? "")},{CanonicalValue(raw)}]");

    public static string EventHash(string kind, JsonElement? payload)
        => Hash($"a[{CanonicalString("event")},{CanonicalString(kind ?? "")},{CanonicalValue(payload)}]");

    /**
     * Full technical-event version hash: kind, complete original JSON payload
     * and source timestamp. A missing timestamp uses the original three-field
     * vector for compatibility with events that have no source time. A present
     * timestamp is canonical UTC with exactly six fractional digits; DSH emits
     * millisecond timestamps, so its Node.js hash computes the same string.
     */
    public static string EventHash(string kind, JsonElement? payload, DateTimeOffset? sourceTime)
    {
        if (sourceTime is null) return EventHash(kind, payload);
        var canonicalTime = sourceTime.Value.ToUniversalTime()
            .ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
        return Hash($"a[{CanonicalString("event")},{CanonicalString(kind ?? "")},{CanonicalValue(payload)},{CanonicalString(canonicalTime)}]");
    }

    private static string CanonicalString(string value) => "s" + Encode(value);

    private static string CanonicalValue(JsonElement? value)
        => value is null || value.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            ? "o{}"
            : Canonical(value.Value);

    private static string Canonical(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return "z";
            case JsonValueKind.True:
                return "b1";
            case JsonValueKind.False:
                return "b0";
            case JsonValueKind.Number:
                return "n" + CanonicalNumber(value.GetRawText());
            case JsonValueKind.String:
                return CanonicalString(value.GetString() ?? string.Empty);
            case JsonValueKind.Array:
                return "a[" + string.Join(",", value.EnumerateArray().Select(Canonical)) + "]";
            case JsonValueKind.Object:
                return "o{" + string.Join(",", value.EnumerateObject()
                    .OrderBy(property => property.Name, StringComparer.Ordinal)
                    .Select(property => Encode(property.Name) + ":" + Canonical(property.Value))) + "}";
            default:
                return "z";
        }
    }

    private static string CanonicalNumber(string raw)
    {
        if (long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
            return integer.ToString(CultureInfo.InvariantCulture);
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
            return raw;
        if (number == 0) return "0";
        if (Math.Abs(number) < 1e21 && number == Math.Truncate(number))
        {
            try { return ((decimal)number).ToString("0", CultureInfo.InvariantCulture); }
            catch (OverflowException) { }
        }
        var text = number.ToString("R", CultureInfo.InvariantCulture).Replace('E', 'e');
        var index = text.IndexOf('e');
        if (index < 0) return text;
        var mantissa = text[..index];
        var exponent = text[(index + 1)..];
        var sign = exponent.StartsWith('-') ? "-" : exponent.StartsWith('+') ? "+" : "";
        var digits = exponent.TrimStart('+', '-').TrimStart('0');
        if (digits.Length == 0) digits = "0";
        return mantissa + "e" + sign + digits;
    }
}
