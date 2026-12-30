using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Checkme.Gateway.Accounts.Exports;

/// <summary>
/// The columns of a CSV file, by the names of the JSON fields: <c>price.total</c> is a field of a field, and of a list all
/// values are written into the one cell.
/// </summary>
/// <param name="Fields">Of the record.</param>
/// <param name="Each">The field with the record's lines: each gets a row, which repeats the record's own fields. Null: one row for the record.</param>
/// <param name="EachFields">Of a line.</param>
internal sealed record CsvColumns(string[] Fields, string? Each = null, string[]? EachFields = null)
{
    public IEnumerable<string> Header => Fields.Concat((EachFields ?? []).Select(name => $"{Each}.{name}"));
}

/// <summary>
/// Collects the rows of a CSV file in a temporary file, because they are found while the JSON beside it is being written and a
/// ZIP file takes one entry after the other.
/// </summary>
internal sealed class CsvFile : IAsyncDisposable
{
    private readonly Stream _file;
    private readonly StreamWriter _rows;
    private readonly CsvColumns _columns;

    /// <param name="file">Empty; it is disposed of with this.</param>
    public CsvFile(Stream file, CsvColumns columns)
    {
        _file = file;
        _columns = columns;
        // With the byte order mark spreadsheets read Cyrillic.
        _rows = new StreamWriter(file, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)) { NewLine = "\r\n" };
        _rows.WriteLine(string.Join(',', columns.Header));
    }

    public async Task AddAsync(JsonObject record)
    {
        var own = _columns.Fields.Select(field => Cell(record, field)).ToList();
        if (_columns.Each is null)
        {
            await _rows.WriteLineAsync(string.Join(',', own));
            return;
        }

        // A record without lines is still a row.
        var lines = record[_columns.Each] as JsonArray is { Count: > 0 } found ? found : [new JsonObject()];
        foreach (var line in lines)
        {
            await _rows.WriteLineAsync(string.Join(',', own.Concat(_columns.EachFields!.Select(field => Cell(line, field)))));
        }
    }

    public async Task CopyToAsync(Stream target, CancellationToken cancellationToken)
    {
        await _rows.FlushAsync(cancellationToken);
        _file.Position = 0;
        await _file.CopyToAsync(target, cancellationToken);
    }

    public async ValueTask DisposeAsync() => await _rows.DisposeAsync();

    private static string Cell(JsonNode? node, string path)
    {
        var text = Text(node, path);
        return text.AsSpan().ContainsAny(",\"\n\r") ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
    }

    private static string Text(JsonNode? node, string path)
    {
        if (node is JsonArray list)
        {
            return string.Join("; ", list.Select(element => Text(element, path)));
        }

        if (path.Length > 0)
        {
            var (field, rest) = path.Split('.', 2) is [var first, var others] ? (first, others) : (path, "");
            return node is JsonObject record ? Text(record[field], rest) : "";
        }

        return node is null ? ""
            : node.GetValueKind() == JsonValueKind.String ? Harmless(node.GetValue<string>())
            : node.ToJsonString();
    }

    /// <summary>A spreadsheet takes a text that begins like this for a formula and runs it, whoever wrote it.</summary>
    private static string Harmless(string text) => text is ['=' or '+' or '-' or '@' or '\t' or '\r' or '\n', ..] ? "'" + text : text;
}
