import { HubConnectionBuilder, HttpTransportType, LogLevel } from '@microsoft/signalr';
import { sessionToken } from './api';

// The server's long-polling transport keeps credentials in Authorization headers.
// The browser receives only project-ID hints; durable data always comes from readback.
export function createActivityConnection(token: () => Promise<string> = sessionToken) {
  return new HubConnectionBuilder()
    .withUrl('/api/activity-hub', {
      transport: HttpTransportType.LongPolling,
      accessTokenFactory: token,
      withCredentials: false,
    })
    .configureLogging(LogLevel.None)
    .build();
}
