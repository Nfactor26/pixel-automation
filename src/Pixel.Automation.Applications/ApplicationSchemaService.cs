#nullable enable
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using NJsonSchema;
using Pixel.Automation.Core.Attributes;
using Pixel.Automation.Core.Interfaces;
using System.Collections;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Numerics;
using JsonDocument = System.Text.Json.JsonDocument;
using JsonElement = System.Text.Json.JsonElement;
using JsonValueKind = System.Text.Json.JsonValueKind;

namespace Pixel.Automation.Applications;

/// <summary>Pairs a registered control identity type with the JSON input it accepts.</summary>
public sealed record ControlIdentitySchema(Type IdentityType, JsonElement Schema);

/// <summary>Describes why an input identity discriminator could not select a registered identity.</summary>
public enum ControlIdentitySelectionFailureReason
{
    /// <summary>The discriminator was omitted while multiple identities are registered.</summary>
    IdentityTypeRequired,
    /// <summary>The discriminator string does not identify a registered identity.</summary>
    UnknownIdentityKind,
    /// <summary>The discriminator was supplied with a value that is not a string.</summary>
    InvalidDiscriminatorValue
}

/// <summary>Reports a typed identity selection failure without requiring callers to inspect message text.</summary>
public sealed class ControlIdentitySelectionException : Exception
{
    public ControlIdentitySelectionFailureReason Reason { get; }

    public ControlIdentitySelectionException(ControlIdentitySelectionFailureReason reason, string message)
        : base(message)
    {
        Reason = reason;
    }
}

public sealed class ApplicationSchemaException : Exception
{
    public Type RequestedType { get; }

    public ApplicationSchemaException(Type requestedType, Exception innerException)
        : base($"Could not generate a schema with defaults for '{requestedType.FullName}'.", innerException)
    {
        RequestedType = requestedType;
    }
}

public sealed class ApplicationValueConversionException : Exception
{
    public Type RequestedType { get; }

    public ApplicationValueConversionException(Type requestedType, Exception innerException)
        : base($"Could not convert JSON input for '{requestedType.FullName}': {innerException.Message}", innerException)
    {
        RequestedType = requestedType;
    }
}

/// <summary>
/// Describes editable application settings and control identities as JSON Schema,
/// then validates JSON input and creates the corresponding native objects.
/// </summary>
/// <remarks>
/// ApplicationTypeRegistry supplies installed application types. ControlIdentityTypeAttribute
/// supplies their supported control identities. The service uses persisted field metadata
/// to select editable properties and JSON converters to describe their values.
/// Callers save the resulting objects through the Designer's repository operations.
/// See docs/ApplicationSchemaService.md at the solution root for examples and the conversion flow.
/// </remarks>
public sealed class ApplicationSchemaService
{
    private const string IdentityKindProperty = "identityType";
    private static readonly HashSet<string> ManagedFields = new(StringComparer.Ordinal)
    {
        nameof(IApplication.ApplicationId), nameof(IApplication.ProcessId), nameof(IApplication.Hwnd),
        "TargetApplication"
    };

    private readonly IApplicationTypeRegistry typeRegistry;
    private readonly DefaultContractResolver contractResolver;
    private readonly JsonSerializerSettings jsonSettings;

    public ApplicationSchemaService(IApplicationTypeRegistry typeRegistry)
    {
        this.typeRegistry = typeRegistry ?? throw new ArgumentNullException(nameof(typeRegistry));
        contractResolver = new DefaultContractResolver();
        jsonSettings = new JsonSerializerSettings
        {
            ContractResolver = contractResolver,
            TypeNameHandling = TypeNameHandling.None,
            MissingMemberHandling = MissingMemberHandling.Error,
            NullValueHandling = NullValueHandling.Include,
            DefaultValueHandling = DefaultValueHandling.Include
        };
        jsonSettings.Converters.Add(new StringEnumConverter { AllowIntegerValues = false });
        jsonSettings.Converters.Add(new Iso8601TimeSpanConverter());
    }

    /// <summary>Describes the settings accepted by CreateApplication, including ApplicationName.</summary>
    /// <param name="typeKey">The stable key returned by ApplicationTypeRegistry.</param>
    /// <param name="includeDefaults">
    /// Creates an application instance and reads its initial property values when true.
    /// Only defaults that satisfy their property schemas are retained.
    /// </param>
    public JsonElement GetApplicationSettingsSchema(string typeKey, bool includeDefaults = false) =>
        ToJsonElement(GetApplicationSettingsSchemaToken(typeKey, includeDefaults));

    private JObject GetApplicationSettingsSchemaToken(string typeKey, bool includeDefaults)
    {
        var applicationType = typeRegistry.Resolve(typeKey).ApplicationType;
        try
        {
            var defaults = includeDefaults ? CreateInstance(applicationType) : null;
            return GenerateSchema(applicationType, defaults, includeDefaults, applicationRoot: true, Array.Empty<Type>());
        }
        catch (Exception exception) when (includeDefaults)
        {
            throw new ApplicationSchemaException(applicationType, Unwrap(exception));
        }
    }

    /// <summary>Describes each control identity registered by the application.</summary>
    /// <remarks>
    /// Multiple registered identities use identityType to select the type at each node,
    /// including nodes reached through Next.
    /// </remarks>
    /// <param name="applicationTypeKey">The owning application's stable type key.</param>
    /// <param name="includeDefaults">Creates identity instances to inspect their initial values when true.</param>
    public IReadOnlyList<ControlIdentitySchema> GetControlIdentitySchemas(string applicationTypeKey, bool includeDefaults = false)
    {
        var applicationType = typeRegistry.Resolve(applicationTypeKey).ApplicationType;
        var identityTypes = GetRegisteredIdentityTypes(applicationType);
        foreach (var identityType in identityTypes)
        {
            if (!typeof(IControlIdentity).IsAssignableFrom(identityType) || identityType.IsAbstract || identityType.IsInterface
                || identityType.GetConstructor(Type.EmptyTypes) == null)
            {
                throw new InvalidOperationException($"Application '{applicationType.FullName}' registers invalid control identity type '{identityType.FullName}'.");
            }
        }

        return identityTypes.Select(identityType =>
        {
            try
            {
                var defaults = includeDefaults ? CreateInstance(identityType) : null;
                return new ControlIdentitySchema(identityType,
                    ToJsonElement(GenerateSchema(identityType, defaults, includeDefaults, applicationRoot: false, identityTypes)));
            }
            catch (Exception exception) when (includeDefaults)
            {
                throw new ApplicationSchemaException(identityType, Unwrap(exception));
            }
        }).ToArray();
    }

    /// <summary>Projects committed application settings into a detached JSON object without runtime fields.</summary>
    public JsonElement GetApplicationSettingsValues(string typeKey, IApplication application)
    {
        ArgumentNullException.ThrowIfNull(application);
        var applicationType = typeRegistry.Resolve(typeKey).ApplicationType;
        if (!applicationType.IsInstanceOfType(application))
            throw new ArgumentException($"Application instance '{application.GetType().FullName}' does not match type key '{typeKey}'.", nameof(application));

        var settings = new JObject();
        var context = new SchemaContext(Array.Empty<Type>(), includeDefaults: false);
        foreach (var property in GetObjectContract(applicationType).Properties.Where(IsWritablePersistedProperty)
            .OrderBy(property => property.Order ?? int.MaxValue).ThenBy(property => property.PropertyName, StringComparer.Ordinal))
        {
            if (property.UnderlyingName == nameof(IApplication.ApplicationName)) continue;
            var value = property.ValueProvider?.GetValue(application);
            settings[property.PropertyName!] = BuildDefaultToken(value, property.PropertyType!, context,
                new HashSet<object>(ReferenceEqualityComparer.Instance), applicationRoot: false,
                GetPropertyConverter(property), GetPropertyItemConverter(property));
        }
        return ToJsonElement(settings);
    }

