#nullable enable
using Newtonsoft.Json.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;
using NJsonSchema;
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Applications;
using Pixel.Automation.Core.Attributes;
using Pixel.Automation.Core.Controls;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.UIA.Components;
using Pixel.Automation.Web.Playwright.Components;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.Json;
using System.Text.RegularExpressions;
using JsonSerializer = Newtonsoft.Json.JsonSerializer;

namespace Pixel.Automation.Applications.Tests;

[TestFixture]
public class ApplicationSchemaServiceFixture
{
    private static JObject ToObject(JsonElement value) => JObject.Parse(value.GetRawText());

    private static JsonElement ToJsonElement(JToken value)
    {
        using var document = JsonDocument.Parse(value.ToString(Formatting.None));
        return document.RootElement.Clone();
    }

    private static string[] GetPatternValues(JToken schema) => Traverse(schema)
        .OfType<JObject>()
        .Select(item => item["pattern"]?.Value<string>())
        .Where(pattern => pattern != null)
        .Select(pattern => pattern!)
        .ToArray();

    private static IEnumerable<JToken> Traverse(JToken token)
    {
        yield return token;
        foreach (var child in token.Children())
        foreach (var nested in Traverse(child))
            yield return nested;
    }

    [Test]
    public void BuildsGenericApplicationSchemaFromJsonContractAndConvertsValuesWithSameContract()
    {
        var service = CreateService(typeof(SyntheticApplication));
        var typeKey = ApplicationTypeRegistry.GetTypeKey(typeof(SyntheticApplication));
        var schema = ToObject(service.GetApplicationSettingsSchema(typeKey, includeDefaults: true));
        var properties = (JObject)schema["properties"]!;

        Assert.That(properties.Properties().Select(property => property.Name), Is.EquivalentTo(new[]
        {
            "ApplicationName", "InheritedLabel", "AddedProperty", "OptionalCount", "OptionalText", "Count", "Amount", "Mode", "Endpoint", "Catalog", "KeyedCatalog", "UniqueNumbers", "Tree", "ConvertedCode", "Enabled", "Duration", "DisallowNullDefault", "ExplicitAllowNullContract", "ExplicitAllowNullInteger", "AnnotatedDisallowNull", "CamelMode", "Permissions", "DateLookingText", "PreciseAmount", "LargeMagnitude", "SmallMagnitude", "TinyPrecision", "OptionalPrecision", "DoubleSamples", "DoubleMap"
        }));
        Assert.That(properties["ApplicationId"], Is.Null);
        Assert.That(properties["HiddenRuntime"], Is.Null);
        Assert.That(properties["IgnoredByContract"], Is.Null);
        Assert.That(properties["AddedProperty"]!["default"]!.Value<string>(), Is.EqualTo("added"));
        Assert.That(properties["Count"]!["default"]!.Type, Is.EqualTo(JTokenType.Integer));
        Assert.That(properties["OptionalCount"]!["anyOf"]![0]!["type"]!.Value<string>(), Is.EqualTo("integer"));
        Assert.That(properties["OptionalCount"]!["anyOf"]![1]!["type"]!.Value<string>(), Is.EqualTo("null"));
        Assert.That(properties["OptionalText"]!["anyOf"]![1]!["type"]!.Value<string>(), Is.EqualTo("null"));
        Assert.That(properties["Count"]!["type"]!.Value<string>(), Is.EqualTo("integer"));
        Assert.That(properties["Amount"]!["type"]!.Value<string>(), Is.EqualTo("number"));
        Assert.That(properties["Amount"]!["default"]!.Type, Is.EqualTo(JTokenType.Float));
        Assert.That(properties["Mode"]!["enum"]![0]!.Value<string>(), Is.EqualTo("first-choice"));
        Assert.That(properties["Mode"]!["default"]!.Value<string>(), Is.EqualTo("first-choice"));
        Assert.That(properties["Endpoint"]!["format"]!.Value<string>(), Is.EqualTo("uri"));
        Assert.That(properties["Catalog"]!["type"]!.Value<string>(), Is.EqualTo("object"));
        Assert.That(properties["Catalog"]!["additionalProperties"]!["type"]!.Value<string>(), Is.EqualTo("array"));
        Assert.That(properties["Catalog"]!["additionalProperties"]!["items"]!["$ref"], Is.Not.Null);
        Assert.That(properties["KeyedCatalog"]!["type"]!.Value<string>(), Is.EqualTo("object"));
        Assert.That(properties["KeyedCatalog"]!["additionalProperties"]!["$ref"], Is.Not.Null);
        Assert.That(properties["UniqueNumbers"]!["type"]!.Value<string>(), Is.EqualTo("array"));
        Assert.That(properties["Tree"]!["anyOf"]![1]!["type"]!.Value<string>(), Is.EqualTo("null"));
        Assert.That(properties["ConvertedCode"]!["type"]!.Value<string>(), Is.EqualTo("string"));
        Assert.That(properties["ConvertedCode"]!["default"]!.Value<string>(), Is.EqualTo("code:starter"));
        Assert.That(properties["CamelMode"]!["enum"]![0]!.Value<string>(), Is.EqualTo("firstOption"));
        Assert.That(properties["CamelMode"]!["default"]!.Value<string>(), Is.EqualTo("firstOption"));
        Assert.That(properties["Permissions"]!["default"]!.Value<string>(), Is.EqualTo("Read, Write"));

        var treeReference = properties["Tree"]!["anyOf"]![0]!["$ref"]!.Value<string>();
        var treeDefinitionName = treeReference![(treeReference!.LastIndexOf('/') + 1)..];
        var treeDefinition = schema["definitions"]![treeDefinitionName]!;
        var treeProperties = (JObject)treeDefinition["properties"]!;
        Assert.That(treeProperties["Next"]!["anyOf"]![0]!["$ref"]!.Value<string>(), Is.EqualTo(treeReference));

        var converted = (SyntheticApplication)service.CreateApplication(typeKey, JObject.Parse("""
        {
          "ApplicationName":"sample",
          "AddedProperty":"changed",
          "OptionalCount":17,
          "Count":9,
          "Amount":4.5,
          "Mode":"second-choice",
          "CamelMode":"secondOption",
          "Permissions":"Read, Execute",
          "ConvertedCode":"code:updated",
          "Endpoint":"https://example.test/path",
          "Catalog":{"first":[{"Label":"nested"}]},
          "KeyedCatalog":{"9":{"Label":"keyed"}},
          "UniqueNumbers":[4,5],
          "Tree":{"Value":"root","Next":{"Value":"child"}}
        }
        """));

        Assert.That(converted.ApplicationName, Is.EqualTo("sample"));
        Assert.That(converted.OptionalCount, Is.EqualTo(17));
        Assert.That(converted.Amount, Is.EqualTo(4.5m));
        Assert.That(converted.Mode, Is.EqualTo(SampleMode.Second));
        Assert.That(converted.CamelMode, Is.EqualTo(SampleCamelMode.SecondOption));
        Assert.That(converted.Permissions, Is.EqualTo(SamplePermission.Read | SamplePermission.Execute));
        Assert.That(converted.ConvertedCode, Is.EqualTo(new SampleCode("updated")));
        Assert.That(converted.Endpoint, Is.EqualTo(new Uri("https://example.test/path")));
        Assert.That(converted.Catalog["first"][0].Label, Is.EqualTo("nested"));
        Assert.That(converted.KeyedCatalog[9].Label, Is.EqualTo("keyed"));
        Assert.That(converted.UniqueNumbers, Is.EquivalentTo(new[] { 4, 5 }));
        Assert.That(converted.Tree!.Next!.Value, Is.EqualTo("child"));
        var rejected = Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(typeKey, JObject.Parse("""{"ApplicationId":"forged"}""")));
        Assert.That(rejected!.RequestedType, Is.EqualTo(typeof(SyntheticApplication)));
    }

    [TestCase("{\"Count\":\"17\"}")]
    [TestCase("{\"Count\":true}")]
    [TestCase("{\"Enabled\":\"false\"}")]
    public void RejectsSchemaInvalidScalarTokenTypesBeforeConversion(string json)
    {
        var service = CreateService(typeof(SyntheticApplication));
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(
            ApplicationTypeRegistry.GetTypeKey(typeof(SyntheticApplication)), JObject.Parse(json)));
    }

    [Test]
    public void RegularExpressionConstraintsUseFullStringMatchingAndRespectRequiredAndNullability()
    {
        var service = CreateService(typeof(RegexApplication));
        var typeKey = ApplicationTypeRegistry.GetTypeKey(typeof(RegexApplication));
        var schema = ToObject(service.GetApplicationSettingsSchema(typeKey));
        var digitsPattern = GetPatternValues(schema["properties"]!["DigitsOnly"]!).Single();
        Assert.That(digitsPattern, Is.EqualTo("^(?:[0-9]+)(?![\\s\\S])"));
        Assert.That(GetPatternValues(schema["properties"]!["ConverterDigits"]!), Is.EquivalentTo(new[]
        {
            "^[0-9]{2}$", "^(?:[0-9]+)(?![\\s\\S])"
        }));
        Assert.That(GetPatternValues(schema["properties"]!["Alternation"]!), Is.Empty);
        Assert.That(GetPatternValues(schema["properties"]!["UnicodeDigits"]!), Is.Empty);
        Assert.That(GetPatternValues(schema["properties"]!["LazyDigits"]!), Is.Empty);
        Assert.That(schema["properties"]!["Alternation"]!["description"]!.Value<string>(),
            Does.Contain("no portable JSON Schema pattern is published"));
        Assert.That(schema["properties"]!["UnicodeDigits"]!["description"]!.Value<string>(),
            Does.Contain("no portable JSON Schema pattern is published"));
        Assert.That(schema["properties"]!["LazyDigits"]!["description"]!.Value<string>(),
            Does.Contain("Lazy quantifiers are server-only"));
        Assert.DoesNotThrow(() => service.CreateApplication(typeKey, JObject.Parse("{\"RequiredDigits\":\"42\",\"DigitsOnly\":\"42\",\"ConverterDigits\":\"42\"}")));
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(typeKey,
            JObject.Parse("{\"RequiredDigits\":\"42\",\"DigitsOnly\":\"item42\"}")));
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(typeKey,
            JObject.Parse("{\"RequiredDigits\":\"42\",\"DigitsOnly\":\"42\\n\"}")));
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(typeKey,
            JObject.Parse("{\"RequiredDigits\":\"42\",\"ConverterDigits\":\"7\"}")));

        var alternationAttribute = new RegularExpressionAttribute("a|ab");
        Assert.That(alternationAttribute.IsValid("ab"), Is.False,
            "DataAnnotations accepts the first matching alternative only when it spans the complete value.");
        var ecmaAlternationPattern = "^(?:a|ab)$(?![\\s\\S])";
        Assert.That(Regex.IsMatch("ab", ecmaAlternationPattern, RegexOptions.ECMAScript), Is.True,
            "The grouped JSON Schema translation backtracks to the longer ECMAScript alternative.");

        var schemaValidator = JsonSchema.FromJsonAsync(schema.ToString(Formatting.None)).GetAwaiter().GetResult();
        var alternationValues = JObject.Parse("{\"RequiredDigits\":\"42\",\"Alternation\":\"ab\"}");
        Assert.That(schemaValidator.Validate(alternationValues), Is.Empty,
            "The server schema validator accepts the string shape even though DataAnnotations rejects its regex value.");
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(typeKey, alternationValues));

        const string arabicIndicOne = "\u0661";
        var digitAttribute = new RegularExpressionAttribute("\\d+");
        Assert.That(digitAttribute.IsValid(arabicIndicOne), Is.True, ".NET \\d includes Arabic-Indic digits.");
        var ecmaDigitPattern = "^(?:\\d+)(?![\\s\\S])";
        Assert.That(Regex.IsMatch(arabicIndicOne, ecmaDigitPattern, RegexOptions.ECMAScript), Is.False,
            "ECMAScript \\d is ASCII-only without Unicode property escapes.");
        var unicodeDigitValues = JObject.Parse($"{{\"RequiredDigits\":\"42\",\"UnicodeDigits\":\"{arabicIndicOne}\"}}");
        Assert.That(schemaValidator.Validate(unicodeDigitValues), Is.Empty,
            "The server schema validator accepts the string shape when no portable pattern is published.");
        var unicodeDigitApplication = (RegexApplication)service.CreateApplication(typeKey, unicodeDigitValues);
        Assert.That(unicodeDigitApplication.UnicodeDigits, Is.EqualTo(arabicIndicOne));

        var lazyOneDigit = (RegexApplication)service.CreateApplication(typeKey,
            JObject.Parse("{\"RequiredDigits\":\"42\",\"LazyDigits\":\"4\"}"));
        Assert.That(lazyOneDigit.LazyDigits, Is.EqualTo("4"));
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(typeKey,
            JObject.Parse("{\"RequiredDigits\":\"42\",\"LazyDigits\":\"42\"}")));

        var omittedOptional = (RegexApplication)service.CreateApplication(typeKey, JObject.Parse("{\"RequiredDigits\":\"42\"}"));
        Assert.That(omittedOptional.DigitsOnly, Is.Null);
        var explicitNull = (RegexApplication)service.CreateApplication(typeKey, JObject.Parse("{\"RequiredDigits\":\"42\",\"DigitsOnly\":null}"));
        Assert.That(explicitNull.DigitsOnly, Is.Null);
        var explicitEmpty = (RegexApplication)service.CreateApplication(typeKey, JObject.Parse("{\"RequiredDigits\":\"42\",\"DigitsOnly\":\"\"}"));
        Assert.That(explicitEmpty.DigitsOnly, Is.Empty);
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(typeKey,
            JObject.Parse("{\"RequiredDigits\":\"42\",\"DigitsOnly\":\"  \"}")));

        foreach (var invalidRequiredValue in new[] { "{}", "{\"RequiredDigits\":null}", "{\"RequiredDigits\":\"\"}", "{\"RequiredDigits\":\"  \"}" })
            Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(typeKey, JObject.Parse(invalidRequiredValue)));
        var requiredValue = (RegexApplication)service.CreateApplication(typeKey, JObject.Parse("{\"RequiredDigits\":\"42\"}"));
        Assert.That(requiredValue.RequiredDigits, Is.EqualTo("42"));

        var unsupportedRegexService = CreateService(typeof(DotNetOnlyRegexApplication));
        var unsupportedRegexSchema = ToObject(unsupportedRegexService.GetApplicationSettingsSchema(
            ApplicationTypeRegistry.GetTypeKey(typeof(DotNetOnlyRegexApplication))));
        Assert.That(GetPatternValues(unsupportedRegexSchema["properties"]![nameof(DotNetOnlyRegexApplication.Value)]!), Is.Empty);
        Assert.That(unsupportedRegexSchema["properties"]![nameof(DotNetOnlyRegexApplication.Value)]!["description"]!.Value<string>(),
            Does.Contain("no portable JSON Schema pattern is published"));
    }

    [TestCase("""{"Count":1,"Count":2}""", "Count", "Count")]
    [TestCase("""{"Tree":{"Value":"root","Next":{"Value":"first","Value":"second"}}}""", "Value", "Next")]
    [TestCase("""{"Catalog":{"key":[{"Label":"first","Label":"second"}]}}""", "Label", "Catalog")]
    public void RejectsDuplicatePropertiesBeforeApplicationConversion(string json, string propertyName, string pathSegment)
    {
        var service = CreateService(typeof(SyntheticApplication));
        using var document = JsonDocument.Parse(json);

        var exception = Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(
            ApplicationTypeRegistry.GetTypeKey(typeof(SyntheticApplication)), null, document.RootElement));

        Assert.That(exception!.Message, Does.Contain($"Duplicate JSON property '{propertyName}'"));
        Assert.That(exception.Message, Does.Contain(pathSegment));
    }

    [TestCase("""{"Identifier":"first","Identifier":"second"}""", "Identifier")]
    [TestCase("""{"Identifier":"root","Next":{"Identifier":"first","Identifier":"second"}}""", "Next")]
    public void RejectsDuplicatePropertiesInControlIdentityPayloads(string json, string pathSegment)
    {
        var service = CreateService(typeof(Pixel.Automation.Web.Playwright.Components.WebApplication));
        using var document = JsonDocument.Parse(json);

        var exception = Assert.Throws<ApplicationValueConversionException>(() => service.CreateControlIdentity(
            ApplicationTypeRegistry.GetTypeKey(typeof(Pixel.Automation.Web.Playwright.Components.WebApplication)),
            document.RootElement));

        Assert.That(exception!.Message, Does.Contain("Duplicate JSON property 'Identifier'"));
        Assert.That(exception.Message, Does.Contain(pathSegment));
    }

    [Test]
    public void JsonBoundaryKeepsDateLikeStringsAndHighPrecisionDecimals()
    {
        var service = CreateService(typeof(SyntheticApplication));
        var key = ApplicationTypeRegistry.GetTypeKey(typeof(SyntheticApplication));
        var schema = ToObject(service.GetApplicationSettingsSchema(key, includeDefaults: true));
        using var input = JsonDocument.Parse("""{"DateLookingText":"2026-11-22T13:14:15Z","PreciseAmount":0.1234567890123456789012345678,"LargeMagnitude":1e100,"SmallMagnitude":1e-100,"TinyPrecision":1.5e-28,"OptionalPrecision":1.5e-28,"DoubleSamples":[1.5e-28],"DoubleMap":{"tiny":1.5e-28}}""");

        var application = (SyntheticApplication)service.CreateApplication(key, null, input.RootElement);
        var projected = service.GetApplicationSettingsValues(key, application);

        Assert.That(application.DateLookingText, Is.EqualTo("2026-11-22T13:14:15Z"));
        Assert.That(application.PreciseAmount, Is.EqualTo(0.1234567890123456789012345678m));
        Assert.That(application.LargeMagnitude, Is.EqualTo(1e100));
        Assert.That(application.SmallMagnitude, Is.EqualTo(1e-100));
        Assert.That(application.TinyPrecision, Is.EqualTo(1.5e-28));
        Assert.That(application.OptionalPrecision, Is.EqualTo(1.5e-28));
        Assert.That(application.DoubleSamples.Single(), Is.EqualTo(1.5e-28));
        Assert.That(application.DoubleMap["tiny"], Is.EqualTo(1.5e-28));
        Assert.That(projected.GetProperty("DateLookingText").GetString(), Is.EqualTo("2026-11-22T13:14:15Z"));
        Assert.That(projected.GetProperty("PreciseAmount").GetRawText(), Is.EqualTo("0.1234567890123456789012345678"));
        Assert.That(projected.GetProperty("LargeMagnitude").GetDouble(), Is.EqualTo(1e100));
        Assert.That(projected.GetProperty("SmallMagnitude").GetDouble(), Is.EqualTo(1e-100));
        Assert.That(projected.GetProperty("TinyPrecision").GetDouble(), Is.EqualTo(1.5e-28));
        Assert.That(projected.GetProperty("OptionalPrecision").GetDouble(), Is.EqualTo(1.5e-28));
        Assert.That(projected.GetProperty("DoubleSamples")[0].GetDouble(), Is.EqualTo(1.5e-28));
        Assert.That(projected.GetProperty("DoubleMap").GetProperty("tiny").GetDouble(), Is.EqualTo(1.5e-28));
        Assert.That(schema["properties"]!["LargeMagnitude"]!["default"]!.Value<double>(), Is.EqualTo(1e100));
        Assert.That(schema["properties"]!["SmallMagnitude"]!["default"]!.Value<double>(), Is.EqualTo(1e-100));
        Assert.That(schema["properties"]!["TinyPrecision"]!["default"]!.Value<double>(), Is.EqualTo(1.5e-28));
        Assert.That(schema["properties"]!["OptionalPrecision"]!["default"]!.Value<double>(), Is.EqualTo(1.5e-28));
        Assert.That(schema["properties"]!["DoubleSamples"]!["default"]![0]!.Value<double>(), Is.EqualTo(1.5e-28));
        Assert.That(schema["properties"]!["DoubleMap"]!["default"]!["tiny"]!.Value<double>(), Is.EqualTo(1.5e-28));
    }

    [Test]
    public void DefaultsAreNullableConsistentAndCanBeSubmittedToConversion()
    {
        var service = CreateService(typeof(SyntheticApplication), typeof(Pixel.Automation.Web.Playwright.Components.WebApplication));
        var applicationKey = ApplicationTypeRegistry.GetTypeKey(typeof(SyntheticApplication));
        var applicationSchema = ToObject(service.GetApplicationSettingsSchema(applicationKey, includeDefaults: true));
        AssertDefaultsValidate(applicationSchema);

        var properties = (JObject)applicationSchema["properties"]!;
        Assert.That(properties["ApplicationName"]!["anyOf"]![1]!["type"]!.Value<string>(), Is.EqualTo("null"));
        Assert.That(properties["ApplicationName"]!["default"]!.Type, Is.EqualTo(JTokenType.Null));
        Assert.That(properties["OptionalText"]!["anyOf"], Is.Not.Null);
        Assert.That(properties["AddedProperty"]!["anyOf"], Is.Null);
        Assert.That(properties["OptionalCount"]!["anyOf"], Is.Not.Null);
        Assert.That(properties["Count"]!["anyOf"], Is.Null);
        Assert.That(properties["DisallowNullDefault"]!["anyOf"], Is.Null);
        Assert.That(properties["DisallowNullDefault"]!["default"], Is.Null);
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(applicationKey,
            JObject.Parse("{\"DisallowNullDefault\":null}")));
        Assert.That(properties["AnnotatedDisallowNull"]!["anyOf"], Is.Null);
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(applicationKey,
            JObject.Parse("{\"AnnotatedDisallowNull\":null}")));

        Assert.That(properties["ExplicitAllowNullContract"]!["anyOf"]!.Any(branch =>
            branch["type"]?.Value<string>() == "null"), Is.True);
        var explicitlyAllowedNull = (SyntheticApplication)service.CreateApplication(applicationKey,
            JObject.Parse("{\"ExplicitAllowNullContract\":null}"));
        Assert.That(explicitlyAllowedNull.ExplicitAllowNullContract, Is.Null);

        Assert.That(properties["ExplicitAllowNullInteger"]!["type"]!.Value<string>(), Is.EqualTo("integer"));
        Assert.That(properties["ExplicitAllowNullInteger"]!["anyOf"], Is.Null);
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(applicationKey,
            JObject.Parse("{\"ExplicitAllowNullInteger\":null}")));

        var createdApplication = (SyntheticApplication)service.CreateApplication(applicationKey, DefaultsAsInput(properties));
        Assert.That(createdApplication.ApplicationName, Is.Null);
        Assert.That(createdApplication.AddedProperty, Is.EqualTo("added"));
        Assert.That(createdApplication.OptionalCount, Is.EqualTo(3));

        var playwrightKey = ApplicationTypeRegistry.GetTypeKey(typeof(Pixel.Automation.Web.Playwright.Components.WebApplication));
        var playwrightIdentitySchema = ToObject(service.GetControlIdentitySchemas(playwrightKey, includeDefaults: true).Single().Schema);
        AssertDefaultsValidate(playwrightIdentitySchema);
        Assert.That(playwrightIdentitySchema["properties"]!["Next"]!["anyOf"]![1]!["type"]!.Value<string>(), Is.EqualTo("null"));
        var identityInput = DefaultsAsInput((JObject)playwrightIdentitySchema["properties"]!);
        identityInput["Identifier"] = "#default";
        var identity = service.CreateControlIdentity(playwrightKey, identityInput);
        Assert.That(identity.Next, Is.Null);
    }

    [Test]
    public void EnumSchemasAndDefaultsUseTheSelectedConverterAndPreserveFlagsCombinations()
    {
        var service = CreateService(typeof(SyntheticApplication));
        var key = ApplicationTypeRegistry.GetTypeKey(typeof(SyntheticApplication));
        var schema = ToObject(service.GetApplicationSettingsSchema(key, includeDefaults: true));
        AssertDefaultsValidate(schema);
        var properties = (JObject)schema["properties"]!;
        Assert.That(properties["Mode"]!["enum"]!.Values<string>(), Is.EqualTo(new[] { "first-choice", "second-choice" }));
        Assert.That(properties["CamelMode"]!["enum"]!.Values<string>(), Is.EqualTo(new[] { "firstOption", "secondOption" }));
        Assert.That(properties["Permissions"]!["anyOf"]![1]!["pattern"], Is.Not.Null);

        var input = new JObject
        {
            ["Mode"] = properties["Mode"]!["default"]!.DeepClone(),
            ["CamelMode"] = "secondOption",
            ["Permissions"] = "Read, Execute"
        };
        var converted = (SyntheticApplication)service.CreateApplication(key, input);
        Assert.That(converted.Mode, Is.EqualTo(SampleMode.First));
        Assert.That(converted.CamelMode, Is.EqualTo(SampleCamelMode.SecondOption));
        Assert.That(converted.Permissions, Is.EqualTo(SamplePermission.Read | SamplePermission.Execute));
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(key, JObject.Parse("{\"CamelMode\":1}")));
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(key, JObject.Parse("{\"Permissions\":1}")));

        var serialized = new JObject
        {
            ["Mode"] = JToken.Parse(JsonConvert.SerializeObject(converted.Mode, new StringEnumConverter { AllowIntegerValues = false })),
            ["CamelMode"] = JToken.Parse(JsonConvert.SerializeObject(converted.CamelMode, new CamelCaseSampleEnumConverter())),
            ["Permissions"] = JToken.Parse(JsonConvert.SerializeObject(converted.Permissions, new StringEnumConverter { AllowIntegerValues = false }))
        };
        Assert.That(serialized["Mode"]!.Value<string>(), Is.EqualTo("first-choice"));
        Assert.That(serialized["CamelMode"]!.Value<string>(), Is.EqualTo("secondOption"));
        Assert.That(serialized["Permissions"]!.Value<string>(), Is.EqualTo("Read, Execute"));
        var roundTrip = (SyntheticApplication)service.CreateApplication(key, serialized);
        Assert.That(roundTrip.Mode, Is.EqualTo(converted.Mode));
        Assert.That(roundTrip.CamelMode, Is.EqualTo(converted.CamelMode));
        Assert.That(roundTrip.Permissions, Is.EqualTo(converted.Permissions));
    }

    private static JObject DefaultsAsInput(JObject properties)
    {
        var input = new JObject();
        foreach (var property in properties.Properties())
        {
            if (property.Value is JObject schema && schema.TryGetValue("default", out var value))
                input[property.Name] = value.DeepClone();
        }
        return input;
    }

    private static void AssertDefaultsValidate(JObject rootSchema)
    {
        var definitions = rootSchema["definitions"]?.DeepClone();
        ValidateSchemaNode(rootSchema);

        void ValidateSchemaNode(JObject schemaNode)
        {
            if (schemaNode["properties"] is JObject properties)
            {
                foreach (var property in properties.Properties())
                {
                    if (property.Value is not JObject propertySchema) continue;
                    if (propertySchema.TryGetValue("default", out var defaultValue))
                    {
                        var wrapper = new JObject
                        {
                            ["$schema"] = rootSchema["$schema"]!.DeepClone(),
                            ["type"] = "object",
                            ["properties"] = new JObject { [property.Name] = WithoutDefault(propertySchema) },
                            ["additionalProperties"] = true
                        };
                        if (definitions != null) wrapper["definitions"] = definitions.DeepClone();
                        var validator = JsonSchema.FromJsonAsync(wrapper.ToString(Formatting.None)).GetAwaiter().GetResult();
                        var errors = validator.Validate(new JObject { [property.Name] = defaultValue.DeepClone() });
                        Assert.That(errors, Is.Empty, $"Default for {property.Name} should validate against its property schema.");
                    }
                    ValidateSchemaNode(propertySchema);
                }
            }

            if (schemaNode["definitions"] is JObject childDefinitions)
                foreach (var definition in childDefinitions.Properties().Select(property => property.Value).OfType<JObject>()) ValidateSchemaNode(definition);
            foreach (var keyword in new[] { "items", "additionalProperties" })
                if (schemaNode[keyword] is JObject child) ValidateSchemaNode(child);
            foreach (var keyword in new[] { "anyOf", "oneOf", "allOf" })
                if (schemaNode[keyword] is JArray alternatives)
                    foreach (var child in alternatives.OfType<JObject>()) ValidateSchemaNode(child);
        }

        static JObject WithoutDefault(JObject propertySchema)
        {
            var copy = (JObject)propertySchema.DeepClone();
            copy.Remove("default");
            return copy;
        }
    }

    [Test]
    public void TimeSpanUsesIso8601DurationForSchemaDefaultsConversionAndRoundTrip()
    {
        var service = CreateService(typeof(SyntheticApplication));
        var key = ApplicationTypeRegistry.GetTypeKey(typeof(SyntheticApplication));
        var schema = ToObject(service.GetApplicationSettingsSchema(key, includeDefaults: true));
        Assert.That(schema["properties"]!["Duration"]!["default"]!.Value<string>(), Is.EqualTo("PT5S"));

        foreach (var (input, expected) in new[] { ("PT5S", TimeSpan.FromSeconds(5)), ("PT0S", TimeSpan.Zero), ("-PT5S", TimeSpan.FromSeconds(-5)) })
        {
            var app = (SyntheticApplication)service.CreateApplication(key, JObject.Parse($"{{\"Duration\":\"{input}\"}}"));
            Assert.That(app.Duration, Is.EqualTo(expected));
            var token = JToken.FromObject(app.Duration, JsonSerializer.Create(new JsonSerializerSettings { Converters = { new Iso8601TimeSpanConverter() } }));
            Assert.That(token.Value<string>(), Is.EqualTo(input));
        }
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(key, JObject.Parse("{\"Duration\":\"00:00:05\"}")));
    }

    [Test]
    public void CreatesMixedRegisteredIdentityChainAndRejectsInvalidKinds()
    {
        var service = CreateService(typeof(SyntheticApplication), typeof(ForeignApplication));
        var appKey = ApplicationTypeRegistry.GetTypeKey(typeof(SyntheticApplication));
        var firstKey = ApplicationTypeRegistry.GetTypeKey(typeof(FirstIdentity));
        var secondKey = ApplicationTypeRegistry.GetTypeKey(typeof(SecondIdentity));
        var foreignKey = ApplicationTypeRegistry.GetTypeKey(typeof(ForeignIdentity));
        var schemas = service.GetControlIdentitySchemas(appKey);
        var firstSchema = ToObject(schemas.Single(item => item.IdentityType == typeof(FirstIdentity)).Schema);
        Assert.That(firstSchema["properties"]!["identityType"]!["enum"]![0]!.Value<string>(), Is.EqualTo(firstKey));
        var nextSchema = (JObject)firstSchema["properties"]!["Next"]!;
        var nextAlternatives = (JArray)(nextSchema["oneOf"] ?? nextSchema["anyOf"]![0]!["oneOf"]!);
        Assert.That(nextAlternatives.Count(), Is.EqualTo(2));
        var nextReferences = nextAlternatives
            .Select(item => item["$ref"]!.Value<string>()!).ToArray();
        foreach (var reference in nextReferences)
        {
            var definitionName = reference[(reference.LastIndexOf('/') + 1)..];
            var recursiveNext = (JObject)firstSchema["definitions"]![definitionName]!["properties"]!["Next"]!;
            Assert.That(((JArray)(recursiveNext["oneOf"] ?? recursiveNext["anyOf"]![0]!["oneOf"]!)).Count(), Is.EqualTo(2));
        }

        var root = (FirstIdentity)service.CreateControlIdentity(appKey, JObject.Parse($$"""
        { "identityType": "{{firstKey}}", "FirstSelector": "root", "Next": { "identityType": "{{secondKey}}", "SecondIndex": 17 } }
        """));
        Assert.That(root.FirstSelector, Is.EqualTo("root"));
        Assert.That(root.Next, Is.TypeOf<SecondIdentity>());
        Assert.That(((SecondIdentity)root.Next!).SecondIndex, Is.EqualTo(17));
        Assert.That(((JObject)firstSchema["properties"]!)["identityType"]!["enum"]![0]!.Value<string>(), Is.EqualTo(firstKey));
        var firstSchemaWithDefaults = ToObject(service.GetControlIdentitySchemas(appKey, includeDefaults: true)
            .Single(item => item.IdentityType == typeof(FirstIdentity)).Schema);
        Assert.That(((JObject)firstSchemaWithDefaults["properties"]!)["identityType"]!["default"]!.Value<string>(), Is.EqualTo(firstKey));

        Assert.Throws<ApplicationValueConversionException>(() => service.CreateControlIdentity(appKey, typeof(FirstIdentity),
            JObject.Parse("{\"identityType\":\"unknown\"}")));
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateControlIdentity(appKey, typeof(FirstIdentity),
            JObject.Parse($$"""{ "identityType":"{{firstKey}}", "Next": { "identityType":"{{foreignKey}}" } }""")));
        var unknownKind = Assert.Throws<ControlIdentitySelectionException>(() => service.CreateControlIdentity(appKey,
            JObject.Parse($$"""{ "identityType":"{{foreignKey}}" }""")));
        Assert.That(unknownKind!.Reason, Is.EqualTo(ControlIdentitySelectionFailureReason.UnknownIdentityKind));
    }

    [Test]
    public void IdentityRegexValidationChecksOnlySuppliedFields()
    {
        var service = CreateService(typeof(OptionalRegexApplication));
        var appKey = ApplicationTypeRegistry.GetTypeKey(typeof(OptionalRegexApplication));
        var identityKey = ApplicationTypeRegistry.GetTypeKey(typeof(OptionalRegexIdentity));

        var omitted = (OptionalRegexIdentity)service.CreateControlIdentity(appKey,
            JObject.Parse($$"""{ "identityType":"{{identityKey}}" }"""));

        Assert.That(omitted.OptionalDigits, Is.EqualTo("unset"));
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateControlIdentity(appKey,
            JObject.Parse($$"""{ "identityType":"{{identityKey}}", "OptionalDigits":"unset" }""")));
    }

    [Test]
    public void GeneratesIdentitySchemasFromPluginOwnedAssociationsIncludingMultipleTypes()
    {
        var service = CreateService(typeof(SyntheticApplication), typeof(Pixel.Automation.Web.Playwright.Components.WebApplication),
            typeof(Pixel.Automation.Web.Selenium.Components.WebApplication), typeof(WinApplication));
        var syntheticSchemas = service.GetControlIdentitySchemas(ApplicationTypeRegistry.GetTypeKey(typeof(SyntheticApplication)));
        Assert.That(syntheticSchemas.Select(schema => schema.IdentityType), Is.EquivalentTo(new[] { typeof(FirstIdentity), typeof(SecondIdentity) }));
        Assert.That(ToObject(syntheticSchemas[0].Schema)["properties"]!["ApplicationId"], Is.Null);

        var playwrightSchema = ToObject(service.GetControlIdentitySchemas(ApplicationTypeRegistry.GetTypeKey(typeof(Pixel.Automation.Web.Playwright.Components.WebApplication))).Single().Schema);
        Assert.That(playwrightSchema["properties"]!["Identifier"], Is.Not.Null);
        Assert.That(playwrightSchema["required"]!.Values<string>(), Does.Contain("Identifier"));
        Assert.That(playwrightSchema["properties"]!["Identifier"]!["pattern"]!.Value<string>(), Is.EqualTo("\\S"));
        Assert.That(playwrightSchema["properties"]!["ApplicationId"], Is.Null);
        Assert.That(playwrightSchema["properties"]!["Next"]!["anyOf"]![0]!["oneOf"], Is.Not.Null);
        var playwrightKey = ApplicationTypeRegistry.GetTypeKey(typeof(Pixel.Automation.Web.Playwright.Components.WebApplication));
        var identity = (Pixel.Automation.Web.Playwright.Components.WebControlIdentity)service.CreateControlIdentity(playwrightKey,
            typeof(Pixel.Automation.Web.Playwright.Components.WebControlIdentity), JObject.Parse("""{"Identifier":"#save","Next":{"Identifier":"#inner"}}"""));
        Assert.That(identity.Identifier, Is.EqualTo("#save"));
        Assert.That(((Pixel.Automation.Web.Playwright.Components.WebControlIdentity)identity.Next!).Identifier, Is.EqualTo("#inner"));
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateControlIdentity(playwrightKey,
            typeof(Pixel.Automation.Web.Playwright.Components.WebControlIdentity), JObject.Parse("""{"ApplicationId":"forged"}""")));

        var seleniumKey = ApplicationTypeRegistry.GetTypeKey(typeof(Pixel.Automation.Web.Selenium.Components.WebApplication));
        var seleniumSchema = ToObject(service.GetControlIdentitySchemas(seleniumKey).Single().Schema);
        Assert.That(seleniumSchema["required"]!.Values<string>(), Does.Contain("FindByStrategy"));
        var strategyPatterns = GetPatternValues(seleniumSchema["properties"]!["FindByStrategy"]!);
        Assert.That(strategyPatterns, Does.Contain("^(?:^(Id|ClassName|CssSelector|LinkText|Name|PartialLinkText|TagName|XPath)$(?![\\s\\S]))(?![\\s\\S])"));
        Assert.That(strategyPatterns, Does.Contain("\\S"));
        Assert.That(seleniumSchema["properties"]!["Identifier"]!["pattern"]!.Value<string>(), Is.EqualTo("\\S"));

        var windowsSchema = ToObject(service.GetControlIdentitySchemas(ApplicationTypeRegistry.GetTypeKey(typeof(WinApplication))).Single().Schema);
        Assert.That(windowsSchema["properties"]!["AutomationId"], Is.Not.Null);
        Assert.That(windowsSchema["properties"]!["Depth"], Is.Null);
        Assert.That(windowsSchema["properties"]!["ProcessId"], Is.Null);

        var playwrightSettings = ToObject(service.GetApplicationSettingsSchema(ApplicationTypeRegistry.GetTypeKey(typeof(Pixel.Automation.Web.Playwright.Components.WebApplication))));
        Assert.That(playwrightSettings["properties"]!["TargetUri"], Is.Not.Null);
        Assert.That(playwrightSettings["properties"]!["PreferredBrowser"]!["enum"], Is.Not.Null);
        Assert.That(playwrightSettings["properties"]!["ActivePage"], Is.Null);

        var seleniumSettings = ToObject(service.GetApplicationSettingsSchema(ApplicationTypeRegistry.GetTypeKey(typeof(Pixel.Automation.Web.Selenium.Components.WebApplication))));
        Assert.That(seleniumSettings["properties"]!["GridUrl"]!["anyOf"]![0]!["format"]!.Value<string>(), Is.EqualTo("uri"));
        Assert.That(seleniumSettings["properties"]!["WebDriver"], Is.Null);

        var windowsSettings = ToObject(service.GetApplicationSettingsSchema(ApplicationTypeRegistry.GetTypeKey(typeof(WinApplication))));
        Assert.That(windowsSettings["properties"]!["ExecutablePath"], Is.Not.Null);
        Assert.That(windowsSettings["properties"]!["WindowStyle"]!["enum"], Is.Not.Null);
    }

    [Test]
    public void RequiredAndRegularExpressionConstraintsComposeForStrings()
    {
        var service = CreateService(typeof(RequiredRegexApplication));
        var typeKey = ApplicationTypeRegistry.GetTypeKey(typeof(RequiredRegexApplication));
        var schema = ToObject(service.GetApplicationSettingsSchema(typeKey));
        var requiredValueSchema = (JObject)schema["properties"]![nameof(RequiredRegexApplication.Value)]!;
        Assert.That(GetPatternValues(requiredValueSchema), Is.EquivalentTo(new[] { "\\S" }));
        Assert.That(requiredValueSchema["description"]!.Value<string>(),
            Does.Contain("no portable JSON Schema pattern is published"));

        Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(typeKey,
            JObject.Parse("""{"Value":"   ","EmptyAllowed":""}""")));
        Assert.Throws<ApplicationValueConversionException>(() => service.CreateApplication(typeKey,
            JObject.Parse("""{"Value":"not-accepted","EmptyAllowed":""}""")));

        var created = (RequiredRegexApplication)service.CreateApplication(typeKey,
            JObject.Parse("""{"Value":"accepted","EmptyAllowed":""}"""));
        Assert.That(created.Value, Is.EqualTo("accepted"));
        Assert.That(created.EmptyAllowed, Is.Empty, "Required.AllowEmptyStrings remains honored when regex rules are present.");
    }

    [Test]
    public void DefaultInspectionIsOptInAndFailuresNameTheRequestedType()
    {
        var service = CreateService(typeof(ThrowingDefaultsApplication));
        Assert.DoesNotThrow(() => service.GetApplicationSettingsSchema(ApplicationTypeRegistry.GetTypeKey(typeof(ThrowingDefaultsApplication))));
        var exception = Assert.Throws<ApplicationSchemaException>(() => service.GetApplicationSettingsSchema(
            ApplicationTypeRegistry.GetTypeKey(typeof(ThrowingDefaultsApplication)), includeDefaults: true));
        Assert.That(exception!.RequestedType, Is.EqualTo(typeof(ThrowingDefaultsApplication)));
    }

    private static ApplicationSchemaService CreateService(params Type[] types)
    {
        var provider = Substitute.For<ITypeProvider>();
        provider.GetKnownTypes().Returns(types.ToList());
        return new ApplicationSchemaService(new ApplicationTypeRegistry(provider));
    }

    [DataContract]
    public enum SampleMode
    {
        [EnumMember(Value = "first-choice")]
        First,
        [EnumMember(Value = "second-choice")]
        Second
    }

    public enum SampleCamelMode { FirstOption, SecondOption }

    [Flags]
    public enum SamplePermission { None = 0, Read = 1, Write = 2, Execute = 4 }

    public sealed class CamelCaseSampleEnumConverter : StringEnumConverter
    {
        public CamelCaseSampleEnumConverter() : base(new CamelCaseNamingStrategy(), allowIntegerValues: false) { }
    }

    [DataContract]
    public class SyntheticBaseApplication : Pixel.Automation.Core.Application
    {
        [DataMember(Order = 1)]
        public string InheritedLabel { get; set; } = "base";
    }

    [DataContract]
    [ControlIdentityType(typeof(FirstIdentity))]
    [ControlIdentityType(typeof(SecondIdentity))]
    public class SyntheticApplication : SyntheticBaseApplication
    {
        [DataMember(Order = 2)]
        public string AddedProperty { get; set; } = "added";

        [DataMember(Order = 3)]
        public int? OptionalCount { get; set; } = 3;

        [DataMember(Order = 31)]
        public string? OptionalText { get; set; }

        [DataMember(Order = 4)]
        public int Count { get; set; } = 6;

        [DataMember(Order = 5)]
        public decimal Amount { get; set; } = 1.25m;

        [DataMember(Order = 6)]
        public SampleMode Mode { get; set; } = SampleMode.First;

        [DataMember(Order = 7)]
        public Uri Endpoint { get; set; } = new("https://example.test/default");

        [DataMember(Order = 8)]
        public Dictionary<string, List<NestedSettings>> Catalog { get; set; } = new()
        {
            ["default"] = new() { new NestedSettings { Label = "nested-default" } }
        };

        [DataMember(Order = 81)]
        public Dictionary<int, NestedSettings> KeyedCatalog { get; set; } = new();

        [DataMember(Order = 82)]
        public ISet<int> UniqueNumbers { get; set; } = new HashSet<int> { 2 };

        [DataMember(Order = 9)]
        public RecursiveNode? Tree { get; set; }

        [DataMember(Order = 10)]
        [JsonConverter(typeof(SampleCodeConverter))]
        public SampleCode ConvertedCode { get; set; } = new("starter");

        [DataMember(Order = 11)]
        public bool Enabled { get; set; }

        [DataMember(Order = 12)]
        public TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(5);

        [DataMember(Order = 13)]
        [JsonProperty(Required = Required.DisallowNull)]
        public string? DisallowNullDefault { get; set; }

        [DataMember(Order = 131)]
        [JsonProperty(Required = Required.AllowNull)]
        public string ExplicitAllowNullContract { get; set; } = string.Empty;

        [DataMember(Order = 132)]
        [JsonProperty(Required = Required.AllowNull)]
        public int ExplicitAllowNullInteger { get; set; } = 17;

        [DataMember(Order = 133)]
        [DisallowNull]
        public string? AnnotatedDisallowNull { get; set; }

        [DataMember(Order = 14)]
        [JsonConverter(typeof(CamelCaseSampleEnumConverter))]
        public SampleCamelMode CamelMode { get; set; } = SampleCamelMode.FirstOption;

        [DataMember(Order = 15)]
        public SamplePermission Permissions { get; set; } = SamplePermission.Read | SamplePermission.Write;

        [DataMember(Order = 16)]
        public string DateLookingText { get; set; } = "2026-11-22T13:14:15Z";

        [DataMember(Order = 17)]
        public decimal PreciseAmount { get; set; } = 0.1234567890123456789012345678m;

        [DataMember(Order = 18)]
        public double LargeMagnitude { get; set; } = 1e100;

        [DataMember(Order = 19)]
        public double SmallMagnitude { get; set; } = 1e-100;

        [DataMember(Order = 20)]
        public double TinyPrecision { get; set; } = 1.5e-28;

        [DataMember(Order = 21)]
        public double? OptionalPrecision { get; set; } = 1.5e-28;

        [DataMember(Order = 22)]
        public List<double> DoubleSamples { get; set; } = new() { 1.5e-28 };

        [DataMember(Order = 23)]
        public Dictionary<string, double> DoubleMap { get; set; } = new() { ["tiny"] = 1.5e-28 };

        [DataMember]
        [IgnoreDataMember]
        public string IgnoredByContract { get; set; } = "must not appear";

        [DataMember]
        [Browsable(false)]
        public string HiddenRuntime { get; set; } = "must not appear";
    }

    [DataContract]
    public class RegexApplication : Pixel.Automation.Core.Application
    {
        [DataMember]
        [RegularExpression("[0-9]+")]
        public string? DigitsOnly { get; set; }

        [DataMember]
        [Required]
        [RegularExpression("[0-9]+")]
        public string RequiredDigits { get; set; } = "42";

        [DataMember]
        [JsonConverter(typeof(TwoDigitStringConverter))]
        [RegularExpression("[0-9]+")]
        public string? ConverterDigits { get; set; }

        [DataMember]
        [RegularExpression("a|ab")]
        public string? Alternation { get; set; }

        [DataMember]
        [RegularExpression("\\d+")]
        public string? UnicodeDigits { get; set; }

        [DataMember]
        [RegularExpression("[0-9]+?")]
        public string? LazyDigits { get; set; }
    }

    [DataContract]
    public class RequiredRegexApplication : Pixel.Automation.Core.Application
    {
        [DataMember]
        [Required]
        [RegularExpression("^(?:\\s*|accepted)$")]
        public string Value { get; set; } = string.Empty;

        [DataMember]
        [Required(AllowEmptyStrings = true)]
        [RegularExpression("^(?:|allowed)$")]
        public string EmptyAllowed { get; set; } = string.Empty;
    }

    [DataContract]
    public class DotNetOnlyRegexApplication : Pixel.Automation.Core.Application
    {
        [DataMember]
        [RegularExpression(@"\A[0-9]+\z")]
        public string Value { get; set; } = string.Empty;
    }

    [DataContract]
    public class NestedSettings
    {
        [DataMember]
        public string Label { get; set; } = string.Empty;
    }

    [DataContract]
    public class RecursiveNode
    {
        [DataMember]
        public string Value { get; set; } = string.Empty;

        [DataMember]
        public RecursiveNode? Next { get; set; }
    }

    [DataContract]
    public class FirstIdentity : ControlIdentity
    {
        [DataMember]
        public string FirstSelector { get; set; } = string.Empty;
        public override object Clone() => new FirstIdentity { Name = Name, FirstSelector = FirstSelector };
    }

    [DataContract]
    public class SecondIdentity : ControlIdentity
    {
        [DataMember]
        public int SecondIndex { get; set; }

        public override object Clone() => new SecondIdentity { Name = Name, SecondIndex = SecondIndex };
    }

    [DataContract]
    [ControlIdentityType(typeof(OptionalRegexIdentity))]
    public class OptionalRegexApplication : Pixel.Automation.Core.Application { }

    [DataContract]
    public class OptionalRegexIdentity : ControlIdentity
    {
        [DataMember]
        [RegularExpression("\\d+")]
        public string OptionalDigits { get; set; } = "unset";

        public override object Clone() => new OptionalRegexIdentity { Name = Name, OptionalDigits = OptionalDigits };
    }

    [DataContract]
    [ControlIdentityType(typeof(ForeignIdentity))]
    public class ForeignApplication : Pixel.Automation.Core.Application { }

    [DataContract]
    public class ForeignIdentity : ControlIdentity
    {
        [DataMember]
        public string ForeignValue { get; set; } = string.Empty;
        public override object Clone() => new ForeignIdentity { ForeignValue = ForeignValue };
    }

    public sealed record SampleCode(string Value);

    public sealed class SampleCodeConverter : JsonConverter<SampleCode>, IApplicationJsonSchemaProvider
    {
        public override SampleCode? ReadJson(JsonReader reader, Type objectType, SampleCode? existingValue, bool hasExistingValue, JsonSerializer serializer)
        {
            var text = (string?)reader.Value;
            if (reader.TokenType != JsonToken.String || text == null || !text.StartsWith("code:", StringComparison.Ordinal))
                throw new JsonSerializationException("Expected code:<value>.");
            return new SampleCode(text[5..]);
        }

        public override void WriteJson(JsonWriter writer, SampleCode? value, JsonSerializer serializer) => writer.WriteValue("code:" + value?.Value);
        public JsonElement CreateJsonSchema() => ToJsonElement(new JObject { ["type"] = "string", ["pattern"] = "^code:.+$" });
    }

    public sealed class TwoDigitStringConverter : JsonConverter, IApplicationJsonSchemaProvider
    {
        public override bool CanConvert(Type objectType) => objectType == typeof(string);
        public override object? ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer) =>
            reader.TokenType == JsonToken.Null ? null : (string?)reader.Value;
        public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer) => writer.WriteValue((string?)value);
        public JsonElement CreateJsonSchema() => ToJsonElement(new JObject
        {
            ["type"] = "string",
            ["pattern"] = "^[0-9]{2}$"
        });
    }

    [DataContract]
    public class ThrowingDefaultsApplication : Pixel.Automation.Core.Application
    {
        public ThrowingDefaultsApplication() => throw new InvalidOperationException("Default inspection failure.");
    }
}

