using SkyCD.SDK.FileFormats.DataLoss;
using SkyCD.SDK.Database.Catalog.Properties;
using SkyCD.SDK.Database.Catalog;
using SkyCD.SDK.Database.Catalog.Items;
using FileDataType = UCanAccess.File.DataType;
using SkyCD.Plugin.FileFormat.Access.Export.Exceptions;
using SkyCD.Plugin.FileFormat.Access.Export.Models;

using SkyCD.SDK.FileFormats;
using SkyCD.SDK.FileFormats.Writing;
using SkyCD.SDK.FileSystem.Temporary;
using SkyCD.SDK.Localization;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json;
using System.Threading;
using System;
using UCanAccess.File;

namespace SkyCD.Plugin.FileFormat.Access.Export;

public sealed class AccessListExportPlugin : IFileExporterCapability
{
    private const int MaxTextCharacters = 255;
    private readonly ITemporaryFileService temporaryFiles;

    public AccessListExportPlugin(ITemporaryFileService temporaryFiles, ITranslationService registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        this.temporaryFiles = temporaryFiles;
        registry.RegisterCatalog(new EmbeddedTranslationCatalog(typeof(AccessListExportPlugin).Assembly,
            "SkyCD.Plugin.FileFormat.Access.Export.Translations."));
    }

    public FileFormatDescriptor SupportedFormat => new("skycd-access-list", "Access list export (*.mdb)",
        [".mdb"], ["application/x-msaccess"], CanRead: false, CanWrite: true);

    public async Task<FileFormatDataLossCollection> AssessDataLossAsync(string fileName,
        ICatalog catalog,
        CancellationToken cancellationToken = default)
    {
        var loss = new FileFormatDataLossCollection();
        loss.Add(FileFormatDataLossCategories.CatalogMetadata, catalog.Properties.Count);
        await foreach (var record in catalog.Items.GetAll(cancellationToken).WithCancellation(cancellationToken))
        {
            loss.Add(FileFormatDataLossCategories.EntryIds);
            if (!string.IsNullOrEmpty(record.ParentId)) loss.Add(FileFormatDataLossCategories.EntryParentIds);
            if (!string.IsNullOrWhiteSpace(record.Status)) loss.Add(FileFormatDataLossCategories.EntryStatuses);
            if (record.Properties.Count > 0) loss.Add(FileFormatDataLossCategories.EntryProperties, record.Properties.Count);
        }

        return loss;
    }

    public Task<long> WriteAsync(string destinationPath, ICatalog catalog,
        CancellationToken cancellationToken = default) =>
        WriteAsync(destinationPath, catalog, new AccessListExportOptions(), cancellationToken);

    /// <summary>Writes the record stream using the selected Access columns.</summary>
    public async Task<long> WriteAsync(string destinationPath, ICatalog catalog,
        AccessListExportOptions export,
        CancellationToken cancellationToken = default)
    {
        var records = catalog.Items.GetAll(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var columns = export.Columns.ToArray();
        var names = NormalizeColumnNames(columns);
        var destination = Path.GetFullPath(destinationPath);
        using var temporary = temporaryFiles.CreateDirectory(Path.GetDirectoryName(destination));
        var databasePath = temporary.GetFilePath("catalog.mdb");

        await Task.Run(() => WriteDatabaseAsync(databasePath, records, columns, names,
            cancellationToken), cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        var length = new FileInfo(databasePath).Length;
        File.Move(databasePath, destination, overwrite: false);
        return length;
    }

    public static IReadOnlyList<string> NormalizeColumnNames(IReadOnlyList<AccessListColumn> columns)
    {
        if (columns.Count is < 1 or > 255) throw new AccessExportInvalidColumnCountException();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>(columns.Count);
        for (var index = 0; index < columns.Count; index++)
        {
            var name = columns[index].DisplayName?.Trim() ?? string.Empty;
            if (name.Length is 0 or > 64 || name.Any(character => char.IsControl(character) || ".![]`".Contains(character)))
                name = $"Column{index + 1}";
            var candidate = name;
            for (var suffix = 2; !used.Add(candidate); suffix++)
            {
                var ending = $"_{suffix}";
                candidate = name[..Math.Min(name.Length, 64 - ending.Length)] + ending;
            }
            names.Add(candidate);
        }
        return names;
    }

    public static string FormatValue(object? value) => value switch
    {
        null => string.Empty,
        DateTimeOffset date => date.ToString("O", CultureInfo.InvariantCulture),
        DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
        JsonElement element when element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        JsonElement element when element.ValueKind == JsonValueKind.String => element.GetString() ?? string.Empty,
        JsonElement element => element.GetRawText(),
        IFormattable formatted => formatted.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
        _ => value.ToString() ?? string.Empty
    };

    private static object? ResolveValue(CatalogItem record, string key) => key.ToLowerInvariant() switch
    {
        "name" => record.Name,
        "path" => record.Path ?? ReadProperty(record.Properties, "Path"),
        "kind" => record.Kind.ToString().ToLowerInvariant(),
        "type" => record.Kind.ToString(),
        "id" or "nodeid" => record.Id,
        "parentid" => record.ParentId,
        "size" or "sizebytes" => record.Size,
        "childrencount" => record.ChildrenCount,
        "contentsstate" => record.ContentsState.ToString(),
        "status" => record.Status,
        "modified" => ReadProperty(record.Properties, "Modified") ?? ReadProperty(record.Properties, KnownPropertyKeys.LastWriteTime),
        _ => ReadProperty(record.Properties, key)
    };

    private static object? ReadProperty(IReadOnlyDictionary<string, object?> properties, string name)
    {
        if (properties.TryGetValue(name, out var direct))
        {
            return direct;
        }

        foreach (var (key, value) in properties)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }

    private static async Task WriteDatabaseAsync(string path, IAsyncEnumerable<CatalogItem> records,
        IReadOnlyList<AccessListColumn> columns, IReadOnlyList<string> names,
        CancellationToken cancellationToken)
    {
        var operation = "creating the Jet database";
        try
        {
            using var database = Database.Create(path, version: "2003");
            operation = "creating the ItemList table";
            var table = database.CreateTable("ItemList", names.Select(name =>
                new ColumnBuilder(name, FileDataType.Text)
                    .WithLength(MaxTextCharacters * 2)
                    .WithRequired()).ToArray());

            operation = "inserting rows";
            await foreach (var record in records.WithCancellation(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var values = new object[names.Count];
                for (var index = 0; index < names.Count; index++)
                {
                    var text = FormatValue(ResolveValue(record, columns[index].Key));
                    if (text.Length > MaxTextCharacters) throw new AccessExportValueTooLongException(names[index]);
                    values[index] = text;
                }
                table.AddRow(values);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not AccessExportValueTooLongException)
        {
            throw new AccessExportOperationException(operation, exception);
        }
    }
}
