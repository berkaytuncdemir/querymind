import type { WorkloadQuery } from '../api/types';

export interface WorkloadTemplate {
  id: string;
  name: string;
  description: string;
  storageBudgetMegabytes: number;
  writePenaltyWeight: number;
  queries: WorkloadQuery[];
}

/** Templates run against the demo dataset loaded by scripts/seed-demo.sh. Frequencies are executions per hour. */
export const TEMPLATES: readonly WorkloadTemplate[] = [
  {
    id: 'ecommerce',
    name: 'E-Ticaret 1M Satır Darboğazı',
    description: '1M orders, 50k customers: hot customer lookups, top-N listings and OLTP writes.',
    storageBudgetMegabytes: 256,
    writePenaltyWeight: 1,
    queries: [
      {
        id: 'orders-by-customer',
        sql: 'SELECT id, status, total, created_at\nFROM orders\nWHERE customer_id = 4242\nORDER BY created_at DESC\nLIMIT 20',
        frequency: 800,
      },
      {
        id: 'recent-paid',
        sql: "SELECT id, total, created_at\nFROM orders\nWHERE status = 'paid' AND created_at >= '2024-11-01'\nORDER BY created_at DESC\nLIMIT 50",
        frequency: 200,
      },
      {
        id: 'customer-by-email',
        sql: "SELECT id, country, segment\nFROM customers\nWHERE email = 'customer4242@example.com'",
        frequency: 300,
      },
      {
        id: 'mark-shipped',
        sql: "UPDATE orders SET status = 'shipped'\nWHERE id = 123456",
        frequency: 150,
      },
      {
        id: 'new-order',
        sql: "INSERT INTO orders (id, customer_id, status, total, created_at)\nVALUES (2000001, 42, 'new', 99.90, now())",
        frequency: 100,
      },
    ],
  },
  {
    id: 'write-heavy',
    name: 'Yüksek Yazma (Write-Heavy) Log Tablosu',
    description: '500k-row event log ingesting 20k rows per hour; rare reads must earn their write amplification.',
    storageBudgetMegabytes: 256,
    writePenaltyWeight: 1.5,
    queries: [
      {
        id: 'ingest-event',
        sql: "INSERT INTO event_log (tenant_id, event_type, payload, created_at)\nVALUES (17, 'click', '{\"session\": 1}', now())",
        frequency: 20000,
      },
      {
        id: 'tenant-errors',
        sql: "SELECT id, created_at, payload\nFROM event_log\nWHERE tenant_id = 17 AND event_type = 'error'\nORDER BY created_at DESC\nLIMIT 100",
        frequency: 20,
      },
      {
        id: 'tenant-audit',
        sql: 'SELECT id, event_type, created_at\nFROM event_log\nWHERE tenant_id = 42\nORDER BY id DESC\nLIMIT 50',
        frequency: 2,
      },
      {
        id: 'daily-report',
        sql: "SELECT event_type, count(*)\nFROM event_log\nWHERE created_at >= '2024-06-10' AND created_at < '2024-06-11'\nGROUP BY event_type",
        frequency: 1,
      },
      {
        id: 'retention-purge',
        sql: "DELETE FROM event_log\nWHERE created_at < '2024-06-01 01:00'",
        frequency: 2,
      },
    ],
  },
  {
    id: 'analytics',
    name: 'Karmaşık Çoklu JOIN Analitiği',
    description: 'Reporting joins across orders, order_items (~2.5M rows), products and customers.',
    storageBudgetMegabytes: 512,
    writePenaltyWeight: 1,
    queries: [
      {
        id: 'revenue-by-category',
        sql: "SELECT p.category, sum(oi.quantity * oi.unit_price) AS revenue\nFROM orders o\nJOIN order_items oi ON oi.order_id = o.id\nJOIN products p ON p.id = oi.product_id\nWHERE o.created_at >= '2024-12-01' AND o.created_at < '2024-12-08'\n  AND o.status <> 'cancelled'\nGROUP BY p.category\nORDER BY revenue DESC",
        frequency: 30,
      },
      {
        id: 'product-drilldown',
        sql: 'SELECT o.id, o.created_at, oi.quantity\nFROM order_items oi\nJOIN orders o ON o.id = oi.order_id\nWHERE oi.product_id = 1234\nORDER BY o.created_at DESC\nLIMIT 50',
        frequency: 100,
      },
      {
        id: 'vip-spend',
        sql: "SELECT c.id, c.country, sum(o.total) AS spend\nFROM customers c\nJOIN orders o ON o.customer_id = c.id\nWHERE c.segment = 'vip' AND c.country = 'TR'\nGROUP BY c.id, c.country\nORDER BY spend DESC\nLIMIT 20",
        frequency: 20,
      },
    ],
  },
];
