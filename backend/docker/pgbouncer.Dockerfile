# PgBouncer for docker-compose.prod.yml: the package of Ubuntu 24.04 (1.22), the version the
# isolation test and the benchmark ran on. The configuration is docker/pgbouncer.ini.
FROM ubuntu:24.04
RUN apt-get update \
    && apt-get install -y --no-install-recommends pgbouncer \
    && rm -rf /var/lib/apt/lists/* \
    && install -d -o postgres -g postgres /run/pgbouncer
COPY --chmod=755 pgbouncer-entrypoint.sh /usr/local/bin/pgbouncer-entrypoint
# PgBouncer refuses to run as root; postgres comes with the package
USER postgres
EXPOSE 6432
ENTRYPOINT ["/usr/local/bin/pgbouncer-entrypoint"]
