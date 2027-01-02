import { describe, expect, it } from 'vitest';
import { createHttpStatsClient, parseStats } from '../src/lib/statsClient.js';

const respond = (body, ok = true, status = 200) => async () => ({ ok, status, json: async () => body });
const request = { machineId: 'pump1', sensor: 'vibration', minutes: 5 };

describe('statistics client', () => {
  it('builds the URL and computes the average', async () => {
    let url;
    const client = createHttpStatsClient({
      fetchImpl: async (u) => {
        url = u;
        return respond({ count: 4, min: 1, max: 3, sum: 8 })();
      },
    });
    expect(await client(request)).toEqual({ count: 4, min: 1, max: 3, sum: 8, average: 2 });
    expect(url).toBe('/api/machines/pump1/stats?sensor=vibration&minutes=5');
  });
  it('handles an empty window', () => {
    expect(parseStats({ count: 0 }).average).toBeNull();
  });
  it('rejects malformed responses and HTTP errors', async () => {
    expect(() => parseStats({ count: 2, min: 1 })).toThrow(/Invalid/);
    expect(() => parseStats({})).toThrow(/Invalid/);
    await expect(createHttpStatsClient({ fetchImpl: respond({}, false, 404) })(request)).rejects.toThrow('404');
  });
});
