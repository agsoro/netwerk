export type SseHandler = (eventName: string, payload: unknown) => void;
export type SseStatus = 'connecting' | 'connected' | 'reconnecting';
export type SseStatusHandler = (status: SseStatus) => void;

export function createDebounced(fn: () => void, waitMs = 2000): { trigger: () => void; cancel: () => void } {
  let timer: ReturnType<typeof setTimeout> | null = null;
  return {
    trigger: () => {
      if (timer !== null) {
        clearTimeout(timer);
      }
      timer = setTimeout(() => {
        timer = null;
        fn();
      }, waitMs);
    },
    cancel: () => {
      if (timer !== null) {
        clearTimeout(timer);
        timer = null;
      }
    }
  };
}

export class NetwerkSseClient {
  private source: EventSource | null = null;
  private readonly handlers = new Set<SseHandler>();
  private readonly statusHandlers = new Set<SseStatusHandler>();
  private status: SseStatus = 'connecting';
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

  public subscribeStatus(handler: SseStatusHandler): () => void {
    this.statusHandlers.add(handler);
    handler(this.status);
    if (!this.source && !this.disposed) {
      this.connect();
    }
    return () => {
      this.statusHandlers.delete(handler);
    };
  }

  private setStatus(next: SseStatus): void {
    if (this.status === next) return;
    this.status = next;
    this.statusHandlers.forEach((h) => h(next));
  }

  private connect(): void {
    if (this.disposed || typeof EventSource === 'undefined') {
      return;
    }

    this.source = new EventSource('/ntwk/api/sse');
    const events = [
      'device',
      'device_summary',
      'poll_cycle_complete',
      'alarm',
      'alarm_acked',
      'alarm_cleared',
      'test_result',
      'backup',
      'log',
      'heartbeat'
    ];

    this.source.onopen = () => {
      this.setStatus('connected');
    };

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
      this.setStatus('reconnecting');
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

/**
 * Subscribe to a specific set of SSE event topics (or all events when topics is empty or includes '*').
 */
export function subscribeSse(topics: ReadonlyArray<string>, handler: SseHandler): () => void {
  const wildcard = topics.length === 0 || topics.includes('*');
  const topicSet = wildcard ? null : new Set(topics);
  return sseClient.subscribe((eventName, payload) => {
    if (!topicSet || topicSet.has(eventName)) {
      handler(eventName, payload);
    }
  });
}
