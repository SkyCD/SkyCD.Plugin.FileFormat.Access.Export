using SkyCD.SDK.FileFormats.DataLoss;
using SkyCD.Testing;
using SkyCD.SDK.Database.Catalog.Items;
using SkyCD.SDK.Database.Catalog.Properties;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using SkyCD.SDK.FileFormats.Reading;
using SkyCD.SDK.FileFormats.Writing;
using SkyCD.Plugin.FileFormat.Access.Export.Exceptions;
using UCanAccess.File;
using Xunit;
using SkyCD.Plugin.FileFormat.Access.Export.Models;

namespace SkyCD.Plugin.FileFormat.Access.Export.Tests;

public sealed class AccessListExportTests : IDisposable
{
    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("skycd-access-export-");

    public void Dispose() => workspace.Delete(recursive: true);

    [Fact]
    public void Columns_NormalizeDeterministicallyWithoutLosingSupportedUnicode()
    {
        var columns = new[] { "SELECT", "select", "Žąsis", "", "bad.name", "SELECT_2", new string('x', 65) }
            .Select(name => new AccessListColumn(name, name)).ToArray();
        Assert.Equal(["SELECT", "select_2", "Žąsis", "Column4", "Column5", "SELECT_2_2", "Column7"],
            AccessListExportPlugin.NormalizeColumnNames(columns));
        var plugin = new AccessListExportPlugin(TestTemporaryFiles.Instance, new RecordingTranslationService());
        Assert.IsAssignableFrom<IFileExporterCapability>(plugin);
        Assert.IsNotAssignableFrom<IFileReaderCapability>(plugin);
        Assert.False(plugin.SupportedFormat.CanRead);
        Assert.True(plugin.SupportedFormat.CanWrite);
    }

