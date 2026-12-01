# VPS Setup Runbook: Rocky Linux 9 on IONOS

SENG650 Cold-Chain Shipment Monitor · single VPS (8 vCPU / 16 GB) · Docker Compose
Team: Sean (admin), Leo · Last updated 2026-11-30

This runbook takes a fresh IONOS Rocky Linux 9 server to a state where the team can log in with passwords and run the project with Docker Compose. Run the steps in order. Commands in `code blocks` are typed into the server's terminal; lines starting with `#` are comments.

> **Conventions**
> - `<SERVER_IP>` = the public IP shown in the IONOS Cloud Panel.
> - Admin accounts: `sean`, `leo`. Service account: `coldchain`. Project folder: `/opt/cold-chain` (the service account's home); the repository is checked out in `/opt/cold-chain/app`.
> - Run every command after Step 2 as your own user with `sudo`, not as root.

---

## Step 0: IONOS Cloud Panel (before logging in)

1. Note the server's **public IP** and the **initial root password** from the Cloud Panel.
2. Open the server's **firewall policy** in the Cloud Panel and allow only these inbound ports:

   | Port | Protocol | Why |
   |---|---|---|
   | 22 | TCP | SSH logins |
   | 80 | TCP | HTTP (Caddy; redirects to HTTPS and gets TLS certificates) |
   | 443 | TCP | HTTPS (dashboard, API, Grafana via Caddy) |

   Do **not** open 5432 (Postgres), 1883/8883 (MQTT), 3000 (Grafana) or 8080 (API). Add 8883 later only if the ESP32 hardware stretch goal needs it.

   This cloud firewall sits in front of the server, so it still protects us when Docker bypasses the server's own firewall (see Step 6).

---

## Step 1: First login as root, update and set the clock

From a Windows terminal (PowerShell or Windows Terminal; OpenSSH is built in), connect as root:

```bash
ssh root@<SERVER_IP>
```

Then:

```bash
# Update everything and reboot if the kernel changed
dnf -y update
dnf -y install vim nano git curl wget tar htop policycoreutils-python-utils
reboot
```

Log back in as root after about a minute, then:

```bash
# Name the server
hostnamectl set-hostname coldchain-vps

# Use UTC: all project timestamps are UTC
timedatectl set-timezone UTC

# Make sure the clock is synchronized (needed for accurate alert-delay measurements)
systemctl enable --now chronyd
timedatectl            # expect: "System clock synchronized: yes"
chronyc tracking       # expect a small "System time" offset (milliseconds)
```

---

## Step 2: Password policy and team accounts

### 2a. Require strong passwords

```bash
# Minimum 14 characters, with at least 3 of 4 character classes
cat > /etc/security/pwquality.conf.d/coldchain.conf <<'EOF'
minlen = 14
minclass = 3
maxrepeat = 3
dictcheck = 1
EOF
```

### 2b. Create the admin users

`wheel` gives sudo rights. Sudo asks for the user's own password.

```bash
useradd -m -G wheel -c "Sean" sean
useradd -m -G wheel -c "Leo"  leo

# Set an initial password for each person (you'll be prompted twice)
passwd sean
passwd leo

# Make Leo choose his own password at first login (Sean sets his own above)
chage -d 0 leo
```

**Handing out passwords:** give each person their initial password directly (in person, by phone, or by a private message that you then delete). Don't post it in the class discussion board or a group chat. Leo is forced to change it the first time he logs in.

### 2c. Test before changing anything else

**Keep the root session open.** In a **second** terminal window:

```bash
ssh sean@<SERVER_IP>
sudo whoami        # enter sean's password; expect: root
```

Only continue once this works.

---

## Step 3: SSH hardening (passwords stay enabled)

Rocky reads files in `/etc/ssh/sshd_config.d/` in alphabetical order, and **the first value it sees wins**. Our file is named `01-…` so it overrides IONOS/cloud-init defaults.

```bash
sudo tee /etc/ssh/sshd_config.d/01-coldchain.conf >/dev/null <<'EOF'
# --- SENG650 Cold-Chain SSH policy ---
PermitRootLogin no
PasswordAuthentication yes
KbdInteractiveAuthentication no
PermitEmptyPasswords no
MaxAuthTries 3
LoginGraceTime 30
ClientAliveInterval 300
ClientAliveCountMax 2
AllowUsers sean leo
X11Forwarding no
EOF

# Check the syntax, then confirm the effective settings
sudo sshd -t && sudo sshd -T | grep -Ei 'permitrootlogin|passwordauthentication|maxauthtries|allowusers'

sudo systemctl reload sshd
```

Test again from a **new** window (`ssh sean@<SERVER_IP>`) before closing the root session. From now on root cannot log in over SSH. Use `sudo`.

> **Adding a teammate later:** create the user (Step 2b), add them to the groups in Step 7, **add their name to `AllowUsers`** in this file, and run `sudo systemctl reload sshd`.

---

## Step 4: Block password guessing with fail2ban

Password logins get constant automated guessing from the internet. fail2ban bans an IP for an hour after 5 failed attempts in 10 minutes.

```bash
sudo dnf -y install epel-release
sudo dnf -y install fail2ban fail2ban-firewalld

sudo tee /etc/fail2ban/jail.local >/dev/null <<'EOF'
[DEFAULT]
bantime  = 1h
findtime = 10m
maxretry = 5
backend  = systemd

[sshd]
enabled = true
EOF

sudo systemctl enable --now fail2ban
sudo fail2ban-client status sshd      # shows failed attempts and banned IPs
```

If a teammate locks themselves out by mistyping, an admin can unban them:

```bash
sudo fail2ban-client set sshd unbanip <THEIR_IP>
```

---

## Step 5: Server firewall (firewalld)

```bash
sudo systemctl enable --now firewalld
sudo firewall-cmd --permanent --add-service=ssh
sudo firewall-cmd --permanent --add-service=http
sudo firewall-cmd --permanent --add-service=https
sudo firewall-cmd --reload
sudo firewall-cmd --list-all
```

---

## Step 6: Install Docker CE (not Podman)

Rocky ships Podman by default; we remove it and use Docker CE so Compose, networking and the outage experiments behave as documented.

```bash
sudo dnf -y remove podman buildah runc
sudo dnf -y install dnf-plugins-core
sudo dnf config-manager --add-repo https://download.docker.com/linux/rhel/docker-ce.repo
sudo dnf -y install docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin

# Cap container log size so long evaluation runs can't fill the disk
sudo mkdir -p /etc/docker
sudo tee /etc/docker/daemon.json >/dev/null <<'EOF'
{
  "log-driver": "json-file",
  "log-opts": { "max-size": "10m", "max-file": "3" }
}
EOF

sudo systemctl enable --now docker
sudo docker run --rm hello-world      # expect "Hello from Docker!"
docker compose version                # expect v2.x
```

> ⚠️ **Docker and firewalls:** any port listed under `ports:` in `docker-compose.yml` is reachable from the internet **even if firewalld doesn't allow it**. Docker manages its own firewall rules. Our rules:
> - Only **Caddy** publishes ports: `80:80` and `443:443`.
> - Postgres, Mosquitto, the API and Grafana have **no `ports:` entry**. Caddy reaches them on Docker's internal network.
> - If a port must be reachable from the server itself (for debugging), bind it to localhost: `"127.0.0.1:5432:5432"`.
> - The IONOS cloud firewall (Step 0) is the backstop.

---

## Step 7: Service account and project folder

`coldchain` owns the deployment. Sean and Leo share it through the `coldchain` group, so either person can work in the folder without switching users.

```bash
# Service account (no password = no direct login; used for ownership and future CI deploys)
sudo useradd -r -m -d /opt/cold-chain -s /bin/bash -c "Cold-chain service" coldchain
sudo usermod -aG docker coldchain

# Shared folder: setgid (the "2") means new files belong to the coldchain group
sudo chown coldchain:coldchain /opt/cold-chain
sudo chmod 2775 /opt/cold-chain

# Team members: can run docker without sudo and edit the project folder
sudo usermod -aG docker,coldchain sean
sudo usermod -aG docker,coldchain leo

# Make new files group-writable for everyone in the group
echo 'umask 0002' | sudo tee /etc/profile.d/coldchain-umask.sh
```

**Log out and back in** so the new groups take effect, then check:

```bash
id                     # should list: wheel docker coldchain
docker ps              # works without sudo
touch /opt/cold-chain/test && ls -l /opt/cold-chain/test && rm /opt/cold-chain/test
```

> ⚠️ Membership in the `docker` group is effectively root access. Only add people who are trusted with sudo.

---

## Step 8: SELinux (leave it on)

```bash
getenforce             # expect: Enforcing. Do not disable it.
```

When `docker-compose.yml` bind-mounts a config file or folder from the repo, add `:Z` (private to one container) or `:z` (shared by several containers) to the mount, or the container gets "permission denied":

```yaml
volumes:
  - ./infra/mosquitto/mosquitto.conf:/mosquitto/config/mosquitto.conf:Z
  - ./infra/caddy/Caddyfile:/etc/caddy/Caddyfile:Z
  - pgdata:/var/lib/postgresql/data      # named volumes need nothing extra
```

Prefer **named volumes** for data (Postgres, Mosquitto persistence, Grafana).

---

## Step 9: Automatic security updates

```bash
sudo dnf -y install dnf-automatic
sudo sed -i 's/^upgrade_type.*/upgrade_type = security/' /etc/dnf/automatic.conf
sudo systemctl enable --now dnf-automatic-install.timer
systemctl list-timers | grep dnf-automatic
```

---

## Step 10: Project secrets

The repository is cloned into `/opt/cold-chain/app` by the `coldchain` user, which holds the repo's read-only GitHub deploy key, so every `git` command there runs as that user (`sudo -u coldchain git pull`).

Passwords for Postgres, Mosquitto, Grafana and so on live in `/opt/cold-chain/app/.env`, **never in git**. The repo contains only `.env.example` with placeholder values.

```bash
cd /opt/cold-chain/app
# copy the example and fill in real values
cp .env.example .env
chmod 640 .env          # readable by the coldchain group only
```

Generate strong random values with:

```bash
openssl rand -base64 24
```

`API_WRITE_KEY` is the key for the API's `POST` endpoints (new shipments, depart and arrive, reviews, acknowledging alerts), sent as `X-Api-Key`. Generate it with `openssl rand -hex 24`. The dashboard asks for it once per browser, and the eval harness and `scripts/demo.sh` read it from `.env`. Left empty, writes are off (403).

`SEED_DEV_DATA=true` in `.env` loads the demo shipments (SHIP-0001 to SHIP-0010) when the
stack starts. Without it the dashboard's shipment list is empty. The seed checks before
it inserts, so it is safe to leave on. To load it once without changing `.env`:

```bash
docker compose run --rm --no-deps -e SEED_DEV_DATA=true migrate
```

### 10a. MQTT passwords and certificates

The broker has two listeners. Trucks and `cargo-ingest` log in on **8883 with X.509 client
certificates**: each certificate's CN (`TRK-01`, ..., `cargo-ingest`) becomes the MQTT
username, so `infra/mosquitto/acl` applies by truck id and no password is sent. Port
**1883 keeps passwords** for the cloud-side tools only (`truck-watch`, `scripts/demo.sh`, the
integration tests). Both are bound to `127.0.0.1` and the Docker networks; neither is open
in the firewall.

Run both scripts as `coldchain`, from the repo folder, after `.env` is filled in:

```bash
sh scripts/make-mqtt-passwd.sh   # infra/mosquitto/passwd, from the .env passwords
sh scripts/make-mqtt-certs.sh    # infra/mosquitto/certs/: CA, broker, TRK-01..NUM_TRUCKS, ingest
docker compose up -d             # or: docker compose restart mosquitto cargo-ingest truck-sim
docker compose logs mosquitto | grep "New client"   # u'TRK-01' ... u'cargo-ingest'
```

Both outputs are gitignored. `make-mqtt-certs.sh` keeps what already exists, so rerun it
after raising `NUM_TRUCKS` and it only adds the new trucks. The CA key
(`infra/mosquitto/certs/ca/ca.key`) is never mounted into a container, and the `certs/`
folder is mode 0700, so other users on the server can't read any of it. Certificates last
365 days (the CA 3 years); `rm -rf infra/mosquitto/certs` and rerun to start over with a
new CA.

To roll the trucks back to passwords without a code change, set `MQTT_PORT: "1883"` and
`MQTT_TLS_DIR: ""` for `truck-sim` in `docker-compose.yml`; for ingest, `Mqtt__Port: "1883"`,
`Mqtt__Password: ${MQTT_INGEST_PASSWORD}`, and no `Mqtt__CertFile`.

---

## Step 11: Final checklist

- [ ] `ssh root@<SERVER_IP>` is **refused**
- [ ] `ssh sean@<SERVER_IP>` and `ssh leo@<SERVER_IP>` work; Leo was forced to change his password
- [ ] `sudo whoami` → `root` for both admins
- [ ] `sudo fail2ban-client status sshd` shows the jail running
- [ ] `sudo firewall-cmd --list-services` → `http https ssh`
- [ ] IONOS cloud firewall allows only 22, 80, 443
- [ ] `docker ps` works without sudo; `docker compose version` shows v2
- [ ] `getenforce` → Enforcing
- [ ] `timedatectl` → UTC, clock synchronized
- [ ] `/opt/cold-chain` owned by `coldchain:coldchain`, mode `drwxrwsr-x`
- [ ] `infra/mosquitto/passwd` and `infra/mosquitto/certs/` exist (Step 10a), and `git status` doesn't list them
- [ ] `.env` has `API_WRITE_KEY` set, and `https://<DOMAIN>/api/health` answers

### Deploying an update

After a PR is merged, from `/opt/cold-chain/app`:

```bash
sudo -u coldchain git pull
docker compose up -d --build   # rebuilds what changed; the migrate service applies new migrations
docker compose ps
```

---

## Appendix A: How teammates connect (Windows)

1. Open **Windows Terminal** or **PowerShell**.
2. Type `ssh leo@<SERVER_IP>` and press Enter.
3. The first time, type `yes` to trust the server.
4. Enter the password Sean gave you. **Nothing appears while you type passwords.** That's normal.
5. On first login you'll be asked for the current password again, then a new password twice (at least 14 characters).
6. Go to the project: `cd /opt/cold-chain/app`.

**Mac/Linux:** same command in Terminal. **GUI option:** [PuTTY](https://www.putty.org/) or VS Code's *Remote - SSH* extension, which also allows editing files on the server.

**Useful commands once logged in**

| Command | What it does |
|---|---|
| `cd /opt/cold-chain/app` | Go to the project |
| `docker compose ps` | List running services |
| `docker compose logs -f cargo-ingest` | Follow one service's logs (Ctrl+C to stop) |
| `docker compose up -d` | Start or update the stack in the background |
| `docker compose down` | Stop the stack (data in volumes is kept) |
| `passwd` | Change your password |
| `exit` | Log out |

## Appendix B: Reaching internal services from your laptop

Postgres and Grafana aren't exposed to the internet. Use an SSH tunnel, then connect to `localhost` on your laptop:

```bash
# Postgres (requires the compose file to bind 127.0.0.1:5432 on the server)
ssh -L 5432:127.0.0.1:5432 leo@<SERVER_IP>
# Leave this window open, then point DBeaver/pgAdmin at localhost:5432
```

## Appendix C: Adding a new team member

```bash
sudo useradd -m -G wheel -c "Full Name" <user>
sudo passwd <user>
sudo chage -d 0 <user>                       # force a password change at first login
sudo usermod -aG docker,coldchain <user>
sudo nano /etc/ssh/sshd_config.d/01-coldchain.conf   # add <user> to AllowUsers
sudo sshd -t && sudo systemctl reload sshd
```

Removing someone: `sudo usermod -L <user>` (lock), remove them from `AllowUsers`, then reload sshd.

## Appendix D: Evaluation harness

The evaluation harness (`eval/`) runs on the VPS because it needs the whole stack. It
needs Python 3.12, which Rocky Linux 9 doesn't ship by default:

```bash
sudo dnf install -y python3.12
```

The rest of its setup and how to run a batch are in `eval/README.md`.
