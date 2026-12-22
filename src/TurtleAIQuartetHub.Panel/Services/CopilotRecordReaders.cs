using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace TurtleAIQuartetHub.Panel.Services;

// フックなしの表示（CopilotActivityWatcher）が使う、会話の記録の読み取り。
// 読むのは増えた分だけ。取り出すのは種類・時刻・状態の番号だけで、指示や返答の本文は取り出さない。

/// <summary>
/// 1 行 1 件で追記されるファイルの、増えた分だけを読む。書きかけの行は次の回に回す。
/// 短くなった・行の境目がずれたときは「書き直された」とみなす（VS Code は記録が長くなると 1 行にまとめ直す）。
/// </summary>
internal sealed class JsonLinesTail(string path, long offset)
{
    internal const long MaxChunkBytes = 64L * 1024 * 1024;

    private static readonly IReadOnlyList<ReadOnlyMemory<byte>> NoLines = [];

    public string Path { get; } = path;

    // ここまで読んだ位置。必ず行の先頭にそろえる。
    public long Offset { get; private set; } = offset;

    /// <param name="length">調べた時点のファイルの長さ。変わっていなければファイルを開かない。</param>
    /// <param name="restartWhenRewritten">書き直されていたら先頭から読むか。false なら読まずに末尾へ進む。</param>
    /// <param name="rewritten">書き直されていた（または増えた分が大きすぎて読み飛ばした）か。</param>
    public IReadOnlyList<ReadOnlyMemory<byte>> Read(long length, bool restartWhenRewritten, out bool rewritten)
    {
        rewritten = false;
        if (length == Offset)
        {
            return NoLines;
        }

        using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
        length = stream.Length;
        var start = Offset;
        if (length < start || (start > 0 && !IsNewLineAt(stream, start - 1)))
        {
            start = 0;
            rewritten = true;
        }

        if ((rewritten && !restartWhenRewritten) || length - start > MaxChunkBytes)
        {
            // まとめ直しの途中（まだ改行で終わっていない）なら、書き終わるまで待つ。
            if (length == 0 || !IsNewLineAt(stream, length - 1))
            {
                rewritten = false;
                return NoLines;
            }

            rewritten = true;
            Offset = length;
            return NoLines;
        }

        var buffer = new byte[length - start];
        stream.Position = start;
        var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        var end = buffer.AsSpan(0, read).LastIndexOf((byte)'\n') + 1;
        Offset = start + end;

        var lines = new List<ReadOnlyMemory<byte>>();
        for (var position = 0; position < end;)
        {
            var lineLength = buffer.AsSpan(position, end - position).IndexOf((byte)'\n');
            if (lineLength > 0)
            {
                lines.Add(buffer.AsMemory(position, lineLength));
            }

            position += lineLength + 1;
        }

        return lines;
    }

    private static bool IsNewLineAt(FileStream stream, long position)
    {
        stream.Position = position;
        return stream.ReadByte() == '\n';
    }
}

/// <summary>
/// VS Code 本体が保存する会話（workspaceStorage/&lt;ハッシュ&gt;/chatSessions/&lt;会話 ID&gt;.jsonl）。
/// 1 行が 1 つの変更（kind 0: 全体、1: 値の置き換え、2: 配列への追加）で、約 60 秒ごとにまとめて書かれる。
/// </summary>
internal static class CopilotChatSessionLog
{
    // VS Code の ResponseModelState。
    internal const int Pending = 0;
    internal const int Complete = 1;
    internal const int Cancelled = 2;
    internal const int Failed = 3;
    internal const int NeedsInput = 4;

    private const int TailBlockBytes = 1024 * 1024;
    private static readonly byte[] ModelStateMarker = "\"modelState\":{"u8.ToArray();

    /// <summary>応答 1 件の状態。送信時刻は、応答が新しく加わった行からだけ分かる。</summary>
    internal readonly record struct RequestUpdate(DateTimeOffset? RequestedAt, int State, DateTimeOffset? CompletedAt);

