{ The migrations of the local database (docs/12 §7), in order: the app applies those past the
  schema_version of meta, each in a transaction. A migration is never changed once released; a
  change is a new one at the end. }
unit uSchema;

{$mode objfpc}{$H+}

interface

const
  Migrations: array[0..0] of string = (
    // 1: the state of the sync and the queue of what goes up (the mirrored tables come with the sync, F12.4)
    'CREATE TABLE sync_state (' +
    '  entity TEXT PRIMARY KEY,' +
    '  cursor TEXT,' +
    '  synced_at TEXT' +
    ');' +
    'CREATE TABLE outbox (' +
    '  id TEXT PRIMARY KEY,' +
    '  kind TEXT NOT NULL,' +
    '  entity_id TEXT NOT NULL,' +
    '  body TEXT NOT NULL,' +
    '  status TEXT NOT NULL DEFAULT ''pending'' CHECK (status IN (''pending'', ''sent'', ''conflict'')),' +
    '  attempts INTEGER NOT NULL DEFAULT 0,' +
    '  next_try_at TEXT,' +
    '  error TEXT,' +
    '  created_at TEXT NOT NULL,' +
    '  sent_at TEXT' +
    ');' +
    'CREATE INDEX ix_outbox_status ON outbox (status, created_at);'
  );

implementation

end.
