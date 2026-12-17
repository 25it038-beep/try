import fs from 'fs';
import path from 'path';
import { fileURLToPath } from 'url';
import { query, closePool } from './pool.js';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);

async function migrate() {
  console.log('Starting database migration...');

  const schemaPath = path.join(__dirname, 'schema.sql');
  const schema = fs.readFileSync(schemaPath, 'utf-8');

  // Split by semicolon (simple approach, works for our schema)
  const statements = schema
    .split(';')
    .map(s => s.trim())
    .filter(s => s.length > 0 && !s.startsWith('--'));

  for (const statement of statements) {
    try {
      await query(statement);
      console.log('Executed:', statement.substring(0, 80) + '...');
    } catch (error) {
      console.error('Migration error:', (error as Error).message);
      console.error('Statement:', statement.substring(0, 200));
      // Continue with other statements
    }
  }

  console.log('Migration completed');
  await closePool();
}

migrate().catch(console.error);