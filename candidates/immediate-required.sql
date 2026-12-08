BEGIN;
ALTER TABLE orders ADD COLUMN dispatch_method text;
UPDATE orders SET dispatch_method = 'standard';
ALTER TABLE orders ALTER COLUMN dispatch_method SET NOT NULL;
COMMIT;
