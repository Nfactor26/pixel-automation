# Understanding ApplicationSchemaService

ApplicationSchemaService answers two questions for a caller working with installed plugins.

- Which application settings and control identity fields can the caller supply?
- How can those JSON values become native application and control identity objects?

For example, a caller can discover that a Playwright application accepts TargetUri, obtain the expected JSON shape, and create a WebApplication from those values. The Designer's repository operations then assign ownership, update screen membership and save the result.

## How the pieces fit

`ApplicationTypeRegistry`, `ApplicationSchemaService`, the repository query service and the creation service are reusable services in the cross-platform `Pixel.Automation.Applications` project. That project depends on Core and Persistence.Services.Client; it has no Designer, WPF or Windows Forms dependency. Shared API payloads use `System.Text.Json.JsonElement`. Newtonsoft.Json is an implementation detail of the schema service and preserves the existing plugin converter contract.

```text
ITypeProvider
    → ApplicationTypeRegistry
        → installed application type and display metadata
            → ApplicationSchemaService
                → JSON Schema describing editable input
                → validated JSON converted into a native object
                    → Designer repository operations save the object
```

The registry discovers types using metadata. Requesting a schema normally also uses metadata. Setting includeDefaults to true creates an instance and reads its initial values, so that request can execute plugin constructors and property getters.

The service builds Draft 7 JSON Schema from the Newtonsoft contract and its own editable-field rules. NJsonSchema validates input against that generated schema. Newtonsoft converters handle scalar representations such as enums and durations. Dictionaries, collections, nested objects and identity chains are converted recursively by the service.

## Discover settings and create an application

These examples assume the registry was created from the Designer's ITypeProvider. The Playwright plugin must be installed. Application code can obtain the key from registry.Applications, using the type and display metadata to choose the intended entry.

```csharp
var service = new ApplicationSchemaService(registry);
var applicationType = registry.Applications.Single(application =>
    application.TypeKey ==
        "Pixel.Automation.Web.Playwright.Components:Pixel.Automation.Web.Playwright.Components.WebApplication");

var schema = service.GetApplicationSettingsSchema(applicationType.TypeKey);
Console.WriteLine(schema.ToString());

using var values = JsonDocument.Parse("""
{
  "TargetUri": "https://example.com"
}
""");

var application = (IApplication)service.CreateApplication(
    applicationType.TypeKey, applicationName: "Storefront", values.RootElement);
```

The explicit key above illustrates a caller selecting a discovered type. The service resolves that key through the registry. Its implementation discovers properties generically.

TargetUri becomes a native Uri. PreferredBrowser keeps its constructor default because the input omitted it. ApplicationName is a first-class property in the input object.

CreateApplication validates the JSON before constructing the application. An unknown field, a managed ApplicationId or a string supplied for a numeric field fails validation. Conversion errors are wrapped in ApplicationValueConversionException with the requested type and underlying exception.

## Read the schema

The generated object contains properties and additionalProperties set to false. A property can contain an enum, a format, alternatives under anyOf, or a reference into definitions.

Representative shapes are shown below. The complete schema also contains definitions and other fields.

```json
{
  "properties": {
    "TargetUri": {
      "anyOf": [
        { "type": "string", "format": "uri" },
        { "type": "null" }
      ]
    }
  },
  "additionalProperties": false
}
```

TargetUri admits null here because the existing plugin has unknown reference nullability. Explicit nullable annotations and JSON null constraints can change that shape.

| Native value | JSON shape |
| --- | --- |
| bool | boolean |
| int and other integral types | integer |
| decimal, float and double | number |
| Uri | string with uri format |
| enum | string choices produced by the selected converter |
| Dictionary<string, int> | object with integer-valued additionalProperties |
| List<T> | array with an items schema |
| Nested settings object | reference to its schema in definitions |
| Nullable value | anyOf containing its value schema and null |

The editable-field policy includes readable, writable DataMember properties, including inherited members. It excludes ignored properties, read-only metadata, hidden fields and managed IDs or runtime state. Next is explicitly included for control identity chains even though it is hidden in the property grid.

Reference types with unknown nullable annotations admit null. Explicit JSON Required constraints take precedence over reference annotations. Non-nullable value types reject null.

`RegularExpressionAttribute` remains authoritative for supplied values when the server creates an application, applies a settings patch, or creates a control identity. Control identity validation uses the concrete type selected for each `Next` node. Omitted properties keep their constructor defaults or prior values. The plugin's .NET validation metadata governs null, empty and whitespace values. Converter schema constraints and property nullability are retained.

