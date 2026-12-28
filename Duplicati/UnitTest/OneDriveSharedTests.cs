// Copyright (C) 2026, The Duplicati Team
// https://duplicati.com, hello@duplicati.com
//
// Permission is hereby granted, free of charge, to any person obtaining a
// copy of this software and associated documentation files (the "Software"),
// to deal in the Software without restriction, including without limitation
// the rights to use, copy, modify, merge, publish, distribute, sublicense,
// and/or sell copies of the Software, and to permit persons to whom the
// Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS
// OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
// FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Duplicati.Library.Backend;
using Duplicati.Library.DynamicLoader;
using Duplicati.Library.Interface;
using Duplicati.Library.Main;
using Duplicati.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using File = System.IO.File;

#nullable enable

namespace Duplicati.UnitTest;

/// <summary>
/// The shared folder destination signs in as an app that only has access to one folder of a drive.
/// The tests run against a drive that denies every request outside that folder, as Graph does for such an app.
/// </summary>
[TestFixture]
public class OneDriveSharedTests : BasicSetupHelper
{
    private const string DriveId = "b!drive-1_A";
    private const string FolderId = "01SHAREDFOLDER";
    private const string AppFolderId = "01APPFOLDER";

    /// <summary>
    /// A drive in memory, with access to only the shared folder
    /// </summary>
    private sealed class FolderOnlyGraph : ClientCredentialsHttpMessageHandler
    {
        private sealed record Item(string Id, string ParentId, string Name, byte[]? Content);

        private readonly object _lock = new();
        private readonly Dictionary<string, Item> _items = [];
        private readonly bool _appFolder;
        private readonly Dictionary<string, (string ParentId, string Name, MemoryStream Data)> _uploads = [];
        private int _nextId;

        public ConcurrentQueue<string> Requests { get; } = new();
        public ConcurrentQueue<string> TokenRequests { get; } = new();
        public ConcurrentQueue<string> Denied { get; } = new();
        public Func<HttpResponseMessage>? TokenResponse { get; set; }
        public int TokenLifetime { get; set; } = 3600;
        public string? RejectedToken { get; set; }

        /// <param name="appFolder">If the app has access to its app folder, which does not exist yet, and not to the shared folder</param>
        public FolderOnlyGraph(bool appFolder = false) : base("tenant-1", "client-1", "s3cr&t=")
        {
            _appFolder = appFolder;
            if (!appFolder)
                _items[FolderId] = new(FolderId, "parent", "Anna", null);
        }

        public string[] FileNames { get { lock (_lock) return _items.Values.Where(x => x.Content != null).Select(x => x.Name).ToArray(); } }

        protected override async Task<HttpResponseMessage> SendUnauthenticatedAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            HttpResponseMessage response;
            lock (_lock)
                response = Answer(request, body);
            response.RequestMessage = request;
            return response;
        }

        private static HttpResponseMessage Json(HttpStatusCode status, object body)
            => new(status) { Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json") };

        private static object Describe(Item item) => item.Content == null
            ? new { id = item.Id, name = item.Name, folder = new { childCount = 0 } }
            : new { id = item.Id, name = item.Name, size = item.Content.Length, file = new { mimeType = "application/octet-stream" } };

        private HttpResponseMessage Answer(HttpRequestMessage request, byte[] body)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "login.microsoftonline.com")
            {
                TokenRequests.Enqueue(uri.AbsolutePath + "?" + Encoding.UTF8.GetString(body));
                return TokenResponse?.Invoke() ?? Json(HttpStatusCode.OK, new { access_token = $"token-{TokenRequests.Count}", expires_in = TokenLifetime });
            }

            if (uri.Host == "upload.invalid")
            {
                if (request.Headers.Authorization != null)
                    return Json(HttpStatusCode.Unauthorized, new { });
                var upload = _uploads[uri.AbsolutePath];
                if (request.Method == HttpMethod.Delete)
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                upload.Data.Write(body);
                return upload.Data.Length < request.Content!.Headers.ContentRange!.Length
                    ? Json(HttpStatusCode.Accepted, new { })
                    : Json(HttpStatusCode.Created, Describe(Store(upload.ParentId, upload.Name, upload.Data.ToArray())));
            }

            var path = Uri.UnescapeDataString(uri.AbsolutePath);
            Requests.Enqueue($"{request.Method} {path}");
            var token = request.Headers.Authorization?.Parameter;
            if (token == null || token == RejectedToken)
                return Json(HttpStatusCode.Unauthorized, new { });

            if (_appFolder && path == $"/v1.0/drives/{DriveId}/special/approot")
            {
                _items.TryAdd(AppFolderId, new(AppFolderId, "apps", "Duplicati", null));
                return Json(HttpStatusCode.OK, Describe(_items[AppFolderId]));
            }

