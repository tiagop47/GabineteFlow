using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace GabineteFlow.Api.Public;

internal sealed class SpaStaticFileProvider(IFileProvider files) : IFileProvider
{
    public IFileInfo GetFileInfo(string subpath)
    {
        var file = files.GetFileInfo(subpath);
        // Inspect the resolved filename so aliases accepted by the underlying provider are covered.
        return string.Equals(file.Name.TrimEnd(' ', '.'), "index.html", StringComparison.OrdinalIgnoreCase)
            ? new NotFoundFileInfo(subpath)
            : file;
    }

    public IDirectoryContents GetDirectoryContents(string subpath) => files.GetDirectoryContents(subpath);

    public IChangeToken Watch(string filter) => files.Watch(filter);
}
