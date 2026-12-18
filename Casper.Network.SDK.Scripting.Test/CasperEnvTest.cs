using Casper.Network.SDK.Types;
using NUnit.Framework;

namespace Casper.Network.SDK.Scripting.Test;

[TestFixture, NonParallelizable]
public class CasperEnvTest
{
    private readonly Dictionary<string, string?> _original = new();
    private readonly string _workingDirectory = Environment.CurrentDirectory;
    private DirectoryInfo _directory = null!;

    [OneTimeSetUp]
    public void SetUpDirectory()
    {
        _directory = Directory.CreateTempSubdirectory();
        Environment.CurrentDirectory = _directory.FullName;
        File.WriteAllText(".env", """
            NODE_ADDRESS=https://node.example/rpc
            CHAIN_NAME=from-file
            SCRIPT_SETTING="a custom value"
            CSPR_CLOUD_API_KEY=test-cloud-key
            USER_11=user.pem
            NODE_2=node.pem
            """);
    }

    [SetUp]
    public void ClearSettings()
    {
        foreach (var name in new[] { "NODE_ADDRESS", "CHAIN_NAME", "CSPR_CLOUD_API_KEY", "SCRIPT_SETTING",
                                     "USER_11", "NODE_2", "MISSING_SETTING" })
        {
            _original[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [TearDown]
    public void RestoreSettings()
    {
        foreach (var (name, value) in _original)
            Environment.SetEnvironmentVariable(name, value);
    }

    [OneTimeTearDown]
    public void RestoreDirectory()
    {
        Environment.CurrentDirectory = _workingDirectory;
        _directory.Delete(recursive: true);
    }

    [Test]
    public void ReadsFileWithoutChangingProcessEnvironment()
    {
        Assert.That(CasperEnv.Get("SCRIPT_SETTING"), Is.EqualTo("a custom value"));
        Assert.That(Environment.GetEnvironmentVariable("SCRIPT_SETTING"), Is.Null);
        Assert.That(CasperEnv.NodeAddress, Is.EqualTo("https://node.example/rpc"));
        Assert.That(CasperEnv.ChainName, Is.EqualTo("from-file"));
        Environment.SetEnvironmentVariable("CHAIN_NAME", "from-process");
        Assert.That(CasperEnv.ChainName, Is.EqualTo("from-process"));
    }

    [Test]
    public void ReportsMissingOrBlankSettingByName()
    {
        Assert.That(() => CasperEnv.Get("MISSING_SETTING"),
            Throws.InvalidOperationException.With.Message.Contains("MISSING_SETTING"));
        Environment.SetEnvironmentVariable("CHAIN_NAME", " ");
        Assert.That(() => CasperEnv.ChainName, Throws.InvalidOperationException.With.Message.Contains("CHAIN_NAME"));
    }

    [Test]
    public void LoadsPemFilesByPositiveIndex()
    {
        var user = KeyPair.Create(KeyAlgo.ED25519);
        var node = KeyPair.Create(KeyAlgo.SECP256K1);
        user.WriteToPem("user.pem");
        node.WriteToPem("node.pem");

        Assert.That(CasperEnv.User(11).RawBytes, Is.EqualTo(user.RawBytes));
        Assert.That(CasperEnv.Node(2).RawBytes, Is.EqualTo(node.RawBytes));
        Assert.Throws<ArgumentOutOfRangeException>(() => CasperEnv.User(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => CasperEnv.Node(-1));
    }

    [Test]
    public void ClientOnlyRequiresAValidNodeAddress()
    {
        Environment.SetEnvironmentVariable("CHAIN_NAME", " ");
        using var client = CasperEnv.GetClient();
        Environment.SetEnvironmentVariable("NODE_ADDRESS", "file:///tmp/node");
        Assert.That(() => CasperEnv.GetClient(), Throws.InvalidOperationException.With.Message.Contains("NODE_ADDRESS"));
    }

    [TestCase("http://node.example/rpc")]
    [TestCase("http://localhost:11101/rpc")]
    [TestCase("http://127.0.0.1:11101/rpc")]
    public void RejectsHttpWhenCloudKeyIsConfigured(string address)
    {
        Environment.SetEnvironmentVariable("NODE_ADDRESS", address);
        var error = Assert.Throws<InvalidOperationException>(() => CasperEnv.GetClient());
        Assert.That(error!.Message, Does.Contain("HTTPS").And.Contain("CSPR_CLOUD_API_KEY")
            .And.Not.Contain("test-cloud-key"));
    }

    [Test]
    public void AllowsHttpWithoutCloudAuthentication()
    {
        Environment.SetEnvironmentVariable("NODE_ADDRESS", "http://localhost:11101/rpc");
        Environment.SetEnvironmentVariable("CSPR_CLOUD_API_KEY", " ");
        using var client = CasperEnv.GetClient();
    }

    [Test]
    public async Task SendsCloudKeyAfterLoggingTheRequest()
    {
        var transport = new StatusHandler();
        using var log = new StringWriter();
        using var client = CasperEnv.CreateClient(logging: true, transport, log);

        await client.GetNodeStatus();

        Assert.That(transport.Authorization, Is.EqualTo("test-cloud-key"));
        Assert.That(log.ToString(), Does.Contain("info_get_status").And.Contain("api_version")
            .And.Not.Contain("test-cloud-key"));
    }

    [Test]
    public async Task OmitsAuthorizationForBlankKey()
    {
        Environment.SetEnvironmentVariable("NODE_ADDRESS", "http://localhost:11101/rpc");
        Environment.SetEnvironmentVariable("CSPR_CLOUD_API_KEY", " ");
        var transport = new StatusHandler();
        using var client = CasperEnv.CreateClient(logging: false, transport);
        await client.GetNodeStatus();
        Assert.That(transport.Authorization, Is.Null);
    }

    [Test]
    public async Task CachesMajorVersionPerClientIncludingConcurrentCalls()
    {
        var transport = new StatusHandler { Version = "12.1.0" };
        using var http = new HttpClient(transport);
        using var first = new NetCasperClient(CasperEnv.NodeAddress, http);
        using var second = CasperEnv.CreateClient(logging: false, new StatusHandler());

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => CasperEnv.GetApiVersion(first)));
        Assert.That(results, Is.All.EqualTo("12"));
        Assert.That(await CasperEnv.GetApiVersion(second), Is.EqualTo("2"));
        Assert.That(await CasperEnv.GetApiVersion(first), Is.EqualTo("12"));
        Assert.That(transport.Calls, Is.EqualTo(1));
    }

    [Test]
    public async Task RetriesAfterInvalidStatus()
    {
        var transport = new StatusHandler { Version = "" };
        using var http = new HttpClient(transport);
        using var client = new NetCasperClient(CasperEnv.NodeAddress, http);
        Assert.ThrowsAsync<InvalidDataException>(() => CasperEnv.GetApiVersion(client));
        transport.Version = "1.5.8";
        Assert.That(await CasperEnv.GetApiVersion(client), Is.EqualTo("1"));
        Assert.That(transport.Calls, Is.EqualTo(2));
    }

    private sealed class StatusHandler : HttpMessageHandler
    {
        public string Version { get; set; } = "2.0.0";
        public string? Authorization { get; private set; }
        public int Calls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            Authorization = request.Headers.Authorization?.ToString();
            await Task.Yield();
            return new HttpResponseMessage
            {
                Content = new StringContent($$$"""{"jsonrpc":"2.0","id":1,"result":{"api_version":"{{{Version}}}"}}""")
            };
        }
    }
}