    /// <summary>Projects a registered native identity into a detached JSON object.</summary>
    public JsonElement GetControlIdentityValues(string applicationTypeKey, IControlIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var applicationType = typeRegistry.Resolve(applicationTypeKey).ApplicationType;
        var identityTypes = GetRegisteredIdentityTypes(applicationType);
        if (!identityTypes.Contains(identity.GetType()))
            throw new ArgumentException($"Identity type '{identity.GetType().FullName}' is not registered for '{applicationType.FullName}'.", nameof(identity));
        ValidateIdentityChain(identity, identityTypes, new HashSet<object>(ReferenceEqualityComparer.Instance));

        var context = new SchemaContext(identityTypes, includeDefaults: false);
        return ToJsonElement(BuildDefaultToken(identity, identity.GetType(), context,
            new HashSet<object>(ReferenceEqualityComparer.Instance), applicationRoot: false));
    }

    /// <summary>Validates settings and creates an application with the supplied values.</summary>
    /// <remarks>Omitted properties keep their constructor defaults. The caller persists the returned object.</remarks>
    public object CreateApplication(string typeKey, string? applicationName, JsonElement? settings = null)
    {
        var applicationType = typeRegistry.Resolve(typeKey).ApplicationType;
        try
        {
            if (settings.HasValue)
                ValidateNoDuplicateProperties(settings.Value);
            var values = settings.HasValue
                ? ParseObject(settings.Value, applicationType, Array.Empty<Type>(), applicationRoot: true)
                : new JObject();
            if (values.Property(nameof(IApplication.ApplicationName), StringComparison.Ordinal) != null)
                throw new JsonSerializationException("ApplicationName is supplied separately and cannot be included in settings.");
            if (applicationName != null)
                values[nameof(IApplication.ApplicationName)] = applicationName;

            ValidateRegularExpressionAttributes(applicationType, values);
            ValidateInput(GetApplicationSettingsSchemaToken(typeKey, includeDefaults: false), values);
            var instance = CreateInstance(applicationType);
            ApplyValues(applicationType, instance, values, applicationRoot: true, Array.Empty<Type>());
            return instance;
        }
        catch (Exception exception)
        {
            throw new ApplicationValueConversionException(applicationType, Unwrap(exception));
        }
    }

    /// <summary>Validates a partial settings patch and applies it to a detached application instance.</summary>
    /// <remarks>Omitted properties are left unchanged. ApplicationName is handled as a first-class field.</remarks>
    public IApplication ApplyApplicationSettingsPatch(string typeKey, IApplication application, string? applicationName,
        JsonElement? settingsPatch)
    {
        ArgumentNullException.ThrowIfNull(application);
        var applicationType = typeRegistry.Resolve(typeKey).ApplicationType;
        if (!applicationType.IsInstanceOfType(application))
            throw new ArgumentException($"Application instance '{application.GetType().FullName}' does not match type key '{typeKey}'.", nameof(application));

        try
        {
            JObject values;
            if (settingsPatch.HasValue)
            {
                ValidateNoDuplicateProperties(settingsPatch.Value);
                if (settingsPatch.Value.ValueKind != JsonValueKind.Object)
                    throw new JsonSerializationException("Settings patch must be a JSON object.");
                values = ParseObject(settingsPatch.Value, applicationType, Array.Empty<Type>(), applicationRoot: true);
                if (values.Property(nameof(IApplication.ApplicationName), StringComparison.Ordinal) != null)
                    throw new JsonSerializationException("ApplicationName is supplied separately and cannot be included in settings.");

                ValidateRegularExpressionAttributes(applicationType, values);
                var patchSchema = GetApplicationSettingsSchemaToken(typeKey, includeDefaults: false);
                patchSchema.Remove("required");
                ValidateInput(patchSchema, values);
            }
            else
            {
                values = new JObject();
            }

            if (applicationName != null)
                values[nameof(IApplication.ApplicationName)] = applicationName;
            ApplyValues(applicationType, application, values, applicationRoot: true, Array.Empty<Type>());
            return application;
        }
        catch (Exception exception)
        {
            throw new ApplicationValueConversionException(applicationType, Unwrap(exception));
        }
    }

    /// <summary>Selects a registered identity using identityType and converts its JSON input.</summary>
    /// <remarks>A single registered identity can be selected implicitly when identityType is omitted.</remarks>
    public IControlIdentity CreateControlIdentity(string applicationTypeKey, JsonElement values)
    {
        var applicationType = typeRegistry.Resolve(applicationTypeKey).ApplicationType;
        if (values.ValueKind != JsonValueKind.Object)
            throw new ControlIdentitySelectionException(ControlIdentitySelectionFailureReason.InvalidDiscriminatorValue,
                "Control identity input must be a JSON object.");
        try
        {
            ValidateNoDuplicateProperties(values);
        }
        catch (JsonSerializationException exception)
        {
            throw new ApplicationValueConversionException(applicationType, exception);
        }

        var identityTypes = GetRegisteredIdentityTypes(applicationType);
        var hasDiscriminator = values.TryGetProperty(IdentityKindProperty, out var identityKind);
        Type? identityType;
        if (!hasDiscriminator)
        {
            if (identityTypes.Length == 1) return CreateControlIdentity(applicationTypeKey, identityTypes[0], values);
            throw new ControlIdentitySelectionException(ControlIdentitySelectionFailureReason.IdentityTypeRequired,
                $"Property '{IdentityKindProperty}' is required when application '{applicationType.FullName}' has multiple identity types.");
        }

        if (identityKind.ValueKind != JsonValueKind.String)
            throw new ControlIdentitySelectionException(ControlIdentitySelectionFailureReason.InvalidDiscriminatorValue,
                $"Property '{IdentityKindProperty}' must be a registered identity type key string.");

        var discriminator = identityKind.GetString();
        identityType = identityTypes.SingleOrDefault(type => ApplicationTypeRegistry.GetTypeKey(type) == discriminator);
        if (identityType == null)
            throw new ControlIdentitySelectionException(ControlIdentitySelectionFailureReason.UnknownIdentityKind,
                $"Unknown or unregistered identity kind '{discriminator}' for application '{applicationType.FullName}'.");
        return CreateControlIdentity(applicationTypeKey, identityType, values);
    }

    /// <summary>Validates and creates an explicitly selected registered identity.</summary>
    /// <remarks>The JSON input still follows the generated schema's identityType requirements.</remarks>
    public IControlIdentity CreateControlIdentity(string applicationTypeKey, Type identityType, JsonElement values)
    {
        var applicationType = typeRegistry.Resolve(applicationTypeKey).ApplicationType;
        var registeredTypes = GetRegisteredIdentityTypes(applicationType);
        if (!registeredTypes.Contains(identityType))
        {
            throw new ArgumentException($"'{identityType.FullName}' is not registered for application '{applicationType.FullName}'.", nameof(identityType));
        }

        try
        {
            ValidateNoDuplicateProperties(values);
            var input = ParseObject(values, identityType, registeredTypes);
            ValidateRegularExpressionAttributes(identityType, StripIdentityKind(input));
            ValidateIdentityInput(applicationType, identityType, input, registeredTypes);
            var identity = (IControlIdentity)CreateInstance(identityType);
            ApplyValues(identityType, identity, StripIdentityKind(input), applicationRoot: false, registeredTypes);
            return identity;
        }
        catch (Exception exception)
        {
            throw new ApplicationValueConversionException(identityType, Unwrap(exception));
        }
    }

    private JObject GenerateSchema(Type rootType, object? defaults, bool includeDefaults, bool applicationRoot,
        IReadOnlyList<Type> identityTypes)
    {
        var context = new SchemaContext(identityTypes, includeDefaults);
        var rootKey = DefinitionKey(rootType);
        // Register the root before visiting its properties so Next can refer back to it.
        context.Definitions[rootKey] = new JObject();
        var rootSchema = BuildObjectSchema(rootType, defaults, context, applicationRoot);
        context.Definitions[rootKey] = (JObject)rootSchema.DeepClone();
        rootSchema["$schema"] = "http://json-schema.org/draft-07/schema#";
        if (context.Definitions.Count > 0)
        {
            rootSchema["definitions"] = context.Definitions;
        }
        RemoveInvalidDefaults(rootSchema);
        return rootSchema;
    }

