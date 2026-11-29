BEGIN;

LOCK TABLE catalog.products IN ACCESS EXCLUSIVE MODE;
CREATE SEQUENCE catalog.product_number_seq AS bigint;

ALTER TABLE catalog.products ADD COLUMN product_number bigint;

WITH numbered AS (
    SELECT id, row_number() OVER (ORDER BY created_at, id) AS product_number
    FROM catalog.products
)
UPDATE catalog.products p
SET product_number = numbered.product_number
FROM numbered
WHERE p.id = numbered.id;

SELECT setval('catalog.product_number_seq', COALESCE(MAX(product_number), 0) + 1, false)
FROM catalog.products;

ALTER SEQUENCE catalog.product_number_seq OWNED BY catalog.products.product_number;
ALTER TABLE catalog.products
    ALTER COLUMN product_number SET NOT NULL,
    ALTER COLUMN product_number SET DEFAULT nextval('catalog.product_number_seq'),
    ADD COLUMN product_code text GENERATED ALWAYS AS (
        'SP' || lpad(product_number::text, greatest(3, length(product_number::text)), '0')
    ) STORED UNIQUE;

COMMIT;
