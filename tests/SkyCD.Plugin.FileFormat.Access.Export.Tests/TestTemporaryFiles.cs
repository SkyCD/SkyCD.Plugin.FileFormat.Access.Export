using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.SDK.Services;

internal sealed class TestTemporaryFiles : IPluginTemporaryFileService
{
    internal static TestTemporaryFiles Instance { get; } = new();

    public IPluginTemporaryFileLease Create(string fileName) =>
        new FileLease(Directory.CreateTempSubdirectory(), fileName);

    public IPluginTemporaryFileLease CreateInDirectory(string fileName, string parentDirectory) =>
        new FileLease(Directory.CreateDirectory(System.IO.Path.Combine(parentDirectory, System.Guid.NewGuid().ToString("N"))),
            fileName);

    public IPluginTemporaryDirectoryLease CreateDirectory() => throw new System.NotSupportedException();

    public async Task<IPluginTemporaryFileLease> CopyFromAsync(
        Stream source, string fileName, CancellationToken cancellationToken = default)
    {
        var lease = Create(fileName);
        try
        {
            await using var target = File.Create(lease.Path);
            await source.CopyToAsync(target, cancellationToken);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private sealed class FileLease(DirectoryInfo directory, string fileName) : IPluginTemporaryFileLease
    {
        public string Path => System.IO.Path.Combine(directory.FullName, fileName);

        public void Dispose() => directory.Delete(recursive: true);
    }
}