    private JObject BuildObjectSchema(Type type, object? defaults, SchemaContext context, bool applicationRoot)
    {
        var schema = new JObject { ["type"] = "object", ["title"] = type.Name, ["properties"] = new JObject() };
        var properties = (JObject)schema["properties"]!;
        var requiredProperties = new JArray();
        var contract = GetObjectContract(type);
        foreach (var property in contract.Properties.Where(IsWritablePersistedProperty).OrderBy(p => p.Order ?? int.MaxValue).ThenBy(p => p.PropertyName, StringComparer.Ordinal))
        {
            if (applicationRoot && property.UnderlyingName == nameof(IApplication.ApplicationName)) continue;
            var requiredAttribute = property.AttributeProvider?.GetAttributes(typeof(RequiredAttribute), inherit: true)
                .OfType<RequiredAttribute>().FirstOrDefault();
            var regularExpressionAttribute = property.AttributeProvider?.GetAttributes(typeof(RegularExpressionAttribute), inherit: true)
                .OfType<RegularExpressionAttribute>().FirstOrDefault();
            var descriptionAttribute = property.AttributeProvider?.GetAttributes(typeof(DescriptionAttribute), inherit: true)
                .OfType<DescriptionAttribute>().FirstOrDefault();
            var clrProperty = ResolveClrProperty(type, property);
            var nullability = GetNullabilityInfo(clrProperty);
            var allowsNullValue = !property.PropertyType!.IsValueType
                || Nullable.GetUnderlyingType(property.PropertyType) != null;
            var explicitJsonAllowsNull = allowsNullValue && property.AttributeProvider?.GetAttributes(typeof(JsonPropertyAttribute), inherit: true)
                .OfType<JsonPropertyAttribute>().Any(attribute => attribute.Required == Required.AllowNull) == true;
            var propertyAllowsNull = AllowsNullInput(property, requiredAttribute, clrProperty, nullability,
                explicitJsonAllowsNull);
            var propertyDefault = defaults == null ? null : property.ValueProvider?.GetValue(defaults);
            var hasDefault = context.IncludeDefaults && defaults != null;
            var propertySchema = BuildTypeSchema(property.PropertyType!, propertyDefault, hasDefault, context,
                nullability, GetPropertyConverter(property), GetPropertyItemConverter(property),
                propertyAllowsNull);
            if (descriptionAttribute != null)
                propertySchema["description"] ??= descriptionAttribute.Description;
            if (regularExpressionAttribute != null)
            {
                if (TryCreateJsonSchemaRegexTranslation(regularExpressionAttribute.Pattern, out var translatedPattern, out var limitation))
                {
                    propertySchema = AddRegularExpressionConstraint(propertySchema, translatedPattern,
                        allowNull: propertyAllowsNull,
                        allowEmpty: requiredAttribute == null || requiredAttribute.AllowEmptyStrings);
                    propertySchema["description"] ??= regularExpressionAttribute.ErrorMessage ?? "Value must match the supported format.";
                }
                else
                {
                    var validationNote = $"Validated by .NET RegularExpressionAttribute on the server; no portable JSON Schema pattern is published. {limitation}";
                    var existingDescription = propertySchema["description"]?.Value<string>();
                    propertySchema["description"] = string.IsNullOrWhiteSpace(existingDescription)
                        ? validationNote
                        : $"{existingDescription} {validationNote}";
                }
            }
            if (requiredAttribute != null)
            {
                if (property.PropertyType == typeof(string) && !requiredAttribute.AllowEmptyStrings
                    && regularExpressionAttribute == null)
                {
                    propertySchema["description"] ??= "A non-whitespace string is required.";
                    propertySchema["minLength"] = 1;
                    propertySchema["pattern"] = "\\S";
                }
                else if (property.PropertyType == typeof(string) && !requiredAttribute.AllowEmptyStrings
                    && regularExpressionAttribute != null)
                {
                    propertySchema["description"] ??= "A non-whitespace string is required.";
                    propertySchema["minLength"] = 1;
                    AddPatternConstraint(propertySchema, "\\S");
                }
                else
                {
                    propertySchema["description"] ??= requiredAttribute.ErrorMessage ?? "A value is required.";
                }
                requiredProperties.Add(property.PropertyName);
            }
            if (hasDefault)
            {
                propertySchema["default"] = BuildDefaultToken(propertyDefault, property.PropertyType!, context,
                    new HashSet<object>(ReferenceEqualityComparer.Instance), applicationRoot: false,
                    GetPropertyConverter(property), GetPropertyItemConverter(property));
            }
            properties[property.PropertyName!] = propertySchema;
        }
        if (requiredProperties.Count > 0)
            schema["required"] = requiredProperties;

        if (applicationRoot)
        {
            var appNameSchema = new JObject
            {
                ["anyOf"] = new JArray(new JObject { ["type"] = "string" }, new JObject { ["type"] = "null" })
            };
            if (context.IncludeDefaults && defaults is IApplication application)
            {
                appNameSchema["default"] = application.ApplicationName == null ? JValue.CreateNull() : new JValue(application.ApplicationName);
            }
            properties[nameof(IApplication.ApplicationName)] = appNameSchema;
        }
        if (context.IdentityTypes.Contains(type))
        {
            var identityKindSchema = new JObject
            {
                ["type"] = "string",
                ["enum"] = new JArray(ApplicationTypeRegistry.GetTypeKey(type)),
                ["description"] = "Stable identity type key used to select this registered identity kind."
            };
            if (context.IncludeDefaults)
                identityKindSchema["default"] = ApplicationTypeRegistry.GetTypeKey(type);
            properties[IdentityKindProperty] = identityKindSchema;
            if (context.IdentityTypes.Count > 1)
            {
                if (schema["required"] is not JArray required)
                    schema["required"] = required = new JArray();
                required.Add(IdentityKindProperty);
            }
        }
        schema["additionalProperties"] = false;
        return schema;
    }

    private static void AddPatternConstraint(JObject schema, string pattern)
    {
        // JSON Schema only allows one pattern keyword at a level, so retain each independent rule under allOf.
        if (schema.TryGetValue("pattern", out var existingPattern))
        {
            schema.Remove("pattern");
            if (schema["allOf"] is not JArray constraints)
            {
                constraints = new JArray();
                schema["allOf"] = constraints;
            }
            constraints.Add(new JObject { ["pattern"] = existingPattern.DeepClone() });
        }

        if (schema["allOf"] is not JArray allOf)
        {
            allOf = new JArray();
            schema["allOf"] = allOf;
        }
        allOf.Add(new JObject { ["pattern"] = pattern });
    }

    private static JObject AddRegularExpressionConstraint(JObject schema, string pattern, bool allowNull, bool allowEmpty)
    {
        var alternatives = new JArray
        {
            new JObject
            {
                ["type"] = "string",
                ["pattern"] = pattern
            }
        };
        if (allowEmpty)
            alternatives.Add(new JObject { ["type"] = "string", ["enum"] = new JArray(string.Empty) });
        if (allowNull)
            alternatives.Add(new JObject { ["type"] = "null" });

        return new JObject
        {
            ["allOf"] = new JArray(
                schema,
                new JObject { ["anyOf"] = alternatives })
        };
    }

