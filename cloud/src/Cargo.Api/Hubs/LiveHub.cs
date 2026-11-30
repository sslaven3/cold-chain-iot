using Microsoft.AspNetCore.SignalR;

namespace Cargo.Api.Hubs;

/// <summary>
/// Live feed for the dashboard at /hubs/live. Clients only listen: LiveRelay pushes
/// "readings", "alerts", and "shipments" events as the database changes (V009 triggers).
/// </summary>
public sealed class LiveHub : Hub;
