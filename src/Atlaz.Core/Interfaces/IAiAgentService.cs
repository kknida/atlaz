using Atlaz.Core.Models;

namespace Atlaz.Core.Interfaces;

public interface IAiAgentService
{
    Task<AiActionPlan> PlanActionAsync(
        string userMessage,
        AiAgentConfig config,
        IEnumerable<WebAppProfile> savedProfiles,
        CancellationToken ct = default);
}
