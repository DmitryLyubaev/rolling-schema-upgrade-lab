BEGIN;
ALTER TABLE orders ADD COLUMN dispatch_method text;
COMMIT;
