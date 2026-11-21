using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using Pixel.Automation.Core.Interfaces;
using RuntimeSerializer = Pixel.Automation.RunTime.Serialization.JsonSerializer;

namespace Pixel.Automation.Authoring;

/// <summary>Native serializer used by authoring to read actors from the selected Designer installation.</summary>
internal sealed class InstallationAwareNativeSerializer : ISerializer
{
    private readonly RuntimeSerializer writer = new();
    private readonly JsonSerializerSettings settings = new()
    {
        TypeNameHandling = TypeNameHandling.Auto,
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
        SerializationBinder = new InstallationBinder()
    };

    public T Deserialize<T>(string path, List<Type>? knownTypes = null) where T : new()
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"File {path} doesn't exist");
        return DeserializeContent<T>(File.ReadAllText(path), knownTypes);
    }

    public T DeserializeContent<T>(string content, List<Type>? knownTypes = null) where T : new() =>
        JsonConvert.DeserializeObject<T>(content, settings)!;

    public void Serialize<T>(string path, T model, List<Type>? knownTypes = null) => writer.Serialize(path, model, knownTypes);

    public string Serialize<T>(T model, List<Type>? knownTypes = null) => writer.Serialize(model, knownTypes);

    private sealed class InstallationBinder : ISerializationBinder
    {
        private readonly DefaultSerializationBinder fallback = new();

        public Type BindToType(string? assemblyName, string typeName)
        {
            var qualifiedName = string.IsNullOrWhiteSpace(assemblyName) ? typeName : typeName + ", " + assemblyName;
            return Type.GetType(qualifiedName,
                assembly => ComponentCatalog.ResolveNativeAssembly(assembly),
                (assembly, requestedType, ignoreCase) => assembly?.GetType(requestedType, false, ignoreCase) ??
                    Type.GetType(requestedType, false, ignoreCase),
                throwOnError: true, ignoreCase: false)!;
        }

        public void BindToName(Type serializedType, out string? assemblyName, out string? typeName) =>
            fallback.BindToName(serializedType, out assemblyName, out typeName);
    }
}
