using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using Microsoft.Web.WebView2.Core;

namespace JustCode;

internal static class ViewerAssets
{
    internal const string Origin = "https://desktop.justcode.invalid/";
    internal const string Page = Origin + "index.html";
    private static readonly Lazy<Dictionary<string, byte[]>> files = new(Read);

    private static Stream Asset(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new InvalidDataException();

    private static Dictionary<string, byte[]> Read()
    {
        var map = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string file in new[] { "index.html", "viewer.js" })
        {
            using var asset = Asset("viewer/" + file);
            using var bytes = new MemoryStream();
            asset.CopyTo(bytes);
            map[Origin + file] = bytes.ToArray();
        }
        using var archive = Asset("novnc.tgz");
        using var gzip = new GZipStream(archive, CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        while (tar.GetNextEntry() is { } entry)
        {
            if (entry.DataStream == null || !entry.Name.EndsWith(".js", StringComparison.Ordinal) ||
                !(entry.Name.StartsWith("package/core/") || entry.Name.StartsWith("package/vendor/"))) continue;
            using var bytes = new MemoryStream();
            entry.DataStream.CopyTo(bytes);
            map[Origin + entry.Name["package/".Length..]] = bytes.ToArray();
        }
        return map;
    }

    internal const string Terminal = Origin + "terminal.html";
    private static readonly Lazy<Dictionary<string, byte[]>> terminalFiles = new(ReadTerminal);
    private static Dictionary<string, byte[]> ReadTerminal()
    {
        var map = new Dictionary<string, byte[]>();
        foreach (var file in new[] { "terminal.html", "terminal.js", "chat.js", "chat.css" })
        {
            using var src = Asset("viewer/" + file);
            using var data = new MemoryStream();
            src.CopyTo(data);
            map[Origin + file] = data.ToArray();
        }
        foreach (var name in new[] { "xterm.tgz", "fit.tgz" })
        {
            using var archive = Asset(name);
            using var gzip = new GZipStream(archive, CompressionMode.Decompress);
            using var tar = new TarReader(gzip);
            while (tar.GetNextEntry() is { } entry)
            {
                if (entry.Name is not ("package/lib/xterm.js" or "package/css/xterm.css" or "package/lib/addon-fit.js")) continue;
                using var data = new MemoryStream();
                entry.DataStream!.CopyTo(data);
                map[Origin + Path.GetFileName(entry.Name)] = data.ToArray();
            }
        }
        return map;
    }

    internal static void LockDown(CoreWebView2 web, bool terminal = false)
    {
        var page = terminal ? Terminal : Page;
        var assets = terminal ? terminalFiles : files;
        var options = web.Settings;
        options.AreDevToolsEnabled = false;
        options.AreDefaultContextMenusEnabled = false;
        options.AreBrowserAcceleratorKeysEnabled = false;
        options.AreHostObjectsAllowed = false;
        options.IsPasswordAutosaveEnabled = false;
        options.IsGeneralAutofillEnabled = false;
        options.IsZoomControlEnabled = false;
        options.IsStatusBarEnabled = false;
        options.IsWebMessageEnabled = true;
        web.NavigationStarting += (_, e) => e.Cancel = e.Uri != page;
        web.NewWindowRequested += (_, e) => e.Handled = true;
        web.DownloadStarting += (_, e) => e.Cancel = true;
        web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        web.WebResourceRequested += (_, e) =>
        {
            string uri = e.Request.Uri;
            if (e.Request.Method != "GET" || !assets.Value.TryGetValue(uri, out var content))
            {
                e.Response = web.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
                return;
            }
            string type = uri == page ? "text/html" : uri.EndsWith(".css") ? "text/css" : "text/javascript";
            const string headers = "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n" +
                "Content-Security-Policy: default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; " +
                "img-src data: blob:; connect-src 'none'; frame-src 'none'; base-uri 'none'; form-action 'none'\r\n";
            e.Response = web.Environment.CreateWebResourceResponse(new MemoryStream(content, false),
                200, "OK", headers + "Content-Type: " + type + "; charset=utf-8\r\n");
        };
    }
}
