export type SseHandler = (eventName: string, payload: unknown) => void;

export class NetwerkSseClient {
  private source: EventSource | null = null;
  private readonly handlers = new Set<SseHandler>();
  private reconnectTimer: number | null = null;
  private disposed = false;

  public subscribe(handler: SseHandler): () => void {
    this.handlers.add(handler);
    if (!this.source && !this.disposed) {
      this.connect();
    }
    return () => {
      this.handlers.delete(handler);
    };
  }

  private connect(): void {
    if (this.disposed || typeof EventSource === 'undefined') {
      return;
    }

    this.source = new EventSource('/ntwk/api/sse');
    const events = ['device', 'alarm', 'alarm_acked', 'alarm_cleared', 'test_result', 'backup', 'log', 'heartbeat'];

    for (const ev of events) {
      this.source.addEventListener(ev, (e) => {
        try {
          const parsed = JSON.parse((e as MessageEvent).data);
          this.handlers.forEach((h) => h(ev, parsed));
        } catch {
          // Ignore malformed event
        }
      });
    }

    this.source.onerror = () => {
      this.source?.close();
      this.source = null;
      if (!this.disposed && this.reconnectTimer === null) {
        this.reconnectTimer = window.setTimeout(() => {
          this.reconnectTimer = null;
          this.connect();
        }, 4000);
      }
    };
  }

  public dispose(): void {
    this.disposed = true;
    if (this.reconnectTimer !== null) {
      clearTimeout(this.reconnectTimer);
    }
    this.source?.close();
    this.source = null;
  }
}

export const sseClient = new NetwerkSseClient();
