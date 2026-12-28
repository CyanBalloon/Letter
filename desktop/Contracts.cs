using System.Text.Json;
using System.Text.Json.Serialization;

namespace Letter;

internal static class Wire
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

internal sealed class LetterException(string message, string code = "mail") : Exception(message)
{
    public string Code { get; } = code;
}

internal record Account(string Id, string Address, string Name);
internal record Folder(string Id, string Name, string Role, int Unread, int Depth);
internal record Contact(string Name, string Address);
internal record Item(string Id, string Folder, string Subject, Contact From, Contact[] To, string Date,
    string Preview, bool Read, bool Flagged, bool HasFiles, bool IsDraft);
internal record Attachment(string Id, string Name, long Size, string ContentType, bool CanSave);
internal record LetterBody(Item Item, string Text, Contact[] Cc, Contact[] ReplyTo, Attachment[] Files,
    string WebLink, string? Html, Dictionary<string,string> InlineImages, bool MissingFiles);
internal record Page(Item[] Items, string? Next);
internal record PinPage(Item[] Saved, Item[]? Outlook, string[] Missing, bool Partial);
internal record Upload(string Name, string Type, string Data);
internal record Outgoing(string Mode, string? Original, string Subject, string Text,
    string[] To, string[] Cc, string[] Bcc, Upload[] Files)
{
    // Set only by a native formatter. Do not accept raw HTML from an RPC caller.
    [JsonIgnore] internal string? FormattedBody { get; init; }
}
internal record Moved(string Id, string Folder);
internal record RpcRequest(int Id, string Method, JsonElement Args);

internal sealed class GraphError(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}
