BEGIN;
CREATE TABLE orders (
    id text PRIMARY KEY,
    sku text NOT NULL
);
COMMIT;
