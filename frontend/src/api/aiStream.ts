export interface AiStreamOptions<T> {
  signal: AbortSignal;
  onReply(reply: T): void;
}

export async function readAiStream<T>(response: Response, options: AiStreamOptions<T>): Promise<T> {
  if (!response.headers.get('content-type')?.includes('application/x-ndjson')) {
    const result: T = await response.json();
    options.signal.throwIfAborted();
    options.onReply(result);
    return result;
  }

  if (!response.body) throw new Error('Сервер вернул пустой ответ');
  const reader = response.body.getReader();
  const decode = new TextDecoder();
  let pending = '';
  let latest: { value: T } | undefined;
  try {
    while (true) {
      const { done, value } = await reader.read();
      options.signal.throwIfAborted();
      pending += decode.decode(value, { stream: !done });
      let end: number;
      while ((end = pending.indexOf('\n')) >= 0) {
        const line = pending.slice(0, end).trim();
        pending = pending.slice(end + 1);
        if (!line) continue;
        const reply = JSON.parse(line) as T;
        latest = { value: reply };
        options.onReply(reply);
      }
      if (done) break;
    }
  } finally {
    reader.releaseLock();
  }
  if (pending.trim() || !latest) throw new Error('Сервер прервал ответ');
  return latest.value;
}
