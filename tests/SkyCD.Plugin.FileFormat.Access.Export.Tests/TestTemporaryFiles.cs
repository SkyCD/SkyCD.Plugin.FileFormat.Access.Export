using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.SDK.Services;

internal sealed class TestTemporaryFiles : IPluginTemporaryFileService
{
    internal static TestTemporaryFiles Instance { get; } = new();

    public IPluginTemporaryFileLease Create(string fileName) =>
        new FileLease(Directory.CreateTempSubdirectory(), fileName);

    public IPluginTemporaryDirectoryLease CreateDirectory(string? parentDirectory = null) =>
        new DirectoryLease(parentDirectory is null
            ? Directory.CreateTempSubdirectory()
            : Directory.CreateDirectory(Path.Combine(parentDirectory, System.Guid.NewGuid().ToString("N"))));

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

    private sealed class DirectoryLease(DirectoryInfo directory) : IPluginTemporaryDirectoryLease
    {
        public string Path => directory.FullName;

        public string GetFilePath(string relativePath) => System.IO.Path.Combine(Path, relativePath);

        public Stream CreateFile(string relativePath) => File.Open(GetFilePath(relativePath), FileMode.CreateNew);

        public string CreateSubdirectory(string relativePath) => Directory.CreateDirectory(GetFilePath(relativePath)).FullName;

        public void Dispose() => directory.Delete(recursive: true);
    }

    private sealed class FileLease(DirectoryInfo directory, string fileName) : IPluginTemporaryFileLease
    {
        public string Path => System.IO.Path.Combine(directory.FullName, fileName);

        public void Dispose() => directory.Delete(recursive: true);
    }
}
