using CodingAssistant.Application.Activity;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using Microsoft.AspNetCore.SignalR;

namespace CodingAssistant.Host.Activity;

/// <summary>
/// Live activity hints (ADR V2-001 §6.7). The hub sits under <c>/api</c>, so the same bearer
/// authentication applies. It is restricted to long polling so the token travels in the
/// Authorization header and never in a URL. Messages carry only a project ID; clients then
/// read events by sequence from the activity endpoint.
/// </summary>
public sealed class ActivityHub : Hub
{
    public const string Path = "/api/activity-hub";
    public const string ActivityAvailable = "ActivityAvailable";

    public Task Watch(string projectId) =>
        Groups.AddToGroupAsync(Context.ConnectionId, GroupName(Parse(projectId)));

    public Task Unwatch(string projectId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(Parse(projectId)));

    internal static string GroupName(ProjectId projectId) => "project:" + projectId.Value;

    private static ProjectId Parse(string projectId)
    {
        try
        {
            return ProjectId.Parse(projectId);
        }
        catch (DomainException)
        {
            throw new HubException(ErrorCode.InvalidId.Code);
        }
    }
}

internal sealed class SignalRActivityNotifier(IHubContext<ActivityHub> hub) : IActivityNotifier
{
    public Task NotifyAsync(ProjectId projectId, CancellationToken cancellation) =>
        hub.Clients.Group(ActivityHub.GroupName(projectId))
            .SendAsync(ActivityHub.ActivityAvailable, projectId.Value, cancellation);
}
