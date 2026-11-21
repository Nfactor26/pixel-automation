using System.Text;
using System.Text.Json;
using Pixel.Automation.Core.Models;
using NativeSerializer = Pixel.Automation.Authoring.InstallationAwareNativeSerializer;

namespace Pixel.Automation.Authoring;

/// <summary>Appends native reference entries without round-tripping unrelated manifest content.</summary>
internal sealed class NativeReferenceManifest
{
    private readonly string path;
    private readonly NativeSerializer serializer;
    private readonly int fixtures;
    private readonly int controls;
    private readonly int[] sourceCounts;

    internal NativeReferenceManifest(string path, NativeSerializer serializer)
    {
        this.path = path;
        this.serializer = serializer;
        References = serializer.Deserialize<ProjectReferences>(path);
        fixtures = References.Fixtures.Count;
        controls = References.ControlReferences.Count;
        sourceCounts = References.TestDataSources.Select(group => group.Collection.Count).ToArray();
    }

    internal ProjectReferences References { get; }

    internal void SaveAppends()
    {
        var additions = new List<(string Collection, int? Group, string[] Items)>();
        Add(nameof(ProjectReferences.Fixtures), null, References.Fixtures.Skip(fixtures));
        Add(nameof(ProjectReferences.ControlReferences), null, References.ControlReferences.Skip(controls));
        for (var index = 0; index < sourceCounts.Length; index++)
            Add(nameof(ProjectReferences.TestDataSources), index,
                References.TestDataSources[index].Collection.Skip(sourceCounts[index]));
        Add(nameof(ProjectReferences.TestDataSources), null, References.TestDataSources.Skip(sourceCounts.Length));
        if (additions.Count == 0) return;

        var original = File.ReadAllBytes(path);
        using var reader = new StreamReader(new MemoryStream(original));
        var text = reader.ReadToEnd();
        var encoding = reader.CurrentEncoding;
        var utf8 = Encoding.UTF8.GetBytes(text);
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var inserts = new List<(int Offset, string Text)>();
        foreach (var (collection, group, items) in additions)
        {
            var (start, end, nonEmpty) = FindInsertion(utf8, collection, group);
            var array = Encoding.UTF8.GetCharCount(utf8.AsSpan(0, start));
            var offset = Encoding.UTF8.GetCharCount(utf8.AsSpan(0, end));
            var line = array == 0 ? 0 : text.LastIndexOf('\n', array - 1) + 1;
            var indent = new string(text[line..array].TakeWhile(c => c is ' ' or '\t').ToArray());
            var itemIndent = indent + "  ";
            var formatted = items.Select(item => item.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace("\n", newline + itemIndent, StringComparison.Ordinal));
            var tail = offset < text.Length && text[offset] == ']' ? newline + indent : "";
            inserts.Add((offset, (nonEmpty ? "," : "") + newline + itemIndent +
                string.Join("," + newline + itemIndent, formatted) + tail));
        }
        var updated = new StringBuilder(text);
        foreach (var (offset, value) in inserts.OrderByDescending(insert => insert.Offset))
            updated.Insert(offset, value);

        var preamble = encoding.GetPreamble();
        using var output = File.Create(path);
        if (original.AsSpan().StartsWith(preamble)) output.Write(preamble);
        output.Write(encoding.GetBytes(updated.ToString()));

        void Add<T>(string collection, int? group, IEnumerable<T> items)
        {
            var serialized = items.Select(item => serializer.Serialize(item)).ToArray();
            if (serialized.Length > 0) additions.Add((collection, group, serialized));
        }
    }

    private static (int Start, int End, bool NonEmpty) FindInsertion(byte[] utf8, string collection, int? group)
    {
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });
        reader.Read();
        MoveToProperty(ref reader, collection);
        MoveToArray(ref reader);
        if (group is int groupIndex)
        {
            for (var index = 0; index <= groupIndex; index++)
            {
                if (!reader.Read() || reader.TokenType == JsonTokenType.EndArray) throw InvalidManifest();
                if (index < groupIndex) reader.Skip();
            }
            MoveToProperty(ref reader, nameof(KeyCollectionPair<string>.Collection));
            MoveToArray(ref reader);
        }

        // Inserting after the last item retains the array's original closing whitespace and any trailing comma.
        var start = (int)reader.TokenStartIndex;
        var end = (int)reader.BytesConsumed;
        var nonEmpty = false;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            reader.Skip();
            end = (int)reader.BytesConsumed;
            nonEmpty = true;
        }
        return (start, end, nonEmpty);
    }

    private static void MoveToProperty(ref Utf8JsonReader reader, string name)
    {
        if (reader.TokenType != JsonTokenType.StartObject) throw InvalidManifest();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var match = string.Equals(reader.GetString(), name, StringComparison.OrdinalIgnoreCase);
            if (!reader.Read()) throw InvalidManifest();
            if (match) return;
            reader.Skip();
        }
        throw InvalidManifest();
    }

    private static void MoveToArray(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.StartObject) MoveToProperty(ref reader, "$values");
        if (reader.TokenType != JsonTokenType.StartArray) throw InvalidManifest();
    }

    private static AuthoringException InvalidManifest() =>
        new("REFERENCES_FORMAT", "The native reference collection could not be located in References.ref.");
}
