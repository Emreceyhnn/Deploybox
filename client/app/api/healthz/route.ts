import { sql } from "drizzle-orm";
import { db } from "@/server/db";
import { redis } from "@/app/lib/redis";

export const dynamic = "force-dynamic";

async function check(fn: () => Promise<unknown>, timeoutMs = 2000) {
  try {
    await Promise.race([
      fn(),
      new Promise((_, reject) => setTimeout(() => reject(new Error("timeout")), timeoutMs)),
    ]);
    return true;
  } catch {
    return false;
  }
}

/**
 * Liveness + dependency check used by CI after each deploy. It returns 503
 * when Postgres or Redis is unreachable — the landing page alone renders
 * fine without either, which is exactly how a broken DATABASE_URL/REDIS_URL
 * previously shipped unnoticed.
 */
export async function GET() {
  const [database, cache] = await Promise.all([
    check(() => db.execute(sql`select 1`)),
    check(async () => {
      // lazyConnect + no offline queue: the first command on a fresh
      // process fails unless the connection is opened explicitly.
      if (redis.status === "wait") await redis.connect();
      return redis.ping();
    }),
  ]);
  const ok = database && cache;

  return Response.json(
    { status: ok ? "ok" : "degraded", database, redis: cache },
    { status: ok ? 200 : 503, headers: { "Cache-Control": "no-store" } },
  );
}
