# dfe-api - build and operational shortcuts.
#
# Requires Free Pascal 3.2.2+ (fpc) and the SQLite runtime library.

FPC        ?= fpc
SRC_DIR    := api/src
HORSE_DIR  := vendor/horse/src
BUILD_DIR  := api/lib
BIN_DIR    := api/bin
BIN        := $(BIN_DIR)/dfeapi
MAIN       := api/dfeapi.lpr

FPCFLAGS   := -Mdelphi -O2 -Sh -vw \
              -Fu$(SRC_DIR) -Fu$(HORSE_DIR) \
              -FU$(BUILD_DIR) -FE$(BIN_DIR)

# ACBr is not vendored. Point ACBR_DIR at a compiled ACBr checkout (Lazarus
# packages must have been built) and see README.md before relying on this.
ACBR_DIR   ?= $(HOME)/ACBr
ACBR_UNITS := -Fu$(ACBR_DIR)/Fontes \
              -Fu$(ACBR_DIR)/Fontes/ACBrDFe \
              -Fu$(ACBR_DIR)/Fontes/ACBrDFe/ACBrNFe \
              -Fu$(ACBR_DIR)/Fontes/ACBrDFe/ACBrNFSe \
              -Fu$(ACBR_DIR)/Fontes/ACBrComum \
              -Fu$(ACBR_DIR)/Fontes/ACBrBase \
              -Fu$(ACBR_DIR)/Fontes/ACBrCrypt \
              -Fu$(ACBR_DIR)/Fontes/ACBrOpenSSL \
              -Fu$(ACBR_DIR)/Fontes/ACBrXml

.PHONY: all build acbr run clean test docs docker-build docker-up docker-down docker-logs help

all: build

build: $(BIN)

$(BIN): $(MAIN) $(wildcard $(SRC_DIR)/*.pas) $(wildcard $(HORSE_DIR)/*.pas)
	@mkdir -p $(BUILD_DIR) $(BIN_DIR)
	$(FPC) $(FPCFLAGS) $(MAIN)

acbr:
	@mkdir -p $(BUILD_DIR) $(BIN_DIR)
	$(FPC) $(FPCFLAGS) -dUSE_ACBR $(ACBR_UNITS) $(MAIN)

run: build
	@set -a; [ -f .env ] && . ./.env; set +a; \
	: "$${DFE_API_KEYS:?DFE_API_KEYS is required (cp .env.example .env and set a key)}"; \
	exec $(BIN)

test: build
	./tests/smoke.sh

docs:
	@echo "Swagger UI : http://localhost:$${DFE_PORT:-8080}/docs"
	@echo "OpenAPI    : http://localhost:$${DFE_PORT:-8080}/openapi.yaml"
	@echo "Markdown   : docs/API.md"
	@echo "Start the server with 'make run' or 'make docker-up'."

clean:
	rm -rf $(BUILD_DIR) $(BIN_DIR)

docker-build:
	docker build -t dfe-api:1.0.0 .

docker-up:
	docker compose up -d --build

docker-down:
	docker compose down

docker-logs:
	docker compose logs -f --tail=100

help:
	@echo "Targets:"
	@echo "  build         compile the mock-backend binary ($(BIN))"
	@echo "  acbr          compile with -dUSE_ACBR (set ACBR_DIR)"
	@echo "  run           run locally using .env when present"
	@echo "  test          run the end-to-end smoke tests"
	@echo "  docs          show the documentation URLs"
	@echo "  clean         remove build output"
	@echo "  docker-build  build the container image"
	@echo "  docker-up     start the service with docker compose"
