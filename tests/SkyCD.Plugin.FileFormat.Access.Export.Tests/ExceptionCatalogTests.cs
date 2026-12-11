using System;
using SkyCD.Plugin.FileFormat.Access.Export.Exceptions;
using SkyCD.SDK.Localization;
using Xunit;

namespace SkyCD.Plugin.FileFormat.Access.Export.Tests;

public sealed class ExceptionCatalogTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("lt")]
    public void ExporterRegistersTranslationsForEveryExportError(string culture)
    {
        Assert.Single(typeof(AccessListExportPlugin).GetConstructors());
        var registry = new RecordingTranslationRegistry();
        _ = new AccessListExportPlugin(TestTemporaryFiles.Instance, registry);

        var catalog = Assert.IsType<EmbeddedTranslationCatalog>(registry.Catalog);
        var yaml = Assert.IsType<string>(catalog.GetCatalog(culture));
        Assert.Contains(CatalogEntry(typeof(AccessExportInvalidColumnCountException)), yaml);
        Assert.Contains(CatalogEntry(typeof(AccessExportOperationException)), yaml);
        Assert.Contains(CatalogEntry(typeof(AccessExportValueTooLongException)), yaml);
    }

    [Fact]
    public void MissingColumnsUseTheTypedExportError() =>
        Assert.Throws<AccessExportInvalidColumnCountException>(() => AccessListExportPlugin.NormalizeColumnNames([]));

    private static string CatalogEntry(Type exceptionType)
    {
        var key = ExceptionTranslationKey.FromType(exceptionType);
        return $"              {key[(key.LastIndexOf('.') + 1)..]}: \"";
    }
}
