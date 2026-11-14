# Atlas (https://atlasgo.io) writes the migrations of the API. db/schema.sql is the source of
# truth of the schema: change it, then let Atlas diff it against db/migrations and write the
# next migration. The API applies db/migrations itself at startup (internal/tenancy).
#
#   atlas migrate diff <name> --env local    # the next migration, from db/schema.sql
#   atlas migrate lint --env local --latest 1 # what the newest migration may break
#   atlas migrate hash --env local           # atlas.sum again, after editing a migration
#   atlas migrate validate --env local       # atlas.sum and the migrations replay cleanly
#
# Atlas computes the diff on a dev database it throws away: PostgreSQL 18 in Docker, or the
# database of ATLAS_DEV_URL (empty, and only for this).

variable "dev" {
  type    = string
  default = getenv("ATLAS_DEV_URL")
}

env "local" {
  src = "file://db/schema.sql"
  dev = var.dev != "" ? var.dev : "docker://postgres/18/dev"
  migration {
    dir = "file://db/migrations"
  }
  format {
    migrate {
      diff = "{{ sql . \"  \" }}"
    }
  }
}
