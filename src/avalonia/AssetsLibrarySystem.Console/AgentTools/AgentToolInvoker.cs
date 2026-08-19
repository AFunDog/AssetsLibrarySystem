using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AssetsLibrarySystem.Application.AgentTools;

namespace AssetsLibrarySystem.ConsoleHost.AgentTools;

public sealed class AgentToolInvoker(
    AgentToolDispatcher dispatcher,
    ClipExtractionService clipExtractionService)
{
    private AgentToolDispatcher Dispatcher { get; } = dispatcher;
    private ClipExtractionService ClipExtractionService { get; } = clipExtractionService;

    public async Task<AgentToolInvocationResult> InvokeAsync(
        string toolName,
        string argumentsJson,
        string profile = "retrieval",
        CancellationToken ct = default)
    {
        try
        {
            return toolName switch
            {
                AgentToolNames.SearchAssets => await InvokeSearchAsync(argumentsJson, ct).ConfigureAwait(false),
                AgentToolNames.ListLibraries => await InvokeListLibrariesAsync(ct).ConfigureAwait(false),
                AgentToolNames.ExtractClip when !string.Equals(
                    profile,
                    "media",
                    StringComparison.OrdinalIgnoreCase) => Failure(
                        "tool_not_enabled",
                        "extract_clip 仅在 media profile 中启用。"),
                AgentToolNames.ExtractClip => await InvokeExtractClipAsync(argumentsJson, ct).ConfigureAwait(false),
                _ => Failure("invalid_arguments", $"未知工具：{toolName}")
            };
        }
        catch (JsonException ex)
        {
            return Failure("invalid_arguments", $"arguments-json 不是有效参数：{ex.Message}");
        }
    }

    private async Task<AgentToolInvocationResult> InvokeSearchAsync(
        string argumentsJson,
        CancellationToken ct)
    {
        var request = JsonSerializer.Deserialize<SearchAssetsRequest>(argumentsJson, AgentToolJson.Options)
            ?? new SearchAssetsRequest(string.Empty);
        var response = await Dispatcher.SearchAssetsAsync(request, ct).ConfigureAwait(false);
        return Serialize(response, response.Ok ? 0 : ExitCodeFor(response.Error));
    }

    private async Task<AgentToolInvocationResult> InvokeListLibrariesAsync(CancellationToken ct)
    {
        var response = await Dispatcher.ListLibrariesAsync(ct).ConfigureAwait(false);
        return Serialize(response, response.Ok ? 0 : ExitCodeFor(response.Error));
    }

    private async Task<AgentToolInvocationResult> InvokeExtractClipAsync(
        string argumentsJson,
        CancellationToken ct)
    {
        var request = JsonSerializer.Deserialize<ExtractClipRequest>(argumentsJson, AgentToolJson.Options)
            ?? new ExtractClipRequest(string.Empty, 0, 0);
        var response = await ClipExtractionService.ExtractAsync(request, ct).ConfigureAwait(false);
        return Serialize(response, response.Ok ? 0 : ExitCodeFor(response.Error));
    }

    private static AgentToolInvocationResult Failure(string code, string message)
    {
        var response = new AgentToolInvocationFailureResponse(
            AgentToolContract.SchemaVersion,
            Ok: false,
            Data: null,
            new AgentToolError(code, message, Retryable: false),
            Warnings: []);
        return Serialize(response, code == "invalid_arguments" ? 2 : 3);
    }

    private static int ExitCodeFor(AgentToolError? error) =>
        error?.Code == "invalid_arguments" ? 2 : 3;

    private static AgentToolInvocationResult Serialize<T>(T response, int exitCode) => new(
        exitCode,
        JsonSerializer.Serialize(response, AgentToolJson.Options));
}

public sealed record AgentToolInvocationResult(
    int ExitCode,
    string Json);

public sealed record AgentToolInvocationFailureResponse(
    int SchemaVersion,
    bool Ok,
    object? Data,
    AgentToolError Error,
    string[] Warnings);
