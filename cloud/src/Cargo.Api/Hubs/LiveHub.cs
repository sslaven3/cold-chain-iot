using Microsoft.AspNetCore.SignalR;

namespace Cargo.Api.Hubs;

/// <summary>
/// Live feed for the dashboard (fleet positions, new alerts, verdict changes).
/// TODO: push from the processor via IHubContext&lt;LiveHub&gt; or a Postgres LISTEN bridge.
/// </summary>
public sealed class LiveHub : Hub;
