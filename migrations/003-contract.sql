BEGIN;
SET LOCAL lock_timeout = '5s';
LOCK TABLE orders IN ACCESS EXCLUSIVE MODE;
UPDATE orders SET dispatch_method = 'standard' WHERE dispatch_method IS NULL;
ALTER TABLE orders ALTER COLUMN dispatch_method SET NOT NULL;
COMMIT;
