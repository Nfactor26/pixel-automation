#nullable enable
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace Pixel.Automation.AppExplorer.ViewModels.Application;

/// <summary>Lets a property converter declare the JSON shape it reads and writes.</summary>
public interface IApplicationJsonSchemaProvider
{
    JObject CreateJsonSchema();
}

/// <summary>Uses the ISO 8601 duration representation for TimeSpan values.</summary>
public sealed class Iso8601TimeSpanConverter : JsonConverter, IApplicationJsonSchemaProvider
{
    private static readonly Regex IsoDuration = new(
        @"^-?P(?:(?:\d+(?:\.\d+)?D)?)(?:T(?:(?:\d+(?:\.\d+)?H)?(?:\d+(?:\.\d+)?M)?(?:\d+(?:\.\d+)?S)?))?$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public override bool CanConvert(Type objectType) =>
        objectType == typeof(TimeSpan) || Nullable.GetUnderlyingType(objectType) == typeof(TimeSpan);

    public override object? ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null && Nullable.GetUnderlyingType(objectType) != null) return null;
        if (reader.TokenType != JsonToken.String || reader.Value is not string duration || !IsoDuration.IsMatch(duration)
            || !duration.Any(char.IsDigit))
        {
            throw new JsonSerializationException("TimeSpan values must be ISO 8601 duration strings, such as 'PT5S'.");
        }

        try
        {
            return XmlConvert.ToTimeSpan(duration);
        }
        catch (FormatException exception)
        {
            throw new JsonSerializationException($"'{duration}' is not a valid ISO 8601 duration.", exception);
        }
    }

    public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
    {
        if (value == null)
        {
            writer.WriteNull();
            return;
        }
        writer.WriteValue(XmlConvert.ToString((TimeSpan)value));
    }

    public JObject CreateJsonSchema() => new()
    {
        ["type"] = "string",
        ["format"] = "duration",
        ["pattern"] = IsoDuration.ToString()
    };
}
