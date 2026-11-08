# Atlas (https://atlasgo.io) manages the schema of the API: the versioned migrations of
# db/migrations, applied in order and recorded in the atlas_schema_revisions schema.
#
#   atlas migrate apply --env local                  # the database of docker-compose.yml
#   atlas migrate new <name> --env local             # a new, empty migration to write
#   atlas migrate diff <name> --env local --to file://schema.sql   # or one diffed from a schema
#   atlas migrate hash --env local                   # atlas.sum again, after editing a file
#   atlas migrate status --env local
#
# The migrations run as the owner of the database (DATABASE_OWNER_URL), never as the role of
# the API (DATABASE_URL), which is granted the rows only. Atlas computes a diff on a dev
# database it throws away: a PostgreSQL 18 in Docker.

variable "url" {
  type    = string
  default = getenv("DATABASE_OWNER_URL")
}

env "local" {
  url = var.url != "" ? var.url : "postgres://decisao:decisao@localhost:5432/decisao?sslmode=disable"
  dev = "docker://postgres/18/dev?search_path=public"
  migration {
    dir = "file://db/migrations"
  }
}

# The migrate service of the compose files: the URL from the environment
env "deploy" {
  url = var.url
  migration {
    dir = "file://db/migrations"
  }
}
