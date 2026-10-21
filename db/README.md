# Database (PostgreSQL 16 + TimescaleDB)

SQL-first schema shared by every service. No EF Core migrations.

- `migrations/VNNN__description.sql` are applied in filename order by the one-shot
  `migrate` container (`migrate.sh`), each in its own transaction, and recorded in
  `schema_migrations`.
- **Never edit a migration that has already run on the VPS.** Add a new `VNNN__` file.
- Reset a local database: `docker compose down -v` (deletes all volumes), then `up`.

Connect from a laptop through the SSH tunnel in
[`docs/vps-setup-runbook.md`](../docs/vps-setup-runbook.md#appendix-b-reaching-internal-services-from-your-laptop).
