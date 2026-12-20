# Casper.Network.SDK.Scripting

Use `CasperEnv` in a .NET 8 script or console app to create an RPC client, read network settings and load signing keys. The package brings in the core Casper .NET SDK automatically.

```bash
dotnet add package Casper.Network.SDK.Scripting
```

## Connect to a node

Set `NODE_ADDRESS` in your shell or create a `.env` file in the directory where you run the script.

```dotenv
NODE_ADDRESS=http://localhost:11101/rpc
```

With a local node running, use this `Program.cs` to check its RPC API version.

```csharp
using Casper.Network.SDK.Scripting;

using var client = CasperEnv.GetClient();
var major = await CasperEnv.GetApiVersion(client);
Console.WriteLine($"RPC API major version: {major}");
```

`GetApiVersion` reads `api_version` from `info_get_status`. It returns the major version as a string, such as `"2"` for `2.0.0`. Calls on the same client share the first successful result. Create a new client to check again after a node upgrade.

## Configure accounts and scripts

Add only the settings your script needs. For example, extend the file with the following entries and replace the sample paths with your own.

```dotenv
CHAIN_NAME=casper-net-1
USER_1=./keys/alice.pem
NODE_2=./keys/validator.pem
```

The following `Program.cs` builds, signs and submits a native Delegate transaction on a Casper 2.x network. Use a funded delegator account and a validator that accepts delegations on the configured chain. The example delegates 1,000 CSPR; adjust the amount and payment budget for your network's minimum delegation and fees (1 CSPR = 1,000,000,000 motes).

```csharp
using Casper.Network.SDK.Scripting;
using Casper.Network.SDK.Types;
using Casper.Network.SDK.Utils;

using var client = CasperEnv.GetClient();
var alice = CasperEnv.User(1);
var validator = CasperEnv.Node(2);

var transaction = new Transaction.NativeDelegateBuilder()
    .From(alice.PublicKey)
    .Validator(validator.PublicKey)
    .Amount(1_000_000_000_000)
    .Payment(2_500_000_000)
    .ChainName(CasperEnv.ChainName)
    .Build();

transaction.Sign(alice);
var response = await client.PutTransaction(transaction);
Console.WriteLine($"Submitted delegation: {response.GetTransactionHash()}");
```

`NODE_2` loads a private PEM file, but this transaction uses only the validator's public key; the validator does not sign it. If you do not control the validator, use `PublicKey.FromHexString("<validator-public-key>")` instead of `CasperEnv.Node(2)` and pass that public key directly to `.Validator(...)`. Never request a validator's private key.

The returned hash confirms submission, not successful execution. Use it with `client.GetTransaction` to check the execution result before treating the delegation as complete.

- Process environment variables take precedence. The optional `.env` file is read once on first fallback, without modifying the process environment.
- `Get(name)` throws `InvalidOperationException` naming a missing or blank setting. No settings are required until you use them.
- `User(n)` and `Node(n)` accept positive integers starting at 1. Each call reads the private PEM file at `USER_n` or `NODE_n` using the SDK's `KeyPair.FromPem`. Relative paths resolve from the working directory.
- Keep `.env` and private keys out of version control. Use only trusted working directories and endpoints.

## CSPR.cloud and logging

For CSPR.cloud, set `NODE_ADDRESS` to your HTTPS RPC endpoint and `CSPR_CLOUD_API_KEY` to your API key. The client sends the key in the `Authorization` header to the selected node.

When the key is set, `CasperEnv.GetClient()` rejects HTTP endpoints, including localhost. Before switching to a node that should not receive the key, remove `CSPR_CLOUD_API_KEY` from both the process environment and `.env`.

Use `CasperEnv.GetClient(logging: true)` to print RPC requests and responses to standard output. The client adds the authorization header after logging the request. RPC payloads can still contain sensitive information.
