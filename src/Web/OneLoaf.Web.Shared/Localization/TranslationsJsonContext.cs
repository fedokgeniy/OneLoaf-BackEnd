using System.Text.Json;
using System.Text.Json.Serialization;

namespace OneLoaf.Web.Shared.Localization;

/// <summary>Source-generated reader of the language files (trimming-safe).</summary>
[JsonSourceGenerationOptions(ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class TranslationsJsonContext : JsonSerializerContext;
