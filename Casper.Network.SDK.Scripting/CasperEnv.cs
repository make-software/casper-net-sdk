using System.Globalization;
using System.Runtime.CompilerServices;
using Casper.Network.SDK.JsonRpc;
using Casper.Network.SDK.Types;
using DotNetEnv;
using DotNetEnv.Extensions;

namespace Casper.Network.SDK.Scripting;

/// <summary>
/// Reads script settings from the process environment and an optional .env file in the working directory.
/// </summary>
public static class CasperEnv
{
    private static readonly Lazy<IDictionary<string, string>> FileSettings =
        new(() => Env.NoEnvVars().Load().ToDotEnvDictionary());

    private static readonly ConditionalWeakTable<ICasperClient, ApiVersionCache> Versions = new();

    /// <summary>The RPC endpoint configured in NODE_ADDRESS.</summary>
    public static string NodeAddress => Get("NODE_ADDRESS");

    /// <summary>The chain name configured in CHAIN_NAME.</summary>
    public static string ChainName => Get("CHAIN_NAME");

    /// <summary>Reads a required setting. Process variables take precedence over .env values.</summary>
    /// <exception cref="InvalidOperationException">The setting is missing or blank.</exception>
    public static string Get(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var value = Lookup(name);
        return !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Set {name} in the environment or .env file.");
    }

    private static string? Lookup(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return value ?? (FileSettings.Value.TryGetValue(name, out var fromFile) ? fromFile : null);
    }

    /// <summary>Loads the private key PEM file specified by USER_1, USER_2, etc.</summary>
    public static KeyPair User(int index) => LoadKey("USER", index);

    /// <summary>Loads the private key PEM file specified by NODE_1, NODE_2, etc.</summary>
    public static KeyPair Node(int index) => LoadKey("NODE", index);

    private static KeyPair LoadKey(string prefix, int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(index);
        return KeyPair.FromPem(Get($"{prefix}_{index}"));
    }

    /// <summary>
    /// Creates a client for NODE_ADDRESS with optional CSPR_CLOUD_API_KEY authentication.
    /// A non-blank API key requires HTTPS, including for localhost. Dispose the returned client after use.
    /// </summary>
    /// <param name="logging">Write RPC requests and responses to standard output.</param>
    public static NetCasperClient GetClient(bool logging = false) => CreateClient(logging);

    internal static NetCasperClient CreateClient(bool logging, HttpMessageHandler? transport = null,
        TextWriter? log = null)
    {
        var address = NodeAddress;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("NODE_ADDRESS must be an absolute HTTP or HTTPS URL.");

        var key = Lookup("CSPR_CLOUD_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
            key = null;
        else if (uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("NODE_ADDRESS must use HTTPS when CSPR_CLOUD_API_KEY is set.");

        transport ??= new HttpClientHandler();
        // Add credentials inside the logger so they never appear in the logged request headers.
        if (key != null)
            transport = new CloudAuthHandler(key, transport);

        var handler = logging
            ? new RpcLoggingHandler(transport) { LoggerStream = log ?? new StreamWriter(Console.OpenStandardOutput()) }
            : new RpcLoggingHandler(transport);
        return new NetCasperClient(address, handler);
    }

    private sealed class CloudAuthHandler(string key, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            request.Headers.Add("Authorization", key);
            return base.SendAsync(request, token);
        }
    }

    /// <summary>
    /// Returns the major component of the node's RPC api_version, cached per client after a successful lookup.
    /// </summary>
    public static Task<string> GetApiVersion(ICasperClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return Versions.GetOrCreateValue(client).GetAsync(client);
    }

    private sealed class ApiVersionCache
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private string? _major;

        public async Task<string> GetAsync(ICasperClient client)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_major != null)
                    return _major;

                var status = await client.GetNodeStatus().ConfigureAwait(false);
                var major = status.Parse().ApiVersion?.Split('.')[0];
                if (!uint.TryParse(major, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                    throw new InvalidDataException("Node status did not contain a valid api_version.");

                return _major = major;
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
