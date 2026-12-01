ALTER TABLE catalog.products
    ADD COLUMN IF NOT EXISTS supplier_name varchar(200);
