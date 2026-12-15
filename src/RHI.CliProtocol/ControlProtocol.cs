// ControlProtocol.cs -- the request / reply format of RHI's control socket, shared by RHI and rhi-cli (#329).
// The same JSON as upstream RHI's control pipe (RenoDXCommander/Services/ControlPipe.cs at 2.9.6.10), so upstream's
// docs and agent skill carry over: one request line in, one reply line out.

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;

namespace RHI.CliProtocol;

/// <summary>Constants and JSON settings for RHI's control socket.</summary>
public static class ControlPipe
{
    /// <summary>Requests carry this number; RHI refuses any other with <see cref="ControlErrorCodes.VersionMismatch"/>.</summary>
    public const int ProtocolVersion = 1;

    /// <summary>Longest request line RHI reads (upstream's limit); a longer one is refused unread.</summary>
    public const int MaxRequestBytes = 64 * 1024;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Game names keep their apostrophes and ™ instead of ' / ™ (the output is never put in HTML)
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// <summary>
/// One request: a command, and for per-game commands the game (as RHI shows its name), an optional store to tell two
/// copies apart, the component (<c>reshade</c>, <c>renodx</c>), an optional primary value (display mode name, launch
/// arguments), and optional key-value flags.
/// </summary>
public record ControlRequest(
    int V,
    string Command,
    string? Game = null,
    string? Store = null,
    string? Component = null,
    string? Value = null,
    Dictionary<string, string>? Options = null);

public record ControlError(string Code, string Message, string? Hint = null, string? Reason = null);

/// <summary>One reply: <see cref="Result"/> when <see cref="Ok"/>, else <see cref="Error"/>.</summary>
public record ControlReply(int V, bool Ok, JsonNode? Result = null, ControlError? Error = null)
{
    public static ControlReply Success(JsonNode? result) => new(ControlPipe.ProtocolVersion, true, result);

    public static ControlReply Fail(string code, string message, string? hint = null, string? reason = null)
        => new(ControlPipe.ProtocolVersion, false, Error: new ControlError(code, message, hint, reason));
}

/// <summary>Error codes in <see cref="ControlError.Code"/>: upstream's, plus <see cref="NotAvailable"/>.</summary>
public static class ControlErrorCodes
{
    /// <summary>Bad command, missing game, unknown component.</summary>
    public const string Usage = "usage";
    /// <summary>No game by that name (the hint lists close names).</summary>
    public const string NotFound = "not_found";
    /// <summary>The name matches copies in several stores; pass the store.</summary>
    public const string Ambiguous = "ambiguous";
    /// <summary>RHI is still building its game list; retry shortly.</summary>
    public const string Loading = "loading";
    /// <summary>Another change is running for this game or from another request; nothing was done.</summary>
    public const string Busy = "busy";
    /// <summary>RHI won't do it for this game (no mod, native Linux game, folder missing...).</summary>
    public const string Refused = "refused";
    /// <summary>RHI would show a confirmation first; pass --force / force: true to proceed.</summary>
    public const string NeedsConfirmation = "needs_confirmation";
    /// <summary>The action ran and didn't end installed / removed; the message is RHI's.</summary>
    public const string Failed = "failed";
    public const string VersionMismatch = "version_mismatch";
    public const string Internal = "internal";
    /// <summary>
    /// RHI Linux only (#329): the command is upstream's, but this RHI can't do it: a Windows-only feature ("not available
    /// on Linux") or one RHI Linux hasn't ported yet ("not available yet"). Nothing was done. Exit code 1, like the other
    /// errors that aren't usage / not_running / timeout / busy.
    /// </summary>
    public const string NotAvailable = "not_available";
}

/// <summary>Turns a request line into a <see cref="ControlRequest"/>; null when it isn't one.</summary>
public static class ControlRequestParser
{
    public static ControlRequest? Parse(string line)
    {
        try
        {
            var request = JsonSerializer.Deserialize<ControlRequest>(line, ControlPipe.Json);
            return string.IsNullOrWhiteSpace(request?.Command) ? null : request;
        }
        catch (JsonException) { return null; }
        catch (NotSupportedException) { return null; }
    }
}