    [Fact]
    public void Values_UseInvariantNumbersAndIsoTimestamps()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("lt-LT");
            Assert.Equal("1234.5", AccessListExportPlugin.FormatValue(1234.5m));
            var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2));
            Assert.Equal(timestamp.ToString("O", CultureInfo.InvariantCulture), AccessListExportPlugin.FormatValue(timestamp));
            Assert.Equal("", AccessListExportPlugin.FormatValue(null));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public async Task Database_ReopensWithSelectedColumnsRequiredValuesAndInsertionOrder()
    {
        var directory = workspace.FullName;
        var path = Path.Combine(directory, "list.mdb");
        var length = await new AccessListExportPlugin(TestTemporaryFiles.Instance, new RecordingTranslationService())
            .WriteAsync(path, new InMemoryCatalogRepository(SampleRows()), SampleOptions());

        var header = new byte[15];
        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(stream.Length, length);
            stream.Position = 4;
            await stream.ReadExactlyAsync(header);
        }
        Assert.Equal("Standard Jet DB", Encoding.ASCII.GetString(header));

        using (var database = Database.Open(path, readOnly: true))
        {
            Assert.Equal(["ItemList"], database.GetTableNames().ToArray());
            var table = database.GetTable("ItemList")!;
            Assert.Equal(["SELECT", "SELECT_2", "Žąsis", "Size", "When"],
                table.Columns.Select(column => column.Name).ToArray());
            Assert.All(table.Columns, column =>
            {
                Assert.True(column.Required);
                Assert.Equal(510, column.ColumnLength);
            });

            var rows = table.Rows().Select(row => row.ToArray()).ToArray();
            Assert.Equal(2, rows.Length);
            Assert.Equal(new object[] { "O'Brien", "Žąsis", "", "1234", "2026-01-02T03:04:05.0000000+00:00" }, rows[0]);
            Assert.Equal(new object[] { "Second", "", "", "", "" }, rows[1]);
        }

        Assert.Single(Directory.GetFiles(directory));
    }

    [Fact]
    public async Task Database_DefaultExportOmitsDiskColumn()
    {
        var path = Path.Combine(workspace.FullName, "list.mdb");
        var record = new CatalogItem("song", "concert.mp3", CatalogItemKind.File)
        {
            Path = "/Music/concert.mp3",
            Size = 8421376,
            Properties = new SkyCD.SDK.Database.Catalog.Properties.PropertiesCollection { ["Disk"] = "Music disc" }
        };
        IFileExporterCapability exporter = new AccessListExportPlugin(TestTemporaryFiles.Instance, new RecordingTranslationService());
        await exporter.WriteAsync(path, new InMemoryCatalogRepository(new[] { record }));

        using var database = Database.Open(path, readOnly: true);
        var table = database.GetTable("ItemList")!;
        Assert.Equal(["Name", "Path", "Kind", "SizeBytes", "Modified", "Description"],
            table.Columns.Select(column => column.Name).ToArray());
        Assert.Equal(new object[] { "concert.mp3", "/Music/concert.mp3", "file", "8421376", "", "" },
            Assert.Single(table.Rows()).ToArray());
    }

    [Fact]
    public async Task Database_ExplicitDiskColumnExportsEntryProperty()
    {
        var path = Path.Combine(workspace.FullName, "list.mdb");
        CatalogItem[] records =
        [
            new("song", "concert.mp3", CatalogItemKind.File)
            {
                Properties = new SkyCD.SDK.Database.Catalog.Properties.PropertiesCollection { ["disk"] = "Music disc" }
            },
            new("plain", "plain.pdf", CatalogItemKind.File)
        ];
        await new AccessListExportPlugin(TestTemporaryFiles.Instance, new RecordingTranslationService())
            .WriteAsync(path, new InMemoryCatalogRepository(records), new AccessListExportOptions
            {
                Columns = [new("Name", "Name"), new("Disk", "Disk")]
            });

        using var database = Database.Open(path, readOnly: true);
        var table = database.GetTable("ItemList")!;
        Assert.Equal(["Name", "Disk"], table.Columns.Select(column => column.Name).ToArray());
        var rows = table.Rows().Select(row => row.ToArray()).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Equal(new object[] { "concert.mp3", "Music disc" }, rows[0]);
        Assert.Equal(new object[] { "plain.pdf", "" }, rows[1]);
    }

    [Fact]
    public async Task Database_ExportsDescriptionAndModificationTimeFromTypedProperties()
    {
        const string timestamp = "2024-07-14T09:30:45Z";
        var path = Path.Combine(workspace.FullName, "list.mdb");
        using var json = JsonDocument.Parse("\"Public lecture notes\"");
        CatalogItem[] records =
        [
            new("lecture", "lecture.pdf", CatalogItemKind.File)
            {
                Properties = new SkyCD.SDK.Database.Catalog.Properties.PropertiesCollection
                {
                    ["description"] = json.RootElement,
                    [KnownPropertyKeys.LastWriteTime] = timestamp
                }
            },
            new("plain", "plain.pdf", CatalogItemKind.File)
        ];
        await new AccessListExportPlugin(TestTemporaryFiles.Instance, new RecordingTranslationService()).WriteAsync(path, new InMemoryCatalogRepository(records));

        using var database = Database.Open(path, readOnly: true);
        var table = database.GetTable("ItemList")!;
        var description = Array.FindIndex(table.Columns.ToArray(), column => column.Name == "Description");
        var modified = Array.FindIndex(table.Columns.ToArray(), column => column.Name == "Modified");
        var rows = table.Rows().Select(row => row.ToArray()).ToArray();
        Assert.Equal("Public lecture notes", rows[0][description]);
        Assert.Equal(timestamp, rows[0][modified]);
        Assert.Equal("", rows[1][description]);
    }

    [Fact]
    public async Task CancellationDuringInsertsPreservesDestinationAndCleansUpTemporaryFiles()
    {
        var path = Path.Combine(workspace.FullName, "list.mdb");
        await File.WriteAllTextAsync(path, "original");
        using var cancellation = new CancellationTokenSource();
        async IAsyncEnumerable<CatalogItem> Records()
        {
            for (var index = 0; index < 64; index++)
            {
                await Task.Yield();
                yield return new CatalogItem(index.ToString(CultureInfo.InvariantCulture), "Name", CatalogItemKind.File);
            }

            cancellation.Cancel();
        }

        var plugin = new AccessListExportPlugin(TestTemporaryFiles.Instance, new RecordingTranslationService());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => plugin.WriteAsync(path, new StreamingCatalogRepository(Records()),
            new AccessListExportOptions { Columns = [new("Name", "Name")] }, cancellationToken: cancellation.Token));

        Assert.Equal("original", await File.ReadAllTextAsync(path));
        Assert.Single(workspace.EnumerateFileSystemInfos());
    }

    [Fact]
    public async Task OversizedTextFailsWithoutTruncationOrReplacingDestination()
    {
        var path = Path.Combine(workspace.FullName, "list.mdb");
        await File.WriteAllTextAsync(path, "original");
        var records = new[] { new CatalogItem("row", new string('x', 256), CatalogItemKind.File) };
        var plugin = new AccessListExportPlugin(TestTemporaryFiles.Instance, new RecordingTranslationService());

        var error = await Assert.ThrowsAsync<AccessExportValueTooLongException>(() => plugin.WriteAsync(path, new InMemoryCatalogRepository(records)));
        Assert.Contains("255-character", error.Message);
        Assert.Equal("original", await File.ReadAllTextAsync(path));
        Assert.Single(workspace.EnumerateFileSystemInfos());
    }

    [Fact]
    public async Task CompleteExportCannotReplaceExistingDestination()
    {
        var path = Path.Combine(workspace.FullName, "list.mdb");
        await File.WriteAllTextAsync(path, "original");

        await Assert.ThrowsAsync<IOException>(() => new AccessListExportPlugin(TestTemporaryFiles.Instance, new RecordingTranslationService())
            .WriteAsync(path, new InMemoryCatalogRepository(SampleRows()), SampleOptions()));

        Assert.Equal("original", await File.ReadAllTextAsync(path));
        Assert.Single(workspace.EnumerateFileSystemInfos());
    }

    [Fact]
    public async Task ReportsLossOfEntryIdsAndStatus()
    {
        var plugin = new AccessListExportPlugin(TestTemporaryFiles.Instance, new RecordingTranslationService());
        var row = new CatalogItem("row", "Name", CatalogItemKind.File)
        {
            ParentId = "parent",
            Size = 2,
            Status = "tracked"
        };
        var loss = await plugin.AssessDataLossAsync("list.mdb", new InMemoryCatalogRepository(new[] { row }));
        Assert.True(loss[FileFormatDataLossCategories.EntryIds] > 0);
        Assert.True(loss[FileFormatDataLossCategories.EntryStatuses] > 0);
    }

    [AceProviderFact]
    [SupportedOSPlatform("windows")]
    public async Task AceEngine_ReopensGeneratedDatabaseWithLocaleSchemaAndValues()
    {
        var directory = workspace.FullName;
        object? connectionObject = null;
        object? recordsetObject = null;
        try
        {
            var path = Path.Combine(directory, "list.mdb");
            await new AccessListExportPlugin(TestTemporaryFiles.Instance, new RecordingTranslationService()).WriteAsync(path, new InMemoryCatalogRepository(SampleRows()), SampleOptions());

            var provider = AceProviderFactAttribute.FindProvider();
            Assert.NotNull(provider);
            connectionObject = Activator.CreateInstance(Type.GetTypeFromProgID("ADODB.Connection")!);
            dynamic connection = connectionObject!;
            connection.Open($"Provider={provider};Data Source={path};");
            Assert.Equal(1033, (int)connection.Properties.Item("Locale Identifier").Value);

            recordsetObject = connection.Execute("SELECT * FROM [ItemList]");
            dynamic rows = recordsetObject!;
            Assert.Equal(5, (int)rows.Fields.Count);
            string[] expectedNames = ["SELECT", "SELECT_2", "Žąsis", "Size", "When"];
            for (var index = 0; index < expectedNames.Length; index++)
                Assert.Equal(expectedNames[index], (string)rows.Fields[index].Name);

            Assert.Equal(new object?[] { "O'Brien", "Žąsis", "", "1234", "2026-01-02T03:04:05.0000000+00:00" },
                Enumerable.Range(0, 5).Select(index => (object?)rows.Fields[index].Value).ToArray());
            rows.MoveNext();
            Assert.Equal("Second", (string)rows.Fields[0].Value);
            rows.MoveNext();
            Assert.True((bool)rows.EOF);
            rows.Close();
            connection.Close();
        }
        finally
        {
            if (recordsetObject is not null) Marshal.FinalReleaseComObject(recordsetObject);
            if (connectionObject is not null) Marshal.FinalReleaseComObject(connectionObject);
        }
    }

    private static AccessListExportOptions SampleOptions() => new()
    {
        Columns = [new("Name", "SELECT"), new("Other", "SELECT"), new("Empty", "Žąsis"), new("ReportSize", "Size"), new("When", "When")]
    };

    private static CatalogItem[] SampleRows() =>
    [
        new("first", "O'Brien", CatalogItemKind.File)
        {
            Properties = new SkyCD.SDK.Database.Catalog.Properties.PropertiesCollection
            {
                ["Other"] = "Žąsis",
                ["Empty"] = "",
                ["ReportSize"] = 1234L,
                ["When"] = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)
            }
        },
        new("second", "Second", CatalogItemKind.File)
    ];

}

public sealed class AceProviderFactAttribute : FactAttribute
{
    public AceProviderFactAttribute()
    {
        if (FindProvider() is null)
            Skip = "Requires Windows and an ACE or Jet OLE DB provider; Microsoft Access is not required.";
    }

    internal static string? FindProvider()
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (var provider in new[] { "Microsoft.ACE.OLEDB.16.0", "Microsoft.ACE.OLEDB.12.0", "Microsoft.Jet.OLEDB.4.0" })
            if (CanActivate(provider)) return provider;
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static bool CanActivate(string progId)
    {
        object? instance = null;
        try
        {
            var type = Type.GetTypeFromProgID(progId);
            if (type is null) return false;
            instance = Activator.CreateInstance(type);
            return instance is not null;
        }
        catch (COMException) { return false; }
        finally
        {
            if (instance is not null && Marshal.IsComObject(instance)) Marshal.FinalReleaseComObject(instance);
        }
    }
}