    /// <returns>応答の並び（requests）に関わる行か。応答が進んでいることの裏付けに使う。</returns>
    internal static bool ParseLine(ReadOnlyMemory<byte> line, List<RequestUpdate> updates)
    {
        try
        {
            if (!TryReadHeader(line.Span, out var kind, out var path, out var value))
            {
                return false;
            }

            if (kind == 0)
            {
                // 全体の書き込み。いちばん新しい応答だけを見る。
                using var document = JsonDocument.Parse(line[value]);
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("requests", out var requests)
                    && requests.ValueKind == JsonValueKind.Array
                    && requests.GetArrayLength() is > 0 and var count)
                {
                    AddRequest(requests[count - 1], updates);
                    return true;
                }

                return false;
            }

            if (path.Count == 0 || path[0] != "requests")
            {
                return false;
            }

            var isState = kind == 1 && path.Count == 3 && path[2] == "modelState";
            var isRequest = kind == 1 && path.Count == 2;
            var isRequests = kind is 1 or 2 && path.Count == 1;
            if (value.Equals(default) || !(isState || isRequest || isRequests))
            {
                return true;
            }

            using var changed = JsonDocument.Parse(line[value]);
            var root = changed.RootElement;
            if (isState)
            {
                AddState(root, requestedAt: null, updates);
            }
            else if (isRequest)
            {
                AddRequest(root, updates);
            }
            else if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var request in root.EnumerateArray())
                {
                    AddRequest(request, updates);
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// まとめ直された記録から、いちばん新しい応答の状態だけを末尾側から探す（会話の記録は 100 MB を超えることがある）。
    /// 文字列の中の引用符は必ず \" と書かれるため、本文に同じ文字が出てきても取り違えない。
    /// </summary>
    internal static RequestUpdate? FindLastState(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
        const int overlap = 128;
        var buffer = new byte[TailBlockBytes + overlap];
        for (var blockEnd = stream.Length; blockEnd > 0;)
        {
            var blockStart = Math.Max(0, blockEnd - TailBlockBytes);
            var wanted = (int)Math.Min(buffer.Length, stream.Length - blockStart);
            stream.Position = blockStart;
            var block = buffer.AsSpan(0, stream.ReadAtLeast(buffer.AsSpan(0, wanted), wanted, throwOnEndOfStream: false));
            for (var searchEnd = block.Length; searchEnd > 0;)
            {
                var index = block[..searchEnd].LastIndexOf(ModelStateMarker);
                if (index < 0)
                {
                    break;
                }

                if (TryReadStateObject(block[(index + ModelStateMarker.Length - 1)..], out var update))
                {
                    return update;
                }

                searchEnd = index;
            }

            blockEnd = blockStart;
        }

        return null;
    }

    private static bool TryReadStateObject(ReadOnlySpan<byte> json, out RequestUpdate update)
    {
        update = default;
        try
        {
            var reader = new Utf8JsonReader(json, isFinalBlock: false, state: default);
            if (!JsonDocument.TryParseValue(ref reader, out var document))
            {
                return false;
            }

            using (document)
            {
                var updates = new List<RequestUpdate>(1);
                AddState(document.RootElement, requestedAt: null, updates);
                if (updates.Count == 0)
                {
                    return false;
                }

                update = updates[0];
                return true;
            }
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadHeader(ReadOnlySpan<byte> line, out int kind, out List<string> path, out Range value)
    {
        kind = -1;
        path = [];
        value = default;
        var reader = new Utf8JsonReader(line);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var isKind = reader.ValueTextEquals("kind"u8);
            var isPath = reader.ValueTextEquals("k"u8);
            var isValue = reader.ValueTextEquals("v"u8);
            reader.Read();
            if (isKind && reader.TokenType == JsonTokenType.Number)
            {
                kind = reader.GetInt32();
            }
            else if (isPath && reader.TokenType == JsonTokenType.StartArray)
            {
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    path.Add(reader.TokenType == JsonTokenType.String ? reader.GetString()! : "#");
                    reader.Skip();
                }
            }
            else
            {
                var start = (int)reader.TokenStartIndex;
                reader.Skip();
                if (isValue)
                {
                    value = start..(int)reader.BytesConsumed;
                }
            }
        }

        return kind >= 0;
    }

    private static void AddRequest(JsonElement request, List<RequestUpdate> updates)
    {
        if (request.ValueKind == JsonValueKind.Object && request.TryGetProperty("modelState", out var state))
        {
            AddState(state, ReadUnixMilliseconds(request, "timestamp"), updates);
        }
    }

    private static void AddState(JsonElement state, DateTimeOffset? requestedAt, List<RequestUpdate> updates)
    {
        if (state.ValueKind == JsonValueKind.Object
            && state.TryGetProperty("value", out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number))
        {
            updates.Add(new RequestUpdate(requestedAt, number, ReadUnixMilliseconds(state, "completedAt")));
        }
    }

    private static DateTimeOffset? ReadUnixMilliseconds(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetDouble(out var milliseconds)
            && milliseconds is > 0 and < 253402300799999d
                ? DateTimeOffset.FromUnixTimeMilliseconds((long)milliseconds)
                : null;
    }
}

/// <summary>
/// 出来事が 1 行ずつ追記される記録。Copilot 拡張の transcripts/&lt;会話 ID&gt;.jsonl と、
/// Agent Host（Copilot SDK）の session-state/&lt;会話 ID&gt;/events.jsonl が同じ形をしている。
/// </summary>
internal static class CopilotEventLog
{
    /// <param name="IsSubagent">サブエージェントの出来事か（親の会話の開始・終了と取り違えないため）。</param>
    /// <param name="RequestsTools">ツールの実行を求めた返答か（求めていれば、応答はまだ続く）。</param>
    internal readonly record struct Entry(string Type, DateTimeOffset At, bool IsSubagent, bool RequestsTools);

