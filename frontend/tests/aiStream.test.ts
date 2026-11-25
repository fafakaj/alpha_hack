import { expect, it } from 'vitest';
import { readAiStream } from '../src/shared/api/aiStream';

it('shows the rules reply before the model finishes, including split Cyrillic UTF-8', async () => {
  let source!: ReadableStreamDefaultController<Uint8Array>;
  const response = new Response(
    new ReadableStream({
      start: (controller) => {
        source = controller;
      },
    }),
    {
      headers: { 'Content-Type': 'application/x-ndjson' },
    },
  );
  const seen: string[] = [];
  let report!: () => void;
  const preview = new Promise<void>((resolve) => {
    report = resolve;
  });
  const finished = readAiStream<{ text: string }>(response, {
    signal: new AbortController().signal,
    onReply: (reply) => {
      seen.push(reply.text);
      report();
    },
  });
  const first = new TextEncoder().encode('{"text":"Правила"}\n');
  source.enqueue(first.slice(0, 10));
  source.enqueue(first.slice(10));
  await preview;
  expect(seen).toEqual(['Правила']);
  source.enqueue(new TextEncoder().encode('{"text":"Модель"}\n'));
  source.close();
  await expect(finished).resolves.toEqual({ text: 'Модель' });
  expect(seen).toEqual(['Правила', 'Модель']);
});
