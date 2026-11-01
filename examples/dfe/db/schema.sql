-- dfe-api SQLite schema.
--
-- The service creates this schema automatically on first start; this file is
-- the canonical reference for operators, migrations and external reporting.

PRAGMA journal_mode = WAL;
PRAGMA synchronous = NORMAL;
PRAGMA foreign_keys = ON;
PRAGMA busy_timeout = 5000;

CREATE TABLE IF NOT EXISTS documents (
  id                 INTEGER PRIMARY KEY AUTOINCREMENT,
  kind               TEXT    NOT NULL,           -- 'nfe' | 'nfse'
  chave              TEXT    NOT NULL,           -- NF-e access key or NFS-e number
  numero             TEXT,
  serie              TEXT,
  cnpj               TEXT,                       -- issuer CNPJ
  status             TEXT    NOT NULL,           -- processing|authorized|rejected|cancelled|error
  cstat              INTEGER DEFAULT 0,
  xmotivo            TEXT,
  protocolo          TEXT,
  codigo_verificacao TEXT,                       -- NFS-e verification code
  link               TEXT,                       -- NFS-e public consultation URL
  ambiente           TEXT,                       -- homologacao | producao
  backend            TEXT,                       -- mock | acbr
  request_id         TEXT,
  idempotency_key    TEXT,
  payload_hash       TEXT,
  xml_sent           TEXT,                       -- request payload as received
  xml_result         TEXT,                       -- authorized XML / protocol
  created_at         TEXT    NOT NULL,
  updated_at         TEXT    NOT NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_documents_kind_chave
  ON documents(kind, chave);

-- The partial index makes Idempotency-Key unique per document kind while
-- leaving documents issued without a key untouched.
CREATE UNIQUE INDEX IF NOT EXISTS ux_documents_idem
  ON documents(kind, idempotency_key) WHERE idempotency_key IS NOT NULL;

CREATE INDEX IF NOT EXISTS ix_documents_created
  ON documents(created_at);

CREATE TABLE IF NOT EXISTS events (
  id          INTEGER PRIMARY KEY AUTOINCREMENT,
  document_id INTEGER NOT NULL,
  event_type  TEXT    NOT NULL,                  -- issue|issue_error|cancel_rejected|cancel_error
  cstat       INTEGER,
  xmotivo     TEXT,
  protocolo   TEXT,
  xml         TEXT,
  request_id  TEXT,
  created_at  TEXT    NOT NULL,
  FOREIGN KEY(document_id) REFERENCES documents(id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS ix_events_document
  ON events(document_id);