    internal static bool TryParse(ReadOnlySpan<byte> line, out Entry entry)
    {
        entry = default;
        string? type = null;
        DateTimeOffset? at = null;
        var isSubagent = false;
        var requestsTools = false;
        try
        {
            var reader = new Utf8JsonReader(line);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return false;
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("type"u8))
                {
                    reader.Read();
                    type = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                }
                else if (reader.ValueTextEquals("timestamp"u8))
                {
                    reader.Read();
                    at = reader.TokenType == JsonTokenType.String
                        && DateTimeOffset.TryParse(reader.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                            ? parsed
                            : null;
                }
                else if (reader.ValueTextEquals("agentId"u8))
                {
                    reader.Read();
                    isSubagent |= IsNonEmptyString(ref reader);
                    reader.Skip();
                }
                else if (reader.ValueTextEquals("data"u8))
                {
                    reader.Read();
                    ReadData(ref reader, ref isSubagent, ref requestsTools);
                }
                else
                {
                    reader.Read();
                    reader.Skip();
                }
            }
        }
        catch (JsonException)
        {
            return false;
        }

        if (string.IsNullOrEmpty(type) || at is not { } timestamp)
        {
            return false;
        }

        entry = new Entry(type, timestamp, isSubagent, requestsTools);
        return true;
    }

    private static void ReadData(ref Utf8JsonReader reader, ref bool isSubagent, ref bool requestsTools)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("parentToolCallId"u8))
            {
                reader.Read();
                isSubagent |= IsNonEmptyString(ref reader);
                reader.Skip();
            }
            else if (reader.ValueTextEquals("toolRequests"u8))
            {
                reader.Read();
                if (reader.TokenType != JsonTokenType.StartArray)
                {
                    reader.Skip();
                    continue;
                }

                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    requestsTools = true;
                    reader.Skip();
                }
            }
            else
            {
                reader.Read();
                reader.Skip();
            }
        }
    }

    private static bool IsNonEmptyString(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.String && (reader.HasValueSequence || reader.ValueSpan.Length > 0);
}

/// <summary>Agent Host（Copilot SDK）の会話の説明書き（session-state/&lt;会話 ID&gt;/workspace.yaml）。</summary>
internal static class CopilotWorkspaceDescription
{
    /// <summary>先頭の階層の client_name と cwd だけを読む。まだ書かれていなければ null。</summary>
    internal static (string ClientName, string Cwd)? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string? clientName = null;
            string? cwd = null;
            while (reader.ReadLine() is { } line)
            {
                clientName ??= ReadValue(line, "client_name:");
                cwd ??= ReadValue(line, "cwd:");
            }

            return cwd is null ? null : (clientName ?? string.Empty, cwd);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? ReadValue(string line, string key)
    {
        if (!line.StartsWith(key, StringComparison.Ordinal))
        {
            return null;
        }

        var value = line[key.Length..].Trim();
        return value.Length >= 2 && value[0] == value[^1] && value[0] is '"' or '\''
            ? value[0] == '"'
                ? value[1..^1].Replace("\\\\", "\\")
                : value[1..^1].Replace("''", "'")
            : value;
    }
}