internal static class ApplicationSchemaServiceTestExtensions
{
    public static object CreateApplication(this ApplicationSchemaService service, string typeKey, JObject settings)
    {
        var values = (JObject)settings.DeepClone();
        var applicationName = values.Property(nameof(IApplication.ApplicationName), StringComparison.Ordinal)?.Value.Type == JTokenType.Null
            ? null
            : (string?)values[nameof(IApplication.ApplicationName)];
        values.Remove(nameof(IApplication.ApplicationName));
        using var document = JsonDocument.Parse(values.ToString(Formatting.None));
        return service.CreateApplication(typeKey, applicationName, document.RootElement.Clone());
    }

    public static IControlIdentity CreateControlIdentity(this ApplicationSchemaService service, string applicationTypeKey, JObject values)
    {
        using var document = JsonDocument.Parse(values.ToString(Formatting.None));
        return service.CreateControlIdentity(applicationTypeKey, document.RootElement.Clone());
    }

    public static IControlIdentity CreateControlIdentity(this ApplicationSchemaService service, string applicationTypeKey, Type identityType, JObject values)
    {
        using var document = JsonDocument.Parse(values.ToString(Formatting.None));
        return service.CreateControlIdentity(applicationTypeKey, identityType, document.RootElement.Clone());
    }
}