    private static bool TryCreateJsonSchemaRegexTranslation(string pattern, out string translatedPattern, out string limitation)
    {
        try
        {
            _ = new Regex(pattern);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException($"RegularExpressionAttribute pattern '{pattern}' is invalid.", exception);
        }

        var expression = pattern;
        const string absoluteEndAssertion = "$(?![\\s\\S])";
        if (expression.EndsWith(absoluteEndAssertion, StringComparison.Ordinal))
            expression = expression[..^absoluteEndAssertion.Length] + "$";

        var inCharacterClass = false;
        var escaped = false;
        var hasAlternation = false;
        var unsupportedReason = "the pattern is outside the portable subset (ASCII literals, positive character classes, and ordinary quantifiers).";
        for (var index = 0; index < expression.Length; index++)
        {
            var current = expression[index];
            if (current > 0x7f)
            {
                translatedPattern = string.Empty;
                limitation = unsupportedReason;
                return false;
            }

            if (escaped)
            {
                if (current is not ('.' or '^' or '$' or '|' or '?' or '*' or '+' or '(' or ')' or '[' or ']' or '{' or '}' or '\\' or '-'))
                {
                    translatedPattern = string.Empty;
                    limitation = $"The .NET escape '\\{current}' is not in the portable subset.";
                    return false;
                }
                escaped = false;
                continue;
            }

            if (current == '\\')
            {
                escaped = true;
                continue;
            }

            if (inCharacterClass)
            {
                if (current == '^' || current == '.' || current == '[')
                {
                    translatedPattern = string.Empty;
                    limitation = "Negated and nested character classes are not in the portable subset.";
                    return false;
                }
                if (current == ']') inCharacterClass = false;
                continue;
            }

            if (current == '[')
            {
                inCharacterClass = true;
                continue;
            }

            if (current == '.' || current == ']' || current == '^' && index != 0
                || current == '$' && index != expression.Length - 1)
            {
                translatedPattern = string.Empty;
                limitation = "Anchors, unmatched brackets and dot matching are limited to the portable subset.";
                return false;
            }

            if (current == '|') hasAlternation = true;
            if (current == '?' && index > 0 && expression[index - 1] is '*' or '+' or '?' or '}')
            {
                translatedPattern = string.Empty;
                limitation = "Lazy quantifiers are server-only because DataAnnotations observes the first .NET match.";
                return false;
            }
            if (current == '(' && index + 1 < expression.Length && expression[index + 1] == '?')
            {
                if (index + 2 >= expression.Length || expression[index + 2] != ':')
                {
                    translatedPattern = string.Empty;
                    limitation = "Lookarounds and .NET-specific group constructs are not in the portable subset.";
                    return false;
                }
                index += 2;
            }
        }

        if (hasAlternation && !IsAnchoredGroupedAlternation(expression))
        {
            translatedPattern = string.Empty;
            limitation = "Unanchored alternation can select different matches in DataAnnotations and JSON Schema validators.";
            return false;
        }

        translatedPattern = $"^(?:{pattern})(?![\\s\\S])";
        limitation = string.Empty;
        return true;
    }

    private static bool IsAnchoredGroupedAlternation(string pattern) =>
        (pattern.StartsWith("^(?:", StringComparison.Ordinal) || pattern.StartsWith("^(", StringComparison.Ordinal))
        && (pattern.EndsWith(")$", StringComparison.Ordinal)
            || pattern.EndsWith(")$(?![\\s\\S])", StringComparison.Ordinal));

    private JObject BuildTypeSchema(Type declaredType, object? defaults, bool hasDefault, SchemaContext context,
        NullabilityInfo? nullability = null, JsonConverter? converter = null, JsonConverter? itemConverter = null, bool? allowNull = null)
    {
        var nullableType = Nullable.GetUnderlyingType(declaredType);
        var type = nullableType ?? declaredType;
        JObject schema;
        converter ??= GetTypeConverter(type);
        if (converter is IApplicationJsonSchemaProvider schemaProvider)
        {
            var converterSchema = schemaProvider.CreateJsonSchema();
            schema = ParseObject(converterSchema);
        }
        else if (converter != null && converter is not StringEnumConverter)
        {
            throw new InvalidOperationException($"JSON converter '{converter.GetType().FullName}' must implement {nameof(IApplicationJsonSchemaProvider)} to describe its JSON representation.");
        }
        else if (type == typeof(string) || type == typeof(char) || type == typeof(Uri) || type == typeof(Guid)
            || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan))
        {
            schema = new JObject { ["type"] = "string" };
            if (type == typeof(Uri)) schema["format"] = "uri";
            else if (type == typeof(DateTime) || type == typeof(DateTimeOffset)) schema["format"] = "date-time";
            else if (type == typeof(Guid)) schema["format"] = "uuid";
            else if (type == typeof(TimeSpan)) schema["format"] = "duration";
        }
        else if (type.IsEnum)
        {
            schema = BuildEnumSchema(type, converter);
        }
        else if (type == typeof(bool))
        {
            schema = new JObject { ["type"] = "boolean" };
        }
        else if (IsInteger(type))
        {
            schema = new JObject { ["type"] = "integer" };
        }
        else if (IsNumber(type))
        {
            schema = new JObject { ["type"] = "number" };
        }
        else if (TryGetDictionaryTypes(type, out _, out var valueType))
        {
            var valueNullability = nullability?.GenericTypeArguments.Length > 1 ? nullability.GenericTypeArguments[1] : null;
            schema = new JObject { ["type"] = "object", ["additionalProperties"] = BuildTypeSchema(valueType, null, false, context, valueNullability, itemConverter) };
        }
        else if (TryGetCollectionElementType(type, out var elementType))
        {
            var itemNullability = nullability?.ElementType ?? (nullability?.GenericTypeArguments.Length > 0 ? nullability.GenericTypeArguments[0] : null);
            schema = new JObject { ["type"] = "array", ["items"] = BuildTypeSchema(elementType, null, false, context, itemNullability, itemConverter) };
        }
        else if (type == typeof(object) || type.IsInterface || type.IsAbstract)
        {
            if (typeof(IControlIdentity).IsAssignableFrom(type) && context.IdentityTypes.Count > 0)
            {
                schema = new JObject { ["oneOf"] = new JArray(context.IdentityTypes.Select(identityType => GetDefinitionReference(identityType, context, null))) };
            }
            else schema = new JObject();
        }
        else
        {
            schema = GetDefinitionReference(type, context, defaults);
        }

