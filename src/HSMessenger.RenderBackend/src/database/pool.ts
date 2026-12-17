import pg from 'pg';
import dotenv from 'dotenv';

dotenv.config();

const { Pool } = pg;

export const isDatabaseConfigured = Boolean(process.env.DATABASE_URL?.trim());

let pool: pg.Pool | null = null;

if (isDatabaseConfigured) {
  try {
    pool = new Pool({
      connectionString: process.env.DATABASE_URL,
      max: 20,
      idleTimeoutMillis: 30000,
      connectionTimeoutMillis: 5000,
      ssl: process.env.NODE_ENV === 'production' ? { rejectUnauthorized: false } : false
    });

    pool.on('error', (err: Error) => {
      console.error('Unexpected database pool error:', err);
    });
  } catch (err) {
    console.warn('Database pool initialization failed — using in-memory fallback:', (err as Error).message);
    pool = null;
  }
} else {
  console.warn('[HS Messenger] DATABASE_URL not configured — running with in-memory store');
}

export async function query<T extends pg.QueryResultRow = any>(
  text: string,
  params?: any[]
): Promise<pg.QueryResult<T>> {
  if (!pool) {
    return { rows: [], rowCount: 0, command: '', oid: 0, fields: [] };
  }

  const start = Date.now();
  const result = await pool.query<T>(text, params);
  const duration = Date.now() - start;
  if (process.env.LOG_LEVEL === 'debug') {
    console.log('Executed query', { text: text.substring(0, 100), duration, rows: result.rowCount });
  }
  return result;
}

export async function getClient(): Promise<pg.PoolClient> {
  if (!pool) {
    return {
      query: async () => ({ rows: [], rowCount: 0, command: '', oid: 0, fields: [] }),
      release: () => {}
    } as unknown as pg.PoolClient;
  }
  return pool.connect();
}

export async function transaction<T>(callback: (client: pg.PoolClient) => Promise<T>): Promise<T> {
  const client = await getClient();
  if (!pool) {
    return callback(client);
  }
  try {
    await client.query('BEGIN');
    const result = await callback(client);
    await client.query('COMMIT');
    return result;
  } catch (e) {
    await client.query('ROLLBACK');
    throw e;
  } finally {
    client.release();
  }
}

export async function closePool(): Promise<void> {
  if (pool) {
    await pool.end();
  }
}

export { pool };