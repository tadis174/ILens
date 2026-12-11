using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Tests;

/// <summary>
/// The handshakes a client opens a connection with. The suite's own client opens each connection
/// with server/discover, as MCP's specification of 2026-07-28 has it, so these tests write the
/// JSON-RPC lines of the older handshake, initialize, to the server's standard input themselves,
/// as a client does whose SDK opens with it, or one whose discovery gave up.
/// </summary>
public sealed class HandshakeTests : IClassFixture<ILensServerFixture>
{
    /// <summary>
    /// How long a test waits for one answer of the server: as long as the suite's client waits for
    /// its first answer, for the reason <see cref="ILensServerFixture.ConnectAsync"/> gives.
    /// </summary>
    private static readonly TimeSpan AnswerLimit = TimeSpan.FromMinutes(10);

    private readonly ILensServerFixture _server;

    public HandshakeTests(ILensServerFixture server) => _server = server;

    // A client that opens with initialize gets the protocol version it asks for and the tools the
    // suite's own client gets, for the newest and the oldest version of that handshake.
    [Theory]
    [InlineData("2025-11-25")]
    [InlineData("2024-11-05")]
    public async Task AClientThatOpensWithInitialize_GetsTheVersionItAsksFor_AndTheTools(string protocolVersion)
    {
        await using var server = RawServer.Start();

        JsonNode answer = await server.Ask("initialize", Initialize(protocolVersion));

        Assert.Equal(protocolVersion, (string?)answer["protocolVersion"]);
        Assert.Equal("ILens", (string?)answer["serverInfo"]?["name"]);
        await server.Notify("notifications/initialized");
        Assert.Equal(await ToolNamesOfTheSuitesClient(), ToolNames(await server.Ask("tools/list", new JsonObject())));
    }

    // A client that opens with server/discover waits a few seconds for its answer and then opens
    // with initialize instead, so a server that starts slowly receives both. Answering the
    // discovery must not settle the connection's protocol: the initialize after it is answered as
    // the connection's first.
    [Fact]
    public async Task AnInitializeAfterADiscovery_IsAnswered()
    {
        await using var server = RawServer.Start();

        await server.Ask("server/discover", Discover());
        JsonNode answer = await server.Ask("initialize", Initialize("2025-11-25"));

        Assert.Equal("2025-11-25", (string?)answer["protocolVersion"]);
        await server.Notify("notifications/initialized");
        Assert.Equal(await ToolNamesOfTheSuitesClient(), ToolNames(await server.Ask("tools/list", new JsonObject())));
    }

    private static JsonObject Initialize(string protocolVersion) => new()
    {
        ["protocolVersion"] = protocolVersion,
        ["capabilities"] = new JsonObject(),
        ["clientInfo"] = ClientInfo(),
    };

    /// <summary>A discovery carries the client's protocol version, identity and capabilities in its metadata.</summary>
    private static JsonObject Discover() => new()
    {
        ["_meta"] = new JsonObject
        {
            ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
            ["io.modelcontextprotocol/clientInfo"] = ClientInfo(),
            ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject(),
        },
    };

    private static JsonObject ClientInfo() => new() { ["name"] = "handshake-test", ["version"] = "1.0" };

    private async Task<string[]> ToolNamesOfTheSuitesClient() =>
        (await _server.Client.ListToolsAsync()).Select(tool => tool.Name).Order().ToArray();

    private static string[] ToolNames(JsonNode toolList) =>
        toolList["tools"]!.AsArray().Select(tool => (string)tool!["name"]!).Order().ToArray();

    /// <summary>An ILens server process spoken to one JSON-RPC line at a time.</summary>
    private sealed class RawServer : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly Task<string> _log;
        private int _lastId;

        private RawServer(Process process)
        {
            _process = process;
            // Read the server's log as it comes, so that a full pipe never stops the server.
            _log = process.StandardError.ReadToEndAsync();
        }

        public static RawServer Start() => new(Process.Start(new ProcessStartInfo(ILensServerFixture.ResolveILensExecutable())
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
        })!);

        /// <summary>
        /// Sends a request and returns its result. An error answer fails the test with the server's
        /// error, a server that ends fails it with the server's log, and one that stays silent past
        /// the limit with the request it did not answer.
        /// </summary>
        public async Task<JsonNode> Ask(string method, JsonObject parameters)
        {
            int id = ++_lastId;
            await Send(method, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
            using var limit = new CancellationTokenSource(AnswerLimit);
            while (true)
            {
                string? line;
                try
                {
                    line = await _process.StandardOutput.ReadLineAsync(limit.Token);
                }
                catch (OperationCanceledException)
                {
                    throw new TimeoutException($"The server did not answer {method} within {AnswerLimit.TotalMinutes} minutes.");
                }
                if (line is null)
                    throw new IOException($"The server closed its output before it answered {method}. Its log:\n{await _log}");
                JsonNode message = JsonNode.Parse(line)!;
                // A message with a method is a request or notification of the server's own, whose
                // id, if any, counts apart from the client's and may be a string.
                if (message["method"] is not null || message["id"] is not JsonValue answered
                    || !answered.TryGetValue(out int answeredId) || answeredId != id)
                    continue;
                if (message["error"] is JsonNode error)
                    Assert.Fail($"The server answered {method} with an error: {error.ToJsonString()}");
                return message["result"]!;
            }
        }

        public Task Notify(string method) => Send(method, new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method });

        private async Task Send(string method, JsonObject message)
        {
            try
            {
                await _process.StandardInput.WriteAsync(message.ToJsonString() + "\n");
                await _process.StandardInput.FlushAsync();
            }
            catch (IOException exception)
            {
                throw new IOException($"The server stopped reading before it was sent {method}. Its log:\n{await _log}", exception);
            }
        }

        public async ValueTask DisposeAsync()
        {
            _process.StandardInput.Close();
            if (!_process.WaitForExit(TimeSpan.FromSeconds(10)))
                _process.Kill();
            await _log;
            _process.Dispose();
        }
    }
}