        if (allowNull ?? AllowsNull(declaredType, nullability))
        {
            schema = new JObject { ["anyOf"] = new JArray(schema, new JObject { ["type"] = "null" }) };
        }
        return schema;
    }

    private JObject GetDefinitionReference(Type type, SchemaContext context, object? defaults)
    {
        var key = DefinitionKey(type);
        if (!context.Definitions.ContainsKey(key))
        {
            context.Definitions[key] = new JObject();
            context.Definitions[key] = BuildObjectSchema(type, defaults, context, applicationRoot: false);
        }
        return new JObject { ["$ref"] = $"#/definitions/{key}" };
    }

    private JToken BuildDefaultToken(object? value, Type declaredType, SchemaContext context, HashSet<object> ancestors,
        bool applicationRoot, JsonConverter? converter = null, JsonConverter? itemConverter = null)
    {
        if (value == null) return JValue.CreateNull();
        var type = Nullable.GetUnderlyingType(declaredType) ?? declaredType;
        if (value is IControlIdentity identityNode)
        {
            if (!context.IdentityTypes.Contains(identityNode.GetType()))
                throw new JsonSerializationException($"Identity type '{identityNode.GetType().FullName}' is not registered for this application.");
            if (type.IsInterface || type.IsAbstract)
            {
                if (!type.IsInstanceOfType(identityNode))
                    throw new JsonSerializationException($"Identity type '{identityNode.GetType().FullName}' cannot be assigned to '{type.FullName}'.");
                type = identityNode.GetType();
            }
        }
        converter ??= GetTypeConverter(type);
        if (converter != null)
        {
            var writer = new JTokenWriter();
            converter.WriteJson(writer, value, JsonSerializer.Create(jsonSettings));
            return writer.Token ?? JValue.CreateNull();
        }
        if (IsScalar(type)) return JToken.FromObject(value, JsonSerializer.Create(jsonSettings));
        if (TryGetDictionaryTypes(type, out _, out var valueType) && value is IDictionary dictionary)
        {
            var result = new JObject();
            foreach (DictionaryEntry entry in dictionary)
            {
                result[Convert.ToString(entry.Key, CultureInfo.InvariantCulture)!] = BuildDefaultToken(entry.Value, valueType, context, ancestors, false, itemConverter);
            }
            return result;
        }
        if (TryGetCollectionElementType(type, out var elementType) && value is IEnumerable collection)
        {
            var result = new JArray();
            foreach (var item in collection) result.Add(BuildDefaultToken(item, elementType, context, ancestors, false, itemConverter));
            return result;
        }
        if (!type.IsValueType && !ancestors.Add(value))
        {
            throw new InvalidOperationException($"A default value for '{type.FullName}' contains a recursive object graph.");
        }

        try
        {
            var result = new JObject();
            foreach (var property in GetObjectContract(type).Properties.Where(IsWritablePersistedProperty))
            {
                if (applicationRoot && property.UnderlyingName == nameof(IApplication.ApplicationName)) continue;
                var memberValue = property.ValueProvider?.GetValue(value);
                result[property.PropertyName!] = BuildDefaultToken(memberValue, property.PropertyType!, context, ancestors, false,
                    GetPropertyConverter(property), GetPropertyItemConverter(property));
            }
            if (applicationRoot && value is IApplication application)
            {
                result[nameof(IApplication.ApplicationName)] = application.ApplicationName == null ? JValue.CreateNull() : new JValue(application.ApplicationName);
            }
            if (context.IdentityTypes.Contains(type))
                result[IdentityKindProperty] = ApplicationTypeRegistry.GetTypeKey(type);
            return result;
        }
        finally
        {
            if (!type.IsValueType) ancestors.Remove(value);
        }
    }

    private void ApplyValues(Type type, object instance, JObject values, bool applicationRoot, IReadOnlyList<Type> identityTypes)
    {
        var contract = GetObjectContract(type);
        foreach (var input in values.Properties())
        {
            if (applicationRoot && input.Name == nameof(IApplication.ApplicationName))
            {
                if (input.Value.Type != JTokenType.Null && input.Value.Type != JTokenType.String)
                    throw new JsonSerializationException("ApplicationName must be a string or null.");
                ((IApplication)instance).ApplicationName = input.Value.Type == JTokenType.Null ? null : input.Value.Value<string>();
                continue;
            }

            var property = contract.Properties.FirstOrDefault(candidate => candidate.PropertyName == input.Name && IsWritablePersistedProperty(candidate));
            if (property == null)
            {
                throw new JsonSerializationException($"Property '{input.Name}' is not a writable persisted field on '{type.FullName}'.");
            }
            var converted = ConvertToken(input.Value, property.PropertyType!, identityTypes,
                GetPropertyConverter(property), GetPropertyItemConverter(property));
            property.ValueProvider!.SetValue(instance, converted);
        }

        if (instance is IValidatableObject validatable)
        {
            var validationErrors = validatable.Validate(new ValidationContext(instance)).ToArray();
            if (validationErrors.Length > 0)
            {
                var messages = validationErrors.Select(error =>
                {
                    var memberPath = string.Join(", ", error.MemberNames);
                    return string.IsNullOrWhiteSpace(memberPath) ? error.ErrorMessage : $"{memberPath}: {error.ErrorMessage}";
                });
                throw new JsonSerializationException($"Input validation failed: {string.Join("; ", messages)}");
            }
        }
    }

    private void ValidateIdentityInput(Type applicationType, Type rootIdentityType, JObject values, IReadOnlyList<Type> identityTypes)
    {
        if (!identityTypes.Contains(rootIdentityType))
            throw new ArgumentException($"'{rootIdentityType.FullName}' is not registered for application '{applicationType.FullName}'.", nameof(rootIdentityType));
        var schema = GenerateSchema(rootIdentityType, null, includeDefaults: false, applicationRoot: false, identityTypes);
        ValidateInput(schema, values);
    }

    private void ValidateRegularExpressionAttributes(Type objectType, JObject values, string path = "$")
    {
        var contract = GetObjectContract(objectType);
        foreach (var input in values.Properties())
        {
            var property = contract.Properties.FirstOrDefault(candidate => candidate.PropertyName == input.Name
                && IsWritablePersistedProperty(candidate));
            if (property == null) continue;

            var propertyType = property.PropertyType!;
            var regularExpression = property.AttributeProvider?.GetAttributes(typeof(RegularExpressionAttribute), inherit: true)
                .OfType<RegularExpressionAttribute>().FirstOrDefault();
            if (regularExpression != null && propertyType == typeof(string)
                && (input.Value.Type is JTokenType.String or JTokenType.Null)
                && !regularExpression.IsValid(input.Value.Type == JTokenType.Null ? null : input.Value.Value<string>()))
            {
                throw new JsonSerializationException($"Value at '{path}.{input.Name}' does not satisfy its RegularExpressionAttribute.");
            }

        }
    }

    private static JObject StripIdentityKind(JObject values)
    {
        var copy = (JObject)values.DeepClone();
        copy.Remove(IdentityKindProperty);
        return copy;
    }

    private static void ValidateIdentityChain(IControlIdentity identity, IReadOnlyList<Type> registeredTypes, HashSet<object> ancestors)
    {
        if (!registeredTypes.Contains(identity.GetType()))
            throw new JsonSerializationException($"Identity type '{identity.GetType().FullName}' is not registered for this application.");
        if (!ancestors.Add(identity))
            throw new JsonSerializationException("The control identity chain contains a cycle.");

        try
        {
            if (identity.Next != null)
                ValidateIdentityChain(identity.Next, registeredTypes, ancestors);
        }
        finally
        {
            ancestors.Remove(identity);
        }
    }

    private static bool AllowsNull(Type type, NullabilityInfo? nullability, JsonProperty? property = null)
    {
        var nullableValueType = Nullable.GetUnderlyingType(type) != null;
        var referenceType = !type.IsValueType;
        if (!nullableValueType && !referenceType) return false;

        if (property?.Required is Required.Always or Required.DisallowNull) return false;
        if (property?.AttributeProvider?.GetAttributes(typeof(DisallowNullAttribute), inherit: true).Any() == true) return false;
        if (property?.Required == Required.AllowNull) return true;
        if (nullableValueType) return true;

        // Unknown reference annotations occur in nullable-disabled plugins. Treat them as nullable;
        // this also admits legitimate null instance defaults without widening non-nullable value types.
        return nullability?.ReadState != NullabilityState.NotNull;
    }

    private static bool AllowsNullInput(JsonProperty property, RequiredAttribute? requiredAttribute,
        PropertyInfo? clrProperty, NullabilityInfo? nullability, bool explicitlyAllowsJsonNull)
    {
        if (requiredAttribute != null || HasDisallowNullAnnotation(clrProperty)) return false;
        if (explicitlyAllowsJsonNull) return true;

        var inferredWriteDisallowsNull = clrProperty != null
            && nullability?.WriteState == NullabilityState.NotNull;

        return !inferredWriteDisallowsNull && AllowsNull(property.PropertyType!, nullability, property);
    }

    private static bool HasDisallowNullAnnotation(PropertyInfo? property)
    {
        if (property == null) return false;
        return property.IsDefined(typeof(DisallowNullAttribute), inherit: true)
            || property.SetMethod?.GetParameters().Any(parameter =>
                parameter.IsDefined(typeof(DisallowNullAttribute), inherit: true)) == true;
    }

    private static PropertyInfo? ResolveClrProperty(Type declaringType, JsonProperty property)
    {
        var propertyName = property.UnderlyingName ?? property.PropertyName ?? string.Empty;
        return declaringType.GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? declaringType.GetProperty(property.PropertyName ?? string.Empty,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    }

    private static void RemoveInvalidDefaults(JObject rootSchema)
    {
        // Validate defaults after all definitions exist, including recursive references.
        Visit(rootSchema);

        void Visit(JObject schemaNode)
        {
            if (schemaNode["properties"] is JObject properties)
            {
                foreach (var property in properties.Properties())
                {
                    if (property.Value is not JObject propertySchema) continue;
                    if (propertySchema.TryGetValue("default", out var defaultValue)
                        && !IsValidDefault(rootSchema, property.Name, propertySchema, defaultValue))
                    {
                        propertySchema.Remove("default");
                    }
                    Visit(propertySchema);
                }
            }

            foreach (var keyword in new[] { "items", "additionalProperties" })
            {
                if (schemaNode[keyword] is JObject child) Visit(child);
            }
            foreach (var keyword in new[] { "anyOf", "oneOf", "allOf" })
            {
                if (schemaNode[keyword] is JArray alternatives)
                    foreach (var child in alternatives.OfType<JObject>()) Visit(child);
            }
            if (schemaNode["definitions"] is JObject definitions)
                foreach (var definition in definitions.Properties().Select(property => property.Value).OfType<JObject>()) Visit(definition);
        }
    }

    private static bool IsValidDefault(JObject rootSchema, string propertyName, JObject propertySchema, JToken value)
    {
        var schema = new JObject
        {
            ["$schema"] = rootSchema["$schema"]?.DeepClone(),
            ["type"] = "object",
            ["properties"] = new JObject
            {
                [propertyName] = WithoutDefault(propertySchema)
            },
            ["additionalProperties"] = true
        };
        if (rootSchema["definitions"] is JObject definitions)
            schema["definitions"] = definitions.DeepClone();

        var input = new JObject { [propertyName] = value.DeepClone() };
        var validator = JsonSchema.FromJsonAsync(schema.ToString(Formatting.None)).GetAwaiter().GetResult();
        return validator.Validate(input).Count == 0;
    }

    private static JObject WithoutDefault(JObject schema)
    {
        var copy = (JObject)schema.DeepClone();
        copy.Remove("default");
        return copy;
    }

    private static void ValidateInput(JObject schema, JObject values)
    {
        var validator = JsonSchema.FromJsonAsync(schema.ToString(Formatting.None)).GetAwaiter().GetResult();
        var errors = validator.Validate(values);
        if (errors.Count > 0)
            throw new JsonSerializationException("Input does not match the generated JSON schema: " +
                string.Join("; ", errors.Select(error => $"{error.Path}: {error.Kind}")));
    }

    private static void ValidateNoDuplicateProperties(JsonElement value, string path = "$")
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var propertyNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                var propertyPath = $"{path}[{System.Text.Json.JsonSerializer.Serialize(property.Name)}]";
                if (!propertyNames.Add(property.Name))
                {
                    throw new JsonSerializationException(
                        $"Duplicate JSON property '{property.Name}' at '{propertyPath}'.");
                }

                ValidateNoDuplicateProperties(property.Value, propertyPath);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in value.EnumerateArray())
                ValidateNoDuplicateProperties(item, $"{path}[{index++}]");
        }
    }

    private static JObject ParseObject(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new JsonSerializationException("JSON input must be an object.");
        return (JObject)ToNewtonsoftToken(value);
    }

    private JObject ParseObject(JsonElement value, Type objectType, IReadOnlyList<Type> identityTypes,
        bool applicationRoot = false)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new JsonSerializationException("JSON input must be an object.");

        var contract = GetObjectContract(objectType);
        var result = new JObject();
        foreach (var inputProperty in value.EnumerateObject())
        {
            if (applicationRoot && inputProperty.Name == nameof(IApplication.ApplicationName))
            {
                result[inputProperty.Name] = ToNewtonsoftToken(inputProperty.Value);
                continue;
            }

            var property = contract.Properties.FirstOrDefault(candidate => candidate.PropertyName == inputProperty.Name);
            if (property == null)
            {
                result[inputProperty.Name] = ToNewtonsoftToken(inputProperty.Value);
                continue;
            }

            result[inputProperty.Name] = ParseInputToken(inputProperty.Value, property.PropertyType!, identityTypes,
                GetPropertyConverter(property), GetPropertyItemConverter(property));
        }
        return result;
    }

    private JToken ParseInputToken(JsonElement value, Type declaredType, IReadOnlyList<Type> identityTypes,
        JsonConverter? converter = null, JsonConverter? itemConverter = null)
    {
        if (value.ValueKind == JsonValueKind.Null) return JValue.CreateNull();

        var type = Nullable.GetUnderlyingType(declaredType) ?? declaredType;
        converter ??= GetTypeConverter(type);
        if (converter != null)
            return ToNewtonsoftToken(value);

        if (value.ValueKind == JsonValueKind.Number && (IsInteger(type) || IsNumber(type)))
            return ParseNumber(value, type);

        if (TryGetDictionaryTypes(type, out var keyType, out var valueType) && value.ValueKind == JsonValueKind.Object)
        {
            var dictionary = new JObject();
            foreach (var entry in value.EnumerateObject())
            {
                var key = ConvertToken(new JValue(entry.Name), keyType, identityTypes);
                dictionary[Convert.ToString(key, CultureInfo.InvariantCulture)!] =
                    ParseInputToken(entry.Value, valueType, identityTypes, itemConverter);
            }
            return dictionary;
        }

        if (TryGetCollectionElementType(type, out var elementType) && value.ValueKind == JsonValueKind.Array)
        {
            var collection = new JArray();
            foreach (var item in value.EnumerateArray())
                collection.Add(ParseInputToken(item, elementType, identityTypes, itemConverter));
            return collection;
        }

        if (value.ValueKind == JsonValueKind.Object && type != typeof(object))
        {
            if (type.IsInterface || type.IsAbstract)
            {
                if (!typeof(IControlIdentity).IsAssignableFrom(type))
                    return ToNewtonsoftToken(value);

                var discriminator = value.TryGetProperty(IdentityKindProperty, out var identityKind)
                    && identityKind.ValueKind == JsonValueKind.String ? identityKind.GetString() : null;
                var candidates = identityTypes.Where(type.IsAssignableFrom).ToArray();
                var selectedType = discriminator == null && candidates.Length == 1 ? candidates[0]
                    : candidates.SingleOrDefault(candidate => ApplicationTypeRegistry.GetTypeKey(candidate) == discriminator);
                if (selectedType == null)
                    return ToNewtonsoftToken(value);
                type = selectedType;
            }

            var nestedValues = ParseObject(value, type, identityTypes);
            ValidateRegularExpressionAttributes(type, nestedValues);
            return nestedValues;
        }

        return ToNewtonsoftToken(value);
    }

    // Keep decimal tokens exact when possible, while accepting the larger finite range of JSON doubles.
    // Building tokens from JsonElement also avoids Newtonsoft's date parsing of ordinary JSON strings.
    private static JToken ToNewtonsoftToken(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => new JObject(element.EnumerateObject()
            .Select(property => new JProperty(property.Name, ToNewtonsoftToken(property.Value)))),
        JsonValueKind.Array => new JArray(element.EnumerateArray().Select(ToNewtonsoftToken)),
        JsonValueKind.String => new JValue(element.GetString()),
        JsonValueKind.Number => ParseNumber(element),
        JsonValueKind.True => new JValue(true),
        JsonValueKind.False => new JValue(false),
        JsonValueKind.Null => JValue.CreateNull(),
        _ => throw new JsonSerializationException($"Unsupported JSON token kind '{element.ValueKind}'.")
    };

    private static JValue ParseNumber(JsonElement element)
    {
        var rawNumber = element.GetRawText();
        if (TryParseExactInteger(rawNumber, out var integer))
        {
            if (integer >= long.MinValue && integer <= long.MaxValue) return new JValue((long)integer);
            if (integer >= ulong.MinValue && integer <= ulong.MaxValue) return new JValue((ulong)integer);
            return new JValue(integer);
        }

        if (decimal.TryParse(rawNumber, NumberStyles.Float, CultureInfo.InvariantCulture, out var preciseDecimal)
            && IsExactDecimal(rawNumber, preciseDecimal))
            return new JValue(preciseDecimal);
        if (double.TryParse(rawNumber, NumberStyles.Float, CultureInfo.InvariantCulture, out var finiteDouble)
            && double.IsFinite(finiteDouble))
            return new JValue(finiteDouble);

        throw new JsonSerializationException($"JSON number '{rawNumber}' is outside the supported finite numeric range.");
    }

    private static JValue ParseNumber(JsonElement element, Type targetType)
    {
        var rawNumber = element.GetRawText();
        if (targetType == typeof(double))
        {
            var number = element.GetDouble();
            if (!double.IsFinite(number)) throw new JsonSerializationException($"JSON number '{rawNumber}' is not a finite double.");
            return new JValue(number);
        }
        if (targetType == typeof(float))
        {
            var number = element.GetSingle();
            if (!float.IsFinite(number)) throw new JsonSerializationException($"JSON number '{rawNumber}' is not a finite single-precision number.");
            return new JValue(number);
        }
        if (targetType == typeof(decimal))
        {
            if (!decimal.TryParse(rawNumber, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                throw new JsonSerializationException($"JSON number '{rawNumber}' is outside the decimal range.");
            return new JValue(number);
        }

        if (!TryParseExactInteger(rawNumber, out var integer))
            throw new JsonSerializationException($"JSON number '{rawNumber}' is not an integer value for '{targetType.FullName}'.");
        try
        {
            if (targetType == typeof(BigInteger)) return new JValue(integer);
            if (targetType == typeof(byte)) return new JValue((byte)integer);
            if (targetType == typeof(sbyte)) return new JValue((sbyte)integer);
            if (targetType == typeof(short)) return new JValue((short)integer);
            if (targetType == typeof(ushort)) return new JValue((ushort)integer);
            if (targetType == typeof(int)) return new JValue((int)integer);
            if (targetType == typeof(uint)) return new JValue((uint)integer);
            if (targetType == typeof(long)) return new JValue((long)integer);
            if (targetType == typeof(ulong)) return new JValue((ulong)integer);
        }
        catch (OverflowException exception)
        {
            throw new JsonSerializationException($"JSON number '{rawNumber}' is outside the range of '{targetType.FullName}'.", exception);
        }
        throw new JsonSerializationException($"Unsupported numeric type '{targetType.FullName}'.");
    }

    private static bool TryParseExactInteger(string rawNumber, out BigInteger integer)
    {
        if (!TryParseBase10(rawNumber, out var significand, out var scale))
        {
            integer = default;
            return false;
        }
        if (scale > 0)
        {
            var divisor = BigInteger.Pow(10, scale);
            var quotient = BigInteger.DivRem(significand, divisor, out var remainder);
            if (!remainder.IsZero)
            {
                integer = default;
                return false;
            }
            integer = quotient;
            return true;
        }
        integer = significand * BigInteger.Pow(10, -scale);
        return true;
    }

    private static bool IsExactDecimal(string rawNumber, decimal value)
    {
        if (!TryParseBase10(rawNumber, out var inputSignificand, out var inputScale)) return false;
        var bits = decimal.GetBits(value);
        var decimalSignificand = (BigInteger)(uint)bits[0]
            | (BigInteger)(uint)bits[1] << 32
            | (BigInteger)(uint)bits[2] << 64;
        var decimalScale = (bits[3] >> 16) & 0x7f;
        if ((bits[3] & int.MinValue) != 0) decimalSignificand = -decimalSignificand;

        if (inputScale > decimalScale)
            decimalSignificand *= BigInteger.Pow(10, inputScale - decimalScale);
        else if (decimalScale > inputScale)
            inputSignificand *= BigInteger.Pow(10, decimalScale - inputScale);
        return inputSignificand == decimalSignificand;
    }

    private static bool TryParseBase10(string rawNumber, out BigInteger significand, out int scale)
    {
        significand = default;
        scale = 0;
        var exponentIndex = rawNumber.IndexOfAny(['e', 'E']);
        var mantissa = exponentIndex < 0 ? rawNumber : rawNumber[..exponentIndex];
        var exponent = 0;
        if (exponentIndex >= 0 && !int.TryParse(rawNumber[(exponentIndex + 1)..], NumberStyles.Integer,
            CultureInfo.InvariantCulture, out exponent)) return false;

        var negative = mantissa.StartsWith('-');
        if (negative || mantissa.StartsWith('+')) mantissa = mantissa[1..];
        var decimalPoint = mantissa.IndexOf('.');
        var fractionDigits = decimalPoint < 0 ? 0 : mantissa.Length - decimalPoint - 1;
        var digits = decimalPoint < 0 ? mantissa : mantissa.Remove(decimalPoint, 1);
        if (!BigInteger.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out significand)) return false;
        if (negative) significand = -significand;
        scale = fractionDigits - exponent;
        if (scale > 10000) return false;
        if (scale < 0)
        {
            if (-scale > 10000) return false;
            significand *= BigInteger.Pow(10, -scale);
            scale = 0;
        }
        return true;
    }

    private static JsonElement ToJsonElement(JToken token)
    {
        using var document = JsonDocument.Parse(token.ToString(Formatting.None));
        return document.RootElement.Clone();
    }

    private JsonConverter? GetPropertyConverter(JsonProperty property) => property.Converter ??
        (property.PropertyType == null ? null : GetTypeConverter(property.PropertyType));

    private static Type[] GetRegisteredIdentityTypes(Type applicationType) => applicationType
        .GetCustomAttributes<ControlIdentityTypeAttribute>(inherit: false)
        .Select(attribute => attribute.IdentityType).Distinct().ToArray();

    private static JsonConverter? GetPropertyItemConverter(JsonProperty property) => property.ItemConverter;

    private JsonConverter? GetTypeConverter(Type type)
    {
        var contract = contractResolver.ResolveContract(type);
        if (contract.Converter != null) return contract.Converter;
        return jsonSettings.Converters.FirstOrDefault(converter => converter.CanConvert(type));
    }

    private object? ConvertToken(JToken token, Type declaredType, IReadOnlyList<Type> identityTypes,
        JsonConverter? converter = null, JsonConverter? itemConverter = null)
    {
        var nullableType = Nullable.GetUnderlyingType(declaredType);
        var type = nullableType ?? declaredType;
        if (token.Type == JTokenType.Null)
        {
            if (declaredType.IsValueType && nullableType == null) throw new JsonSerializationException($"Null is not valid for '{declaredType.FullName}'.");
            return null;
        }
        converter ??= GetTypeConverter(type);
        if (converter != null)
        {
            using var reader = token.CreateReader();
            reader.Read();
            return converter.ReadJson(reader, declaredType, null, JsonSerializer.Create(jsonSettings));
        }
        if (TryGetDictionaryTypes(type, out var keyType, out var valueType) && token is JObject objectToken)
        {
            var dictionaryType = type.IsInterface || type.IsAbstract ? typeof(Dictionary<,>).MakeGenericType(keyType, valueType) : type;
            var result = (IDictionary)CreateInstance(dictionaryType);
            foreach (var item in objectToken.Properties())
            {
                var key = ConvertToken(new JValue(item.Name), keyType, identityTypes);
                result[key!] = ConvertToken(item.Value, valueType, identityTypes, itemConverter);
            }
            return result;
        }
        if (TryGetCollectionElementType(type, out var elementType) && token is JArray arrayToken)
        {
            var convertedItems = arrayToken.Select(item => ConvertToken(item, elementType, identityTypes, itemConverter)).ToArray();
            if (type.IsArray)
            {
                var array = Array.CreateInstance(elementType, convertedItems.Length);
                for (var index = 0; index < convertedItems.Length; index++) array.SetValue(convertedItems[index], index);
                return array;
            }
            var concreteType = GetCollectionImplementation(type, elementType);
            var collection = CreateInstance(concreteType);
            var addMethod = concreteType.GetMethod("Add", new[] { elementType })
                ?? throw new JsonSerializationException($"Collection type '{type.FullName}' does not expose Add({elementType.Name}).");
            foreach (var item in convertedItems) addMethod.Invoke(collection, new[] { item });
            return collection;
        }
        if (token is JObject nestedObject)
        {
            if (type == typeof(object)) return nestedObject.DeepClone();
            if (type.IsInterface || type.IsAbstract)
            {
                if (!typeof(IControlIdentity).IsAssignableFrom(type))
                    throw new JsonSerializationException($"Cannot construct abstract value type '{type.FullName}'.");
                var discriminator = (nestedObject[IdentityKindProperty] as JValue)?.Value as string;
                var candidates = identityTypes.Where(type.IsAssignableFrom).ToArray();
                var selectedType = discriminator == null && candidates.Length == 1 ? candidates[0]
                    : candidates.SingleOrDefault(candidate => ApplicationTypeRegistry.GetTypeKey(candidate) == discriminator);
                if (selectedType == null)
                    throw new JsonSerializationException(discriminator == null
                        ? $"Identity property '{IdentityKindProperty}' is required for '{type.FullName}'."
                        : $"Unknown or unregistered identity kind '{discriminator}' for '{type.FullName}'.");
                type = selectedType;
            }
            var nestedInstance = CreateInstance(type);
            var nestedValues = typeof(IControlIdentity).IsAssignableFrom(type) ? StripIdentityKind(nestedObject) : nestedObject;
            ApplyValues(type, nestedInstance, nestedValues, applicationRoot: false, identityTypes);
            return nestedInstance;
        }
        return token.ToObject(type, JsonSerializer.Create(jsonSettings));
    }

    private JsonObjectContract GetObjectContract(Type type) => contractResolver.ResolveContract(type) as JsonObjectContract
        ?? throw new JsonSerializationException($"Type '{type.FullName}' does not have an object JSON contract.");

    private static bool IsWritablePersistedProperty(JsonProperty property)
    {
        // Next is hidden in the property grid but remains part of a caller-supplied identity chain.
        var attributes = property.AttributeProvider?.GetAttributes(inherit: true);
        var dataMember = property.AttributeProvider?.GetAttributes(typeof(DataMemberAttribute), inherit: true).Any() == true;
        var ignoreDataMember = property.AttributeProvider?.GetAttributes(typeof(IgnoreDataMemberAttribute), inherit: true).Any() == true;
        var browsable = attributes?.OfType<BrowsableAttribute>().FirstOrDefault();
        var readOnly = attributes?.OfType<ReadOnlyAttribute>().FirstOrDefault();
        return dataMember && !ignoreDataMember && !property.Ignored && property.Readable && property.Writable
            && (browsable == null || browsable.Browsable
                || property.UnderlyingName == nameof(IControlIdentity.Next) && typeof(IControlIdentity).IsAssignableFrom(property.PropertyType!))
            && (readOnly == null || !readOnly.IsReadOnly)
            && !ManagedFields.Contains(property.UnderlyingName ?? property.PropertyName ?? string.Empty);
    }

    private static bool TryGetDictionaryTypes(Type type, out Type keyType, out Type valueType)
    {
        var dictionary = FindGenericInterface(type, typeof(IDictionary<,>)) ?? FindGenericInterface(type, typeof(IReadOnlyDictionary<,>));
        if (dictionary != null)
        {
            keyType = dictionary.GetGenericArguments()[0];
            valueType = dictionary.GetGenericArguments()[1];
            return true;
        }
        keyType = typeof(string);
        valueType = typeof(object);
        return typeof(IDictionary).IsAssignableFrom(type);
    }

    private static bool TryGetCollectionElementType(Type type, out Type elementType)
    {
        if (type == typeof(string)) { elementType = typeof(object); return false; }
        if (type.IsArray) { elementType = type.GetElementType()!; return true; }
        var enumerable = FindGenericInterface(type, typeof(IEnumerable<>));
        if (enumerable != null) { elementType = enumerable.GetGenericArguments()[0]; return true; }
        if (typeof(IEnumerable).IsAssignableFrom(type)) { elementType = typeof(object); return true; }
        elementType = typeof(object);
        return false;
    }

    private static Type GetCollectionImplementation(Type type, Type elementType)
    {
        if (!type.IsInterface && !type.IsAbstract) return type;
        var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : null;
        var implementation = definition == typeof(ISet<>) || definition == typeof(IReadOnlySet<>)
            ? typeof(HashSet<>) : typeof(List<>);
        return implementation.MakeGenericType(elementType);
    }

    private static Type? FindGenericInterface(Type type, Type genericDefinition) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == genericDefinition ? type
        : type.GetInterfaces().FirstOrDefault(candidate => candidate.IsGenericType && candidate.GetGenericTypeDefinition() == genericDefinition);

    private static bool IsInteger(Type type) => type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort)
        || type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong) || type == typeof(System.Numerics.BigInteger);

    private static bool IsNumber(Type type) => type == typeof(float) || type == typeof(double) || type == typeof(decimal);

    private JObject BuildEnumSchema(Type type, JsonConverter? converter)
    {
        // Use the converter's names so enum choices and serialized defaults agree.
        var names = Enum.GetNames(type);
        var wireValues = names.Select(name => GetEnumWireValue(Enum.Parse(type, name), type, converter))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (!type.IsDefined(typeof(FlagsAttribute), inherit: false))
            return new JObject { ["type"] = "string", ["enum"] = new JArray(wireValues) };

        var atomicValues = names.Select(name => Enum.Parse(type, name))
            .Where(value => IsSingleBit(GetEnumBits(type, value)))
            .Select(value => GetEnumWireValue(value, type, converter))
            .Distinct(StringComparer.Ordinal).ToArray();
        var alternatives = wireValues.Select(Regex.Escape).ToList();
        if (atomicValues.Length > 0)
        {
            var atom = "(?:" + string.Join("|", atomicValues.Select(Regex.Escape)) + ")";
            alternatives.Add(atom + "(?:, " + atom + ")*");
        }
        return new JObject
        {
            ["type"] = "string",
            ["anyOf"] = new JArray(
                new JObject { ["enum"] = new JArray(wireValues) },
                new JObject { ["type"] = "string", ["pattern"] = "^(?:" + string.Join("|", alternatives) + ")$" })
        };
    }

    private string GetEnumWireValue(object value, Type enumType, JsonConverter? converter)
    {
        var writer = new JTokenWriter();
        var serializer = JsonSerializer.Create(jsonSettings);
        (converter ?? GetTypeConverter(enumType))?.WriteJson(writer, value, serializer);
        if (writer.Token == null)
            return JToken.FromObject(value, serializer).Value<string>()
                ?? throw new JsonSerializationException($"Enum converter produced a non-string JSON value for '{enumType.FullName}'.");
        if (writer.Token.Type != JTokenType.String)
            throw new JsonSerializationException($"Enum converter produced a non-string JSON value for '{enumType.FullName}'.");
        return writer.Token.Value<string>()!;
    }

    private static bool IsSingleBit(ulong value) => value != 0 && (value & (value - 1)) == 0;

    private static ulong GetEnumBits(Type enumType, object value)
    {
        var underlying = Enum.GetUnderlyingType(enumType);
        return Type.GetTypeCode(underlying) switch
        {
            TypeCode.SByte => unchecked((ulong)Convert.ToSByte(value, CultureInfo.InvariantCulture)),
            TypeCode.Int16 => unchecked((ulong)Convert.ToInt16(value, CultureInfo.InvariantCulture)),
            TypeCode.Int32 => unchecked((ulong)Convert.ToInt32(value, CultureInfo.InvariantCulture)),
            TypeCode.Int64 => unchecked((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture)),
            _ => Convert.ToUInt64(value, CultureInfo.InvariantCulture)
        };
    }

    private static bool IsScalar(Type type) => type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal)
        || type == typeof(Uri) || type == typeof(Guid) || type == typeof(DateTime) || type == typeof(DateTimeOffset)
        || type == typeof(TimeSpan) || type == typeof(System.Numerics.BigInteger);

    // Hash type keys to give schema references stable names without JSON Pointer escaping.
    private static string DefinitionKey(Type type) => "type_" + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(ApplicationTypeRegistry.GetTypeKey(type))));

    private static object CreateInstance(Type type) => Activator.CreateInstance(type)
        ?? throw new InvalidOperationException($"Type '{type.FullName}' could not be constructed.");

    private static Exception Unwrap(Exception exception) => exception is TargetInvocationException { InnerException: not null } invocation
        ? invocation.InnerException! : exception;

    private static NullabilityInfo? GetNullabilityInfo(PropertyInfo? property) =>
        property == null ? null : new NullabilityInfoContext().Create(property);

    private sealed class SchemaContext(IReadOnlyList<Type> identityTypes, bool includeDefaults)
    {
        public IReadOnlyList<Type> IdentityTypes { get; } = identityTypes;
        public bool IncludeDefaults { get; } = includeDefaults;
        public JObject Definitions { get; } = new();
    }
}
