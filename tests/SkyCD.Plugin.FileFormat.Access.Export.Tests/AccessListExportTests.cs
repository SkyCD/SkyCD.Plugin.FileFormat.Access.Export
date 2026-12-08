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
using SkyCD.Plugin.FileFormat.Access.Export;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.Plugin.Runtime.Exceptions;
using SkyCD.Plugin.Runtime.Managers;
using UCanAccess.File;
using Xunit;
using SkyCD.Plugin.FileFormat.Access.Export.Models;
using SkyCD.TestSupport;

namespace SkyCD.Plugin.FileFormat.Access.Export.Tests;

public sealed class AccessListExportTests
{
    [Fact]
    public void Columns_NormalizeDeterministicallyWithoutLosingSupportedUnicode()
    {
        var columns = new[] { "SELECT", "select", "Žąsis", "", "bad.name", "SELECT_2", new string('x', 65) }
            .Select(name => new AccessListColumn(name, name)).ToArray();
        Assert.Equal(["SELECT", "select_2", "Žąsis", "Column4", "Column5", "SELECT_2_2", "Column7"],
            AccessListExportPlugin.NormalizeColumnNames(columns));
        Assert.False(new AccessListExportPlugin(TestTemporaryFiles.Instance).SupportedFormat.CanRead);
        Assert.True(new AccessListExportPlugin(TestTemporaryFiles.Instance).SupportedFormat.CanWrite);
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
        using var workspace = new TestWorkspace();
        var directory = workspace.Root;
        var path = Path.Combine(directory, "list.mdb");
        await new FileFormatManager([new AccessListExportPlugin(TestTemporaryFiles.Instance)])
            .WriteFileAsync("skycd-access-list", path, SampleExport());

        var header = new byte[15];
        await using (var stream = File.OpenRead(path))
        {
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
    public async Task Database_ExportsDescriptionsFromNativeJsonProperties()
    {
        using var workspace = new TestWorkspace();
        var path = Path.Combine(workspace.Root, "list.mdb");
        using var payload = JsonDocument.Parse("""
            [
              {"name":"lecture.pdf","properties":{"Description":"Public lecture notes"}},
              {"name":"legacy.pdf","description":"Legacy description","properties":{"Description":"Other"}},
              {"name":"plain.pdf","properties":null}
            ]
            """);
        await new FileFormatManager([new AccessListExportPlugin(TestTemporaryFiles.Instance)])
            .WriteFileAsync("skycd-access-list", path, payload.RootElement);

        using var database = Database.Open(path, readOnly: true);
        var table = database.GetTable("ItemList")!;
        var descriptionIndex = Array.FindIndex(table.Columns.ToArray(), column => column.Name == "Description");
        Assert.Equal(["Public lecture notes", "Legacy description", ""],
            table.Rows().Select(row => Assert.IsType<string>(row.ToArray()[descriptionIndex])));
    }

    [Fact]
    public async Task Database_WritesTheProvidedModificationTime()
    {
        const string timestamp = "2024-07-14T09:30:45Z";
        using var workspace = new TestWorkspace();
        var path = workspace.GetPath("catalog.mdb");
        using var payload = JsonDocument.Parse("""
            [{"nodeId":"track","kind":"File","name":"Track.mp3","modified":"2024-07-14T09:30:45Z"}]
            """);
        await new FileFormatManager([new AccessListExportPlugin(TestTemporaryFiles.Instance)])
            .WriteFileAsync("skycd-access-list", path, payload.RootElement);

        using var database = Database.Open(path, readOnly: true);
        var table = database.GetTable("ItemList")!;
        var index = Array.FindIndex(table.Columns.ToArray(), column => column.Name == "Modified");
        Assert.Equal(timestamp, Assert.Single(table.Rows()).ToArray()[index]);
    }

    [Fact]
    public async Task CancellationDuringInserts_PreservesDestinationAndRemovesTemporaryFiles()
    {
        using var workspace = new TestWorkspace();
        var directory = workspace.Root;
        var path = Path.Combine(directory, "list.mdb");
        await File.WriteAllTextAsync(path, "original");
        using var cancellation = new CancellationTokenSource();
        var export = new AccessListExportRequest
        {
            Columns = [new("Name", "Name")],
            Rows = Enumerable.Range(0, 1000).Select(index => (IReadOnlyDictionary<string, object?>)
                new Dictionary<string, object?> { ["Name"] = index.ToString(CultureInfo.InvariantCulture) })
        };
        var manager = new FileFormatManager([new AccessListExportPlugin(TestTemporaryFiles.Instance)]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.WriteFileAsync("skycd-access-list", path,
            export, new InlineProgress(_ => cancellation.Cancel()), cancellation.Token));
        Assert.Equal("original", await File.ReadAllTextAsync(path));
        Assert.Single(Directory.GetFiles(directory));
    }

    [Fact]
    public async Task OversizedText_FailsWithoutTruncationOrReplacingDestination()
    {
        using var workspace = new TestWorkspace();
        var directory = workspace.Root;
        var path = Path.Combine(directory, "list.mdb");
        await File.WriteAllTextAsync(path, "original");
        var export = new AccessListExportRequest
        {
            Columns = [new("Name", "Name")],
            Rows = [new Dictionary<string, object?> { ["Name"] = new string('x', 256) }]
        };
        var manager = new FileFormatManager([new AccessListExportPlugin(TestTemporaryFiles.Instance)]);
        var error = await Assert.ThrowsAsync<FileFormatWriteFailedException>(() => manager.WriteFileAsync("skycd-access-list", path, export));
        Assert.Contains("255-character", error.Message);
        Assert.Equal("original", await File.ReadAllTextAsync(path));
        Assert.Single(Directory.GetFiles(directory));
    }

    [AceProviderFact]
    [SupportedOSPlatform("windows")]
    public async Task AceEngine_ReopensGeneratedDatabaseWithLocaleSchemaAndValues()
    {
        using var workspace = new TestWorkspace();
        var directory = workspace.Root;
        object? connectionObject = null;
        object? recordsetObject = null;
        try
        {
            var path = Path.Combine(directory, "list.mdb");
            await new FileFormatManager([new AccessListExportPlugin(TestTemporaryFiles.Instance)])
                .WriteFileAsync("skycd-access-list", path, SampleExport());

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

    private static AccessListExportRequest SampleExport() => new()
    {
        Columns = [new("Name", "SELECT"), new("Other", "SELECT"), new("Empty", "Žąsis"), new("Size", "Size"), new("When", "When")],
        Rows = new IReadOnlyDictionary<string, object?>[]
        {
            new Dictionary<string, object?>
            {
                ["Name"] = "O'Brien",
                ["Other"] = "Žąsis",
                ["Empty"] = "",
                ["Size"] = 1234L,
                ["When"] = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)
            },
            new Dictionary<string, object?> { ["Name"] = "Second", ["Other"] = null }
        }
    };

    private sealed class InlineProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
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
