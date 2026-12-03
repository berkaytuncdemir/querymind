-- QueryMind demo dataset used by the dashboard's workload templates.
--   e-commerce: customers (50k), products (5k), orders (1M), order_items (~2.5M)
--   write-heavy: event_log (500k)
-- Deterministic (no random()), so benchmarks are reproducible. Run with psql (VACUUM needs autocommit).
\set ON_ERROR_STOP on

DROP TABLE IF EXISTS order_items, orders, products, customers, event_log CASCADE;

CREATE TABLE customers (
    id integer PRIMARY KEY,
    email text NOT NULL,
    country text NOT NULL,
    segment text NOT NULL,
    created_at timestamptz NOT NULL
);
INSERT INTO customers
SELECT g,
       'customer' || g || '@example.com',
       (ARRAY['TR', 'DE', 'US', 'GB', 'FR', 'NL', 'ES', 'IT'])[1 + g % 8],
       (ARRAY['consumer', 'business', 'vip'])[1 + (g % 10 = 0)::int + (g % 100 = 0)::int],
       timestamptz '2021-01-01' + (g::bigint * 1531 % 1051200) * interval '1 minute'
FROM generate_series(1, 50000) AS g;

CREATE TABLE products (
    id integer PRIMARY KEY,
    sku text NOT NULL UNIQUE,
    category text NOT NULL,
    price numeric(10, 2) NOT NULL
);
INSERT INTO products
SELECT g, 'SKU-' || lpad(g::text, 6, '0'),
       (ARRAY['books', 'electronics', 'garden', 'toys', 'fashion', 'sports', 'beauty', 'grocery'])[1 + g % 8],
       5 + (g * 37 % 995)
FROM generate_series(1, 5000) AS g;

CREATE TABLE orders (
    id bigint PRIMARY KEY,
    customer_id integer NOT NULL REFERENCES customers (id),
    status text NOT NULL,
    total numeric(12, 2) NOT NULL,
    created_at timestamptz NOT NULL
);
INSERT INTO orders
SELECT g,
       1 + (g::bigint * 7919) % 50000,
       (ARRAY['new', 'paid', 'shipped', 'delivered', 'cancelled'])[1 + g % 5],
       (g % 100000) / 100.0,
       timestamptz '2024-01-01' + ((g::bigint * 104729) % 525600) * interval '1 minute'
FROM generate_series(1, 1000000) AS g;

CREATE TABLE order_items (
    order_id bigint NOT NULL REFERENCES orders (id),
    line_no smallint NOT NULL,
    product_id integer NOT NULL REFERENCES products (id),
    quantity integer NOT NULL,
    unit_price numeric(10, 2) NOT NULL,
    PRIMARY KEY (order_id, line_no)
);
INSERT INTO order_items
SELECT o, l, 1 + (o * 31 + l * 977) % 5000, 1 + (o + l) % 4, 5 + ((o * 31 + l * 977) % 5000 * 37 % 995)
FROM generate_series(1, 1000000) AS o
CROSS JOIN LATERAL generate_series(1, 1 + (o % 4)::int) AS l;

CREATE TABLE event_log (
    id bigserial PRIMARY KEY,
    tenant_id integer NOT NULL,
    event_type text NOT NULL,
    payload jsonb NOT NULL,
    created_at timestamptz NOT NULL
);
INSERT INTO event_log (tenant_id, event_type, payload, created_at)
SELECT 1 + g % 200,
       (ARRAY['login', 'click', 'purchase', 'error', 'logout'])[1 + g % 5],
       jsonb_build_object('session', g % 9973, 'value', g % 1000),
       timestamptz '2024-06-01' + g * interval '2 seconds'
FROM generate_series(1, 500000) AS g;

VACUUM ANALYZE customers;
VACUUM ANALYZE products;
VACUUM ANALYZE orders;
VACUUM ANALYZE order_items;
VACUUM ANALYZE event_log;