The service publishes a JSON Schema pattern only for a small portable subset where it preserves .NET behavior: ASCII literals and positive ASCII character classes, greedy quantifiers, and explicitly anchored, grouped alternatives. For example, `[0-9]+` is published as a full-string constraint, so `42` passes while `item42` and `42` followed by a newline fail. Lazy quantifiers remain server-only: DataAnnotations accepts `4` and rejects `42` for `[0-9]+?` because it checks the first lazy match, while full-string schema matching can expand the quantifier to accept `42`. Other patterns remain server-validated; their property schema includes a description that no portable pattern was published. This avoids claiming equivalent behavior where regex engines differ. For example, DataAnnotations rejects `ab` for `a|ab` because the first .NET match does not span the value, while a grouped ECMAScript pattern can backtrack to `ab`. .NET `\\d+` accepts the Arabic-Indic digit U+0661, while ECMAScript `\\d` is ASCII-only. Use explicit character ranges and anchored groups when a client-side pattern is needed.

## Inspect constructor defaults

```csharp
var schemaWithDefaults = service.GetApplicationSettingsSchema(
    applicationType.TypeKey, includeDefaults: true);
```

Defaults keep their JSON types. A boolean default remains a boolean, and an enum default uses its converter's name. The service validates each default against its property schema after building all definitions and removes defaults that fail validation.

Default inspection is opt-in because constructors and getters can fail. Such failures are wrapped in ApplicationSchemaException. Omitted input properties still use the native constructor defaults when an object is created.

## Create a Playwright control identity

An application declares supported identities through ControlIdentityTypeAttribute. GetControlIdentitySchemas returns a schema for each registered identity.

```csharp
var identitySchemas = service.GetControlIdentitySchemas(applicationType.TypeKey);
var identitySchema = identitySchemas.Single();

using var identityValues = JsonDocument.Parse("""
{
  "Name": "Submit",
  "Identifier": "[data-testid='submit']"
}
""");
var identity = service.CreateControlIdentity(
    applicationType.TypeKey,
    identityValues.RootElement);
```

Playwright registers one identity type, so identityType can be omitted. The caller receives an IControlIdentity with native plugin properties. Repository code supplies application ownership and stores it under a screen.

## Select types in an identity chain

An application can register multiple identity types. Each node then supplies identityType using the stable key of the registered identity. For an Android application with native and web identities, a chain can have this shape.

```json
{
  "identityType": "Pixel.Automation.Appium.Components:Pixel.Automation.Appium.Components.Android.AndroidNativeControlIdentity",
  "Identifier": "container",
  "Next": {
    "identityType": "Pixel.Automation.Appium.Components:Pixel.Automation.Appium.Components.AppiumWebControlIdentity",
    "Identifier": "#submit"
  }
}
```

Choose keys from the returned identity schemas using ApplicationTypeRegistry.GetTypeKey(schema.IdentityType). The service resolves every node against the owning application's registrations. Unknown keys and identities belonging only to another application are rejected. The example illustrates conversion and ownership rules. Runtime lookup depends on the supplied locator properties.

definitions holds reusable schemas. A recursive Next property refers to those definitions, which lets a finite schema describe chains of arbitrary length.

## Converters and durations

StringEnumConverter determines enum choices and defaults, including naming strategies and EnumMember overrides. Flags schemas also describe comma-separated combinations of named atomic flags.

TimeSpan uses Iso8601TimeSpanConverter.

```json
{
  "positiveDuration": "PT5S",
  "zeroDuration": "PT0S",
  "negativeDuration": "-PT5S"
}
```

These are representation examples for a TimeSpan property. A plugin's actual property name comes from its schema.

A custom converter implements IApplicationJsonSchemaProvider to declare its JSON representation. Its CreateJsonSchema method describes the values its ReadJson accepts and its WriteJson emits. A converter with an unknown representation causes schema generation to fail explicitly.

## Where to read next

- GetApplicationSettingsSchema and GetControlIdentitySchemas select types and start schema generation.
- BuildObjectSchema selects editable fields. BuildTypeSchema describes their value shapes.
- GenerateSchema assembles definitions and removes invalid defaults.
- CreateApplication and CreateControlIdentity validate input before creating native objects.
- ApplyValues and ConvertToken assign values recursively.
- `Pixel.Automation.Applications.Tests/Application/ApplicationSchemaServiceFixture` contains executable examples for dictionaries, recursion, custom converters, nullability, flags and mixed identity chains.
