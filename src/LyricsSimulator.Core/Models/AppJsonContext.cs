using System.Text.Json.Serialization;

namespace LyricsSimulator.Core.Models;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(TrackMeta))]
public partial class AppJsonContext : JsonSerializerContext
{
}
