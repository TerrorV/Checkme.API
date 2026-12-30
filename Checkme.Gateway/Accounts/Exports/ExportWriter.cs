using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Checkme.Accounts;

namespace Checkme.Gateway.Accounts.Exports;

/// <summary>
/// Writes everything a party has into a ZIP file (accounts-v1.md, "Your data"). One list, one record and a piece of one picture are
/// in memory at a time. With an <see cref="ExportMeasure"/> as the target it says how large the file would be: it then looks
/// at a part of what there is much of, and loads no picture.
/// </summary>
internal sealed class ExportWriter
{
    // How much of each is looked at for the size.
    private const int DocumentsMeasured = 50;
    private const int ItemsMeasured = 20;
    private const int ReceiptsMeasured = 20;

    private const int ReceiptsPerPage = 100;

    /// <summary>Left out wherever they are: the ID of a list can be what opens it, and what makes a call repeatable says nothing to people.</summary>
    private static readonly string[] LeftOut = ["listId", "idempotencyKey"];

    /// <summary>For files, not for HTML: Cyrillic stays readable.</summary>
    private static readonly JsonSerializerOptions Compact = new(JsonSerializerOptions.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly JsonSerializerOptions Indented = new(Compact) { WriteIndented = true };

    private static readonly CsvColumns ListColumns = new(["list"], "items", ["name", "state", "quantity", "unit", "barcode", "pictureFile", "updatedAt"]);

    private static readonly CsvColumns StoreColumns = new(["store"], "placements", ["section", "name", "barcode"]);

    /// <summary>The files that are one call each; the others need one for each item or receipt.</summary>
    private static readonly (string Name, string Path, CsvColumns Columns)[] Records =
    [
        ("types", "ItemTypes", new(["id", "name", "description"])),
        ("places", "Locations", new(["id", "name", "description"])),
        ("intake", "intake", new(["id", "name", "quantity", "unit", "barcode", "status", "createdAt"])),
        ("recipes", "recipes", new(["id", "name", "servings", "otherCost", "product.itemId", "product.quantity", "product.unit", "product.mode", "createdAt", "updatedAt"], "lines", ["itemId", "quantity", "unit"])),
        ("batches", "batches", new(["id", "recipeId", "recipeName", "itemId", "good", "failed", "unit", "expiresOn", "note", "cost.currency", "cost.total", "cost.perPiece", "createdAt", "memberId", "undoneAt"], "lines", ["itemId", "quantity", "unit", "cost"])),
        ("sales", "sales", new(["id", "note", "createdAt", "memberId", "undoneAt"], "items", ["itemId", "itemName", "quantity", "unit", "price.currency", "price.price", "price.priceUnit", "price.total", "cost.total"])),
        ("consumption", "consumption/proposals", new(["id", "kind", "note", "status", "createdAt", "decidedAt"], "lines", ["itemId", "quantity", "unit"])),
        ("reorders", "reorder/suggestions?includeClosed=true", new(["id", "itemId", "name", "amount", "baseUnit", "threshold", "status", "isOpen", "createdAt", "closedAt"])),
    ];

    private static readonly CsvColumns ItemColumns = new(
        ["id", "name", "description", "typeId", "amount", "baseUnit", "reorderThreshold", "reorderMode", "sellingPrice", "priceUnit", "expiresAt", "locations.name", "barcodes.code", "createdAt", "updatedAt"]);

    private static readonly CsvColumns MovementColumns = new(
        ["id", "itemId", "itemName", "delta", "enteredQuantity", "enteredUnit", "amountAfter", "reason", "sourceRef", "note", "createdAt", "memberId"]);

    private static readonly CsvColumns PriceColumns = new(
        ["itemId", "itemName", "day", "source", "shop", "name", "paid", "currency", "quantity", "unit", "unitPrice", "priceUnit", "receiptId", "savedAt", "memberId"]);

    private static readonly CsvColumns ReceiptColumns = new(
        ["id", "day", "shop", "currency", "total", "other", "createdAt", "memberId"], "lines", ["name", "quantity", "unit", "paid", "itemId"]);

    private readonly PartyReader _reader;
    private readonly PartyRecord _party;
    private readonly ZipArchive _zip;
    private readonly ExportFiles _files;
    private readonly DateTimeOffset _now;
    private readonly ExportMeasure? _measure;
    private readonly CancellationToken _cancellation;

    private ExportWriter(PartyReader reader, PartyRecord party, ZipArchive zip, ExportFiles files, DateTimeOffset now, ExportMeasure? measure, CancellationToken cancellation)
    {
        _reader = reader;
        _party = party;
        _zip = zip;
        _files = files;
        _now = now;
        _measure = measure;
        _cancellation = cancellation;
    }

    /// <exception cref="ServiceUnavailableException">What is in <paramref name="target"/> then is worth nothing.</exception>
    public static async Task WriteAsync(
        PartyReader reader, PartyRecord party, Stream target, ExportFiles files, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var zip = await ZipArchive.CreateAsync(target, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, cancellationToken);
        var writer = new ExportWriter(reader, party, zip, files, now, target as ExportMeasure, cancellationToken);
        await writer.AddTextAsync("README.txt", writer.Readme());
        await writer.AddJsonAsync("party.json", JsonSerializer.SerializeToNode(party, Compact)!);
        await writer.AddDocumentsAsync();
        if (reader.HasInventory)
        {
            await writer.AddInventoryAsync();
        }
    }

    // ---- Lists and stores

    private async Task AddDocumentsAsync()
    {
        await using var lists = NewCsv(ListColumns);
        await using var stores = NewCsv(StoreColumns);
        var written = new Dictionary<Guid, string>();
        var numbered = _party.Documents.Select((document, index) => (document, Number: index + 1)).ToList();
        await SampleAsync(numbered.Where(d => !d.document.Ended).ToList(), DocumentsMeasured, async documents =>
        {
            foreach (var (document, number) in documents)
            {
                EnsureSpace();
                var name = $"{number:000} {FileName(document.Name)}".TrimEnd();
                if (document.Kind == DocumentKind.List ? await AddListAsync(document, name, lists) : await AddStoreAsync(document, name, stores))
                {
                    written[document.Id] = PathOf(document, name);
                }
            }
        });

        await AddCsvAsync("lists.csv", lists);
        await AddCsvAsync("stores.csv", stores);
        await AddJsonAsync("documents.json", new JsonArray(
        [
            .. numbered.Select(d => new JsonObject
            {
                ["number"] = d.Number,
                ["kind"] = JsonSerializer.SerializeToNode(d.document.Kind, Compact),
                ["name"] = d.document.Name,
                ["access"] = JsonSerializer.SerializeToNode(d.document.Access, Compact),
                ["feedsInventory"] = d.document.FeedsInventory,
                ["ended"] = d.document.Ended,
                ["file"] = written.GetValueOrDefault(d.document.Id),
            }),
        ]));
    }

    private static string PathOf(Document document, string name) => $"{(document.Kind == DocumentKind.List ? "lists" : "stores")}/{name}.json";

    /// <summary>False when there is no such list: it was registered and never made.</summary>
    private async Task<bool> AddListAsync(Document document, string name, CsvFile csv)
    {
        if (await _reader.ListAsync(document.Id, _cancellation) is not { } list)
        {
            return false;
        }

        var number = 0;
        foreach (var item in Objects(list["items"]))
        {
            number++;
            if (item["picture"]?.GetValue<Guid>() is { } picture)
            {
                item.Remove("picture");
                if (await AddPictureAsync(document.Id, picture, $"lists/{name}/{number:000} {FileName(Text(item["name"]))}".TrimEnd()) is { } file)
                {
                    item["pictureFile"] = file;
                }
            }
        }

        list.Remove("id");
        list.Insert(0, "name", document.Name);
        await AddJsonAsync(PathOf(document, name), list);
        list["list"] = document.Name;
        await csv.AddAsync(list);
        return true;
    }

    /// <summary>The name of its file; null when the picture was removed since the list was read.</summary>
    private async Task<string?> AddPictureAsync(Guid listId, Guid pictureId, string name)
    {
        if (_measure is not null)
        {
            await _measure.AddPictureAsync(async () =>
            {
                using var asked = await _reader.PictureAsync(listId, pictureId, _cancellation);
                return asked is null ? null : asked.Content.Headers.ContentLength ?? 0;
            });
            return name + ".jpg";
        }

        using var response = await _reader.PictureAsync(listId, pictureId, _cancellation);
        if (response is null)
        {
            return null;
        }

        name += response.Content.Headers.ContentType?.MediaType == "image/webp" ? ".webp" : ".jpg";
        await using var entry = await OpenAsync(name, CompressionLevel.NoCompression);
        await response.Content.CopyToAsync(entry, _cancellation);
        return name;
    }

    /// <summary>False when there is no such store: it was registered and never made.</summary>
    private async Task<bool> AddStoreAsync(Document document, string name, CsvFile csv)
    {
        if (await _reader.StoreAsync(document.Id, _cancellation) is not { } store)
        {
            return false;
        }

        store.Remove("id");
        await AddJsonAsync(PathOf(document, name), store);

        var sections = Objects(store["sections"]).ToDictionary(section => Text(section["id"]), section => Text(section["name"]));
        foreach (var placement in Objects(store["placements"]))
        {
            placement["section"] = sections.GetValueOrDefault(Text(placement["sectionId"]));
        }

        store["store"] = document.Name;
        await csv.AddAsync(store);
        return true;
    }

    // ---- The inventory

    private async Task AddInventoryAsync()
    {
        foreach (var (name, path, columns) in Records)
        {
            await AddRecordsAsync(name, columns, _reader.RecordsAsync(path, mayBeGone: false, _cancellation));
        }

        var items = new List<Item>();
        await AddRecordsAsync("items", ItemColumns, NotingAsync(_reader.RecordsAsync("Items", mayBeGone: false, _cancellation), items));
        await SampleAsync(items, ItemsMeasured, some => AddRecordsAsync("movements", MovementColumns, MovementsAsync(some)));
        await SampleAsync(items, ItemsMeasured, some => AddRecordsAsync("prices", PriceColumns, PricesAsync(some)));
        await SampleAsync(await ReceiptIdsAsync(), ReceiptsMeasured, some => AddRecordsAsync("receipts", ReceiptColumns, ReceiptsAsync(some)));
    }

    private static async IAsyncEnumerable<JsonObject> NotingAsync(IAsyncEnumerable<JsonObject> records, List<Item> items)
    {
        await foreach (var record in records)
        {
            items.Add(new Item(record["id"]!.GetValue<long>(), Text(record["name"])));
            yield return record;
        }
    }

    private async IAsyncEnumerable<JsonObject> MovementsAsync(IEnumerable<Item> items)
    {
        foreach (var item in items)
        {
            await foreach (var movement in _reader.RecordsAsync($"Items/{item.Id}/movements", mayBeGone: true, _cancellation))
            {
                movement["itemName"] = item.Name;
                yield return movement;
            }
        }
    }

    private async IAsyncEnumerable<JsonObject> PricesAsync(IEnumerable<Item> items)
    {
        foreach (var item in items)
        {
            var prices = await _reader.RecordAsync($"Items/{item.Id}/prices", _cancellation);
            foreach (var price in Objects(prices?["prices"]))
            {
                price["itemId"] = item.Id;
                price["itemName"] = item.Name;
                yield return price;
            }
        }
    }

    private async IAsyncEnumerable<JsonObject> ReceiptsAsync(IEnumerable<long> ids)
    {
        foreach (var id in ids)
        {
            if (await _reader.RecordAsync($"receipts/{id}", _cancellation) is { } receipt)
            {
                yield return receipt;
            }
        }
    }

    private async Task<IReadOnlyCollection<long>> ReceiptIdsAsync()
    {
        // A receipt saved meanwhile moves the others to the next page, where some are seen again.
        var ids = new HashSet<long>();
        for (var page = 1; ; page++)
        {
            var answer = await _reader.RecordAsync($"receipts?page={page}&pageSize={ReceiptsPerPage}", _cancellation)
                ?? throw new ServiceUnavailableException("InventoryService has no receipts");
            var before = ids.Count;
            var onPage = Objects(answer["receipts"]).Select(receipt => receipt["id"]!.GetValue<long>()).ToList();
            ids.UnionWith(onPage);
            if (onPage.Count < ReceiptsPerPage || ids.Count == before)
            {
                return ids;
            }
        }
    }

    // ---- Entries

    /// <summary>All of them, or for the size the first few, the rest being taken to be like them.</summary>
    private Task SampleAsync<T>(IReadOnlyCollection<T> all, int measured, Func<IEnumerable<T>, Task> write) =>
        _measure is null || all.Count <= measured
            ? write(all)
            : _measure.ExtrapolateAsync(measured, all.Count, () => write(all.Take(measured)));

    /// <summary>The records as <c>inventory/{name}.json</c>, one in each line of an array, and as <c>inventory/{name}.csv</c>.</summary>
    private async Task AddRecordsAsync(string name, CsvColumns columns, IAsyncEnumerable<JsonObject> records)
    {
        EnsureSpace();
        await using var csv = NewCsv(columns);
        await using (var json = await OpenAsync($"inventory/{name}.json", CompressionLevel.Optimal))
        {
            var before = "[\n";
            await foreach (var record in records)
            {
                LeaveOut(record);
                await json.WriteAsync(Encoding.UTF8.GetBytes(before), _cancellation);
                await JsonSerializer.SerializeAsync(json, record, Compact, _cancellation);
                await csv.AddAsync(record);
                before = ",\n";
            }

            await json.WriteAsync(Encoding.UTF8.GetBytes(before == ",\n" ? "\n]\n" : "[]\n"), _cancellation);
        }

        await AddCsvAsync($"inventory/{name}.csv", csv);
    }

    private static void LeaveOut(JsonNode? node)
    {
        if (node is JsonObject record)
        {
            foreach (var name in LeftOut)
            {
                record.Remove(name);
            }

            foreach (var (_, value) in record)
            {
                LeaveOut(value);
            }
        }
        else if (node is JsonArray list)
        {
            foreach (var element in list)
            {
                LeaveOut(element);
            }
        }
    }

    private async Task AddJsonAsync(string name, JsonNode content)
    {
        await using var entry = await OpenAsync(name, CompressionLevel.Optimal);
        await JsonSerializer.SerializeAsync(entry, content, Indented, _cancellation);
    }

    private async Task AddTextAsync(string name, string content)
    {
        await using var entry = await OpenAsync(name, CompressionLevel.Optimal);
        await entry.WriteAsync(Encoding.UTF8.GetBytes(content), _cancellation);
    }

    private async Task AddCsvAsync(string name, CsvFile csv)
    {
        await using var entry = await OpenAsync(name, CompressionLevel.Optimal);
        await csv.CopyToAsync(entry, _cancellation);
    }

    private Task<Stream> OpenAsync(string name, CompressionLevel compression)
    {
        var entry = _zip.CreateEntry(name, compression);
        entry.LastWriteTime = _now;
        return entry.OpenAsync(_cancellation);
    }

    private CsvFile NewCsv(CsvColumns columns) => new(_files.CreateTemporary(), columns);

    private void EnsureSpace()
    {
        if (_measure is null)
        {
            _files.EnsureSpace();
        }
    }

    private static IEnumerable<JsonObject> Objects(JsonNode? list) => (list as JsonArray ?? []).OfType<JsonObject>();

    private static string Text(JsonNode? text) => text?.GetValue<string>() ?? "";

    /// <summary>
    /// Of a name what every system takes for part of a file name, and nothing that is a way to another folder. It follows a
    /// number, so that it need not be unique, nor anything at all.
    /// </summary>
    private static string FileName(string name)
    {
        var plain = new string([.. name.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' ? c : '_')]);
        return (plain.Length > 40 ? plain[..40] : plain).Trim();
    }

    private string Readme() => string.Create(CultureInfo.InvariantCulture, $"""
        Everything "{_party.Name}" has, as of {_now.UtcDateTime:yyyy-MM-dd HH:mm} UTC.

        party.json       the {(_party.Kind == PartyKind.Business ? "business" : "household")} and its members
        documents.json   the lists and stores, and which file each is in
        lists/           each list with its items, and a folder with their pictures
        lists.csv        the items of all lists
        stores/          each store with its sections, map and places
        stores.csv       the places of all stores
        {(_reader.HasInventory
            ? "inventory/       items, movements, prices, receipts, recipes, batches, sales and more"
            : "There is no inventory in this installation.")}

        JSON files have everything and are for programs. CSV files are for spreadsheets: UTF-8, separated by commas, with the names of
        the JSON fields in the first line. A ' at the beginning of a text keeps the spreadsheet from running it as a formula.
        Times are UTC. A memberId is an accountId in party.json, unless that person has left.
        What was changed while this file was being made may be in it or not.

        Not in it: links, invitations and keys; the settings of photo recognition (its photos are not kept anywhere); and what was in lists and stores that
        have ended, which are only named in documents.json.

        """).ReplaceLineEndings("\r\n");

    private sealed record Item(long Id, string Name);
}
