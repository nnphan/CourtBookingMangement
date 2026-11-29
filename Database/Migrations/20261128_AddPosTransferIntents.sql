CREATE TABLE IF NOT EXISTS sales.transfer_intents (
    payment_code varchar(15) PRIMARY KEY,
    branch_id uuid NOT NULL REFERENCES core.branches(id),
    cashier_id uuid NOT NULL REFERENCES auth.users(id),
    checkout_request jsonb NOT NULL,
    amount numeric(12, 2) NOT NULL CHECK (amount > 0),
    order_id uuid UNIQUE REFERENCES sales.sales_orders(id),
    transaction_identity text UNIQUE,
    review_reason text,
    created_at timestamptz NOT NULL DEFAULT now()
);
