import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr'

// Live feed from Cargo.Api's LiveHub (/hubs/live): positions, alerts, verdict changes.
export function connectLive() {
  return new HubConnectionBuilder()
    .withUrl('/hubs/live')
    .withAutomaticReconnect()
    .configureLogging(LogLevel.Warning)
    .build()
}
