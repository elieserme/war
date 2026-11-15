# Atlas (https://atlasgo.io) writes the migrations of the API. db/schema.sql is the source of
# truth of the tables: change it, then let Atlas diff it against db/migrations and write the
# next migration. The API applies db/migrations itself at startup (internal/tenancy).
#
# The free Atlas, without `atlas login`: the extensions and functions, which it diffs only for
# logged-in users, are in db/prelude.sql, written by hand and applied by the API before the
# migrations. Atlas runs through `go run ./cmd/dev atlas`, which gives it a dev database with
# db/prelude.sql applied (an embedded PostgreSQL 18, thrown away at the end):
#
#   mise run migration -- <name>   # atlas migrate diff <name>: the next migration
#   mise run migration:validate    # atlas migrate validate: atlas.sum, and the migrations replay
#                                  # (migrate lint is only for logged-in users: review by hand)
#   mise run migration:hash        # atlas migrate hash: atlas.sum again, after editing one
#   go run ./cmd/dev atlas <command>         # any other, with the same dev database
#
# The dev database is scoped to the schema public (search_path), so Atlas cleans only its
# tables between its steps and keeps the objects of db/prelude.sql; the migrations it writes
# leave public unnamed, and the API runs them with search_path public.

variable "dev" {
  type    = string
  default = getenv("ATLAS_DEV_URL")
}

env "local" {
  src = "file://db/schema.sql"
  dev = var.dev
  migration {
    dir = "file://db/migrations"
  }
  format {
    migrate {
      diff = "{{ sql . \"  \" }}"
    }
  }
}