            var match = Regex.Match(path, $"^/v1.0/drives/{Regex.Escape(DriveId)}/items/([^/:]+)(?::/([^:]+?):?(?=/(?:children|content|createUploadSession)$|$))?(/.*)?$");
            if (!match.Success || !_items.TryGetValue(match.Groups[1].Value, out var item))
            {
                Denied.Enqueue($"{request.Method} {path}");
                return Json(HttpStatusCode.Forbidden, new { error = new { code = "accessDenied" } });
            }

            var action = match.Groups[3].Value;
            var parent = item;
            var name = "";
            foreach (var segment in match.Groups[2].Value.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (item == null)
                    return Json(HttpStatusCode.NotFound, new { });
                parent = item;
                name = segment;
                item = Find(parent.Id, name);
            }

            if (action == "/createUploadSession")
            {
                var key = $"/{++_nextId}";
                _uploads[key] = (parent.Id, name, new MemoryStream());
                return Json(HttpStatusCode.OK, new { uploadUrl = $"https://upload.invalid{key}" });
            }
            if (action == "/content" && request.Method == HttpMethod.Put)
                return Json(HttpStatusCode.Created, Describe(Store(parent.Id, name, body)));
            if (item == null)
                return Json(HttpStatusCode.NotFound, new { });
            if (action == "/content")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(item.Content!) };
            if (action == "/children" && request.Method == HttpMethod.Post)
                return Json(HttpStatusCode.Created, Describe(Store(item.Id, JObject.Parse(Encoding.UTF8.GetString(body))["name"]!.Value<string>()!, null)));
            if (action == "/children")
                return Json(HttpStatusCode.OK, new { value = _items.Values.Where(x => x.ParentId == item.Id).Select(Describe).ToArray() });
            if (request.Method == HttpMethod.Delete)
            {
                _items.Remove(item.Id);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            if (request.Method == HttpMethod.Patch)
                _items[item.Id] = item = item with { Name = JObject.Parse(Encoding.UTF8.GetString(body))["name"]!.Value<string>()! };
            return Json(HttpStatusCode.OK, Describe(item));
        }

        private Item? Find(string parentId, string name)
            => _items.Values.FirstOrDefault(x => x.ParentId == parentId && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));

        private Item Store(string parentId, string name, byte[]? content)
        {
            var item = new Item(Find(parentId, name)?.Id ?? $"item{++_nextId}", parentId, name, content);
            return _items[item.Id] = item;
        }

        // The backends of one test share the drive, so it outlives each of them
        protected override void Dispose(bool disposing) { }
    }

    /// <summary>
    /// The destination on the drive in memory, for the tests that run a whole backup
    /// </summary>
    private sealed class InMemoryShared : OneDriveShared
    {
        public static FolderOnlyGraph Graph = null!;
        public InMemoryShared() { }
        public InMemoryShared(string url, Dictionary<string, string?> options) : base(url, options, Graph) { }
        public override string ProtocolKey => "onedrivesharedtest";
    }

    private static Dictionary<string, string?> Options() => new()
    {
        ["tenant-id"] = "contoso.onmicrosoft.com",
        ["client-id"] = "11111111-2222-3333-4444-555555555555",
        ["client-secret"] = "secret",
        ["drive-id"] = DriveId,
        ["folder-id"] = FolderId,
    };

    private static OneDriveShared CreateForAppFolder(FolderOnlyGraph graph, string path = "", string? folderId = null)
    {
        var options = Options();
        options["folder-id"] = folderId;
        return new($"onedriveshared://{path}", options, graph);
    }

    private static OneDriveShared Create(FolderOnlyGraph graph, string path = "")
        => new($"onedriveshared://{path}", Options(), graph);

    [TestCase("", null, "/v1.0/drives/D/items/01SHAREDFOLDER")]
    [TestCase("", "children", "/v1.0/drives/D/items/01SHAREDFOLDER/children")]
    [TestCase("PC 1/Daily", null, "/v1.0/drives/D/items/01SHAREDFOLDER:/PC%201/Daily")]
    [TestCase("PC 1/Daily", "children", "/v1.0/drives/D/items/01SHAREDFOLDER:/PC%201/Daily:/children")]
    public void PathsStartFromTheSharedFolder(string path, string? action, string expected)
        => Assert.That(Create(new FolderOnlyGraph(), Uri.EscapeDataString(path).Replace("%2F", "/")).RootItemUrl("/v1.0/drives/D", action: action), Is.EqualTo(expected));

    [TestCase("", false)]
    [TestCase("PC1/Daily", false)]
    [TestCase("", true)]
    [TestCase("PC1/Daily", true)]
    public async Task AllOperationsStayInTheFolder(string path, bool appFolder)
    {
        var graph = new FolderOnlyGraph(appFolder);
        using var backend = appFolder ? CreateForAppFolder(graph, path) : Create(graph, path);
        var ct = CancellationToken.None;

        if (path != "")
        {
            Assert.ThrowsAsync<FolderMissingException>(() => backend.TestAsync(false, ct));
            await backend.CreateFolderAsync(ct);
        }
        await backend.TestAsync(true, ct);

        // One file for the single request, and one that is sent in fragments
        foreach (var size in new[] { 1000, 11_000_000 })
        {
            var data = RandomNumberGenerator.GetBytes(size);
            await backend.PutAsync("a.zip", new MemoryStream(data), ct);
            await backend.RenameAsync("a.zip", "b.zip", ct);

            var listed = await backend.ListAsync(ct).ToListAsync();
            Assert.That(listed.Select(x => (x.Name, x.Size)), Is.EqualTo(new[] { ("b.zip", (long)size) }));

            var target = new MemoryStream();
            await backend.GetAsync("b.zip", target, ct);
            Assert.That(target.ToArray(), Is.EqualTo(data));

            await backend.DeleteAsync("b.zip", ct);
            Assert.ThrowsAsync<FileMissingException>(() => backend.GetAsync("b.zip", new MemoryStream(), ct));
        }

        Assert.That(await backend.GetDNSNamesAsync(ct), Is.EquivalentTo(new[] { "graph.microsoft.com", "upload.invalid" }));
        Assert.That(graph.Denied, Is.Empty);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase(" ")]
    public async Task WithoutAFolderIdTheAppFolderIsFoundOnce(string? folderId)
    {
        var graph = new FolderOnlyGraph(appFolder: true);
        using var backend = CreateForAppFolder(graph, folderId: folderId);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => backend.TestAsync(false, CancellationToken.None)));
        Assert.That(graph.Requests.Count(x => x.EndsWith("/special/approot")), Is.EqualTo(1));
    }

    [Test]
    public async Task ANewFolderPathCanBeTheFirstRequestInTheAppFolder()
    {
        var graph = new FolderOnlyGraph(appFolder: true);
        using var backend = CreateForAppFolder(graph, "PC1/Daily");
        await backend.CreateFolderAsync(CancellationToken.None);
        await backend.TestAsync(true, CancellationToken.None);
        Assert.That(graph.Denied, Is.Empty);
    }

    [Test]
    public void AMissingFolderIdIsExplainedWhenThereIsNoAppFolder()
    {
        var graph = new FolderOnlyGraph();
        using var backend = CreateForAppFolder(graph);
        var ex = Assert.ThrowsAsync<UserInformationException>(() => backend.TestAsync(false, CancellationToken.None))!;
        Assert.That(ex.Message, Does.Contain("--folder-id").And.Contain("Files.ReadWrite.AppFolder"));
    }

    [Test]
    public async Task WithAFolderIdTheAppFolderIsNotUsed()
    {
        var graph = new FolderOnlyGraph();
        using var backend = Create(graph);
        await backend.TestAsync(true, CancellationToken.None);
        Assert.That(graph.Requests.Where(x => x.Contains("approot")), Is.Empty);
    }

    [Test]
    public async Task AQuotaThatCannotBeReadIsNotAnError()
    {
        var graph = new FolderOnlyGraph();
        using var backend = Create(graph);
        Assert.That(await backend.GetQuotaInfoAsync(CancellationToken.None), Is.Null);
        Assert.That(graph.Denied, Has.Count.EqualTo(1), "The quota was not asked for");
    }

    [Test]
    public async Task TheTokenIsRequestedOnceAndUsedAgain()
    {
        var graph = new FolderOnlyGraph();
        using var backend = Create(graph);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => backend.TestAsync(false, CancellationToken.None)));

        Assert.That(graph.TokenRequests, Is.EqualTo(new[] {
            "/tenant-1/oauth2/v2.0/token?grant_type=client_credentials&client_id=client-1&client_secret=s3cr%26t%3D&scope=https%3A%2F%2Fgraph.microsoft.com%2F.default"
        }));
    }

    [Test]
    public async Task AnExpiredTokenIsReplaced()
    {
        var graph = new FolderOnlyGraph { TokenLifetime = 60 };
        using var backend = Create(graph);
        await backend.TestAsync(false, CancellationToken.None);
        var before = graph.TokenRequests.Count;
        await backend.TestAsync(false, CancellationToken.None);
        Assert.That(graph.TokenRequests, Has.Count.GreaterThan(before));
    }

    [Test]
    public async Task ARejectedTokenIsReplacedOnTheNextAttempt()
    {
        var graph = new FolderOnlyGraph { RejectedToken = "token-1" };
        using var backend = Create(graph);
        Assert.CatchAsync(() => backend.TestAsync(false, CancellationToken.None));
        await backend.TestAsync(false, CancellationToken.None);
        Assert.That(graph.TokenRequests, Has.Count.EqualTo(2));
    }

    [Test]
    public void AFailedSignInShowsTheReasonAndNotTheSecret()
    {
        var graph = new FolderOnlyGraph
        {
            TokenResponse = () => new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("{\"error\":\"invalid_client\",\"error_description\":\"AADSTS7000222: The client secret is expired\"}")
            }
        };
        using var backend = Create(graph);
        var ex = Assert.ThrowsAsync<UserInformationException>(() => backend.TestAsync(false, CancellationToken.None))!;
        Assert.That(ex.Message, Does.Contain("AADSTS7000222"));
        Assert.That(ex.ToString(), Does.Not.Contain("s3cr"));
        Assert.That(graph.Requests, Is.Empty);
    }

    [Test]
    public void AFailingSignInServerIsNotReportedAsAWrongSetting()
    {
        var graph = new FolderOnlyGraph { TokenResponse = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("<html>") } };
        using var backend = Create(graph);
        Assert.ThrowsAsync<HttpRequestException>(() => backend.TestAsync(false, CancellationToken.None));
    }

    [TestCase("tenant-id")]
    [TestCase("client-id")]
    [TestCase("client-secret")]
    [TestCase("drive-id")]
    public void EveryOptionIsRequired(string name)
    {
        var options = Options();
        options.Remove(name);
        var ex = Assert.Throws<UserInformationException>(() => new OneDriveShared("onedriveshared://", options))!;
        Assert.That(ex.Message, Does.Contain($"--{name}"));
    }

    [TestCase("tenant-id", "a/../b")]
    [TestCase("tenant-id", "..")]
    [TestCase("drive-id", "x/root")]
    [TestCase("folder-id", "x:/y")]
    [TestCase("folder-id", "drive#x")]
    public void AnIdCannotChangeTheRequestUrl(string name, string value)
    {
        var options = Options();
        options[name] = value;
        Assert.Throws<UserInformationException>(() => new OneDriveShared("onedriveshared://", options));
    }

    [Test]
    public void TheBackendIsRegisteredAndTheSecretIsAPassword()
    {
        Assert.That(BackendLoader.Keys, Does.Contain("onedriveshared"));
        var commands = new OneDriveShared().SupportedCommands;
        Assert.That(commands.Single(x => x.Name == "client-secret").Type, Is.EqualTo(CommandLineArgument.ArgumentType.Password));
        Assert.That(commands.Select(x => x.Name), Does.Not.Contain("authid"));
        Assert.That(commands.Select(x => x.Name), Is.Unique);
    }

    [Test]
    public void TheSecretIsKeptWhenThePathIsChanged()
        => Assert.That(QuerystringMasking.IsSameDestination("onedriveshared://PC1?drive-id=a", "onedriveshared://PC2?drive-id=a"), Is.True);

    [TestCase(false)]
    [TestCase(true)]
    public async Task ABackupCanBeRestored(bool appFolder)
    {
        InMemoryShared.Graph = new FolderOnlyGraph(appFolder);
        BackendLoader.AddBackend(new InMemoryShared());
        var source = Path.Combine(DATAFOLDER, "file.bin");
        var data = RandomNumberGenerator.GetBytes(6_000_000);
        File.WriteAllBytes(source, data);

        var options = TestOptions;
        foreach (var x in Options())
            options[x.Key] = x.Value;
        if (appFolder)
            options.Remove("folder-id");

        using (var c = new Controller("onedrivesharedtest://PC1/Daily", options, null))
        {
            var results = await c.BackupAsync([DATAFOLDER]);
            Assert.That(results.Errors, Is.Empty);
            Assert.That(results.Warnings, Is.Empty);
        }

        // Restored without the local database, as on a new computer
        options["restore-path"] = RESTOREFOLDER;
        options["no-local-db"] = "true";
        using (var c = new Controller("onedrivesharedtest://PC1/Daily", options, null))
        {
            var results = await c.RestoreAsync(["*"]);
            Assert.That(results.Errors, Is.Empty);
        }

        Assert.That(File.ReadAllBytes(Directory.GetFiles(RESTOREFOLDER, "file.bin", SearchOption.AllDirectories).Single()), Is.EqualTo(data));
        Assert.That(InMemoryShared.Graph.FileNames.Count(x => x.Contains(".dlist.")), Is.EqualTo(1));
        Assert.That(InMemoryShared.Graph.Denied.Where(x => x != $"GET /v1.0/drives/{DriveId}"), Is.Empty);
    }
}
