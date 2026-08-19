using System.Threading;
using System.Threading.Tasks;

namespace AssetsLibrarySystem.Application.AgentTools;

public interface IAgentBackendReadiness
{
    string BaseUrl { get; }

    Task EnsureReadyAsync(CancellationToken ct = default);
}
