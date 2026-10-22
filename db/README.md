# Database (PostgreSQL 16 + TimescaleDB)

SQL-first schema shared by every service. No EF Core migrations.

- `migrations/VNNN__description.sql` are applied in filename order by the one-shot
  `migrate` container (`migrate.sh`), each in its own transaction, and recorded in
  `schema_migrations`.
- **Never edit a migration that has already run on the VPS.** Add a new `VNNN__` file.
- Reset a local database: `docker compose down -v` (deletes all volumes), then `up`.
- `seed/dev_seed.sql` loads example data (10 shipments covering every verdict) after the
  migrations when `SEED_DEV_DATA=true`. It is not a migration and is applied only once.
  **[`seed/README.md`](seed/README.md) is the schema tour:** what each table holds,
  which service writes it, and queries to run against the seed data.

Connect from a laptop through the SSH tunnel in
[`docs/vps-setup-runbook.md`](../docs/vps-setup-runbook.md#appendix-b-reaching-internal-services-from-your-laptop).
