using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Remembar.Ipc;

/// <summary>
/// Source-generated serialisation for the control pipe and the CLI's <c>--json</c> output: <c>remembar.com</c> is
/// compiled ahead of time, and only the <see cref="JsonTypeInfo"/> overloads are free of the reflection AOT can't follow.
/// Compact, one object per line.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ControlRequest))]
[JsonSerializable(typeof(ControlResponse))]
[JsonSerializable(typeof(TaskSnapshot))]
[JsonSerializable(typeof(TrayLine))]
internal sealed partial class IpcJsonContext : JsonSerializerContext;

/// <summary>The type infos both ends use.</summary>
public static class IpcJson
{
    public static JsonTypeInfo<ControlRequest> Request => IpcJsonContext.Default.ControlRequest;
    public static JsonTypeInfo<ControlResponse> Response => IpcJsonContext.Default.ControlResponse;
    public static JsonTypeInfo<TaskSnapshot> Snapshot => IpcJsonContext.Default.TaskSnapshot;
    public static JsonTypeInfo<TrayLine> Tray => IpcJsonContext.Default.TrayLine;
}

/// <summary>
/// The <c>watch</c> line that says the tray has gone (or isn't running yet). <c>watch</c> keeps going and sends a fresh
/// snapshot when it's back, so a long-lived consumer (perch) survives the tray restarting for an update.
/// </summary>
public sealed class TrayLine
{
    [JsonPropertyOrder(-1)] public string Type { get; set; } = "tray";
    public bool Running { get; set; }
}
