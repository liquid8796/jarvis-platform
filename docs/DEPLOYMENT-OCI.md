# OCI deployment runbook — shared VM safety

## Current production VM connection

Verified on 2026-12-10 from the authorized Windows PC **Liquid**. These are connection identifiers, **not credentials**. If the VM is replaced, or its host key changes, revalidate the new host identity from a separate trusted Oracle Cloud channel before connecting.

| Field | Verified value |
| --- | --- |
| VM / OS user | `jarvis01` / `ubuntu` |
| Current OCI public IPv4 | **`150.230.158.192`** (replaces the old IP for this VM) |
| SSH port / VM architecture | `22` / `aarch64` (`linux-arm64`) |
| Liquid SSH private-key **location only** | `$env:USERPROFILE\.ssh\jarvis_oci_ed25519` (on Liquid: `C:\Users\Liquid\.ssh\jarvis_oci_ed25519`) |
| Liquid known-hosts file | `$env:USERPROFILE\.ssh\known_hosts` |
| Trusted ED25519 host-key fingerprint | `SHA256:aSUGc4N06tgaNMRu3kweOh6OIRnQFjEhwCtahYR4P+k` |
| Public MCP/OAuth origin | `https://jarvis-mcp.auto-hh3d.online` |
| HTTPS Agent origin | `https://150.230.158.192` |
| Local server listener | `http://127.0.0.1:18765` (do not expose publicly) |
| systemd unit | **system** `jarvis-mcp-server.service` (runs as `ubuntu`) |
| Release root | `/opt/jarvis-mcp-server/releases/` |
| Private configuration (never commit) | `/etc/jarvis-mcp-server/server.private.json` |
| Persistent data | `/home/ubuntu/.local/share/jarvis-mcp-server/data` |
| Promotion command on VM | `/usr/local/sbin/jarvis-mcp-promote` |

The same **ED25519** host key was previously trusted on Liquid as `158.180.59.36` and `92.5.130.32`. It was observed again on `150.230.158.192`, fingerprint matched, and the existing public key was pinned to the new IP in Liquid's `known_hosts` on 2026-12-10. This is historical verification, **not** permission to accept unknown changed keys. Do not use `StrictHostKeyChecking=no`, `UserKnownHostsFile=/dev/null`, or blindly trust `ssh-keyscan` results.

From **Liquid PowerShell**, with the already-pinned `known_hosts` entry:

```powershell
$key = Join-Path $env:USERPROFILE '.ssh\jarvis_oci_ed25519'
$knownHosts = Join-Path $env:USERPROFILE '.ssh\known_hosts'
ssh -i $key -o IdentitiesOnly=yes -o BatchMode=yes `
  -o StrictHostKeyChecking=yes -o HostKeyAlgorithms=ssh-ed25519 `
  -o "UserKnownHostsFile=$knownHosts" ubuntu@150.230.158.192

# Safe read-only verification (same SSH arguments):
ssh -i $key -o IdentitiesOnly=yes -o BatchMode=yes `
  -o StrictHostKeyChecking=yes -o HostKeyAlgorithms=ssh-ed25519 `
  -o "UserKnownHostsFile=$knownHosts" ubuntu@150.230.158.192 `
  'hostname; uname -m; systemctl is-active jarvis-mcp-server; curl -fsS http://127.0.0.1:18765/health'
```

If using a **different machine or chat session**, first select and open **Liquid** explicitly in Jarvis, then inspect the current local `known_hosts` and key file. Other PCs may not have this private key or pinned host entry. When the IP changes again, compare the presented host public key against independently verified OCI instance identity; only then add the new IP to `known_hosts`. Do not copy the private key into the repository, a chat, or a deployment archive.

**Existing production deployment:** This is **not** the fresh user-service setup implemented by `scripts/Deploy-Oci.ps1`. Build and test the ARM64 artifact, back up the live SQLite database using SQLite's online backup API (not a plain copy of an active WAL database), and encrypt/restrict backups of OAuth PFX, private JSON and Data Protection keys. Upload the archive over verified SSH, check SHA256, then invoke the installed `jarvis-mcp-promote <archive> <sha256> <version>` as `ubuntu` (it uses narrowly scoped sudo) to update **only** the existing system unit. Verify `/health` reports the new version, OAuth discovery, authenticated MCP endpoint, service journal, and retention of the previous release. Preserve all private production configuration and unrelated services. See [Backup, rollback and cleanup](#backup-rollback-and-cleanup).

The last verified production MCP binary on 2026-12-10 was **1.0.121** (release `1.0.121-20261210053205`, Git commit `7966850`); the repository's next **documentation-only** version increment does **not** mean OCI was deployed to that version. Always re-check live `/health` rather than assuming repository version equals production.

## Before any write

Obtain the exact VM address/user/port and host-key fingerprint through an independent trusted channel. Create a known_hosts file with the verified server public host key. Do not use StrictHostKeyChecking=no or accept an unverified ssh-keyscan result. Determine `aarch64` versus `x86_64`, domain/DNS/TLS, existing ingress layout, memory and listeners. Choose a dedicated non-root deployment account; never deploy under root on a shared VM.

`deploy/preflight.sh` is read-only. It checks prerequisites, architecture, listeners, user systemd and lingering. It stops when 18765 belongs to something other than the Jarvis user service. It does not install packages, reboot, open firewall rules, alter OCI security lists, change another service or invoke sudo. If systemd user lingering is unavailable, have the VM administrator provision the dedicated account before continuing. This script is not a universal zero-touch installer for every OCI image.

## Build and configuration

On a machine with .NET10 SDK, run `scripts/Build.ps1 -Component Server -ServerRuntime linux-arm64` or linux-x64 based on the VM. Self-contained output still needs OS-native dependencies of the .NET runtime/SQLite, which must be reviewed for that image. No VM package manager changes are automatic.

Run PowerShell7 `scripts/New-ServerConfig.ps1` with HTTPS origin, actual remote home and exact OAuth callbacks. It generates **OAuth** signing/encryption certificates plus `server.private.json` in an external private folder. These are not public TLS certificates. Restrict local folder permissions and encrypt backups. Production paths must use the target user's real home. The code refuses an existing private config rather than rotating keys silently.

```powershell
# Values are placeholders, not a discovered VM.
.\scripts\New-ServerConfig.ps1 `
  -PublicOrigin 'https://jarvis.your-domain.example' `
  -RemoteHome '/home/your-deploy-user' `
  -OAuthCallback 'https://exact-client-callback.example/path'

# Default mode is read-only. -Install is a separate, explicit decision.
.\scripts\Deploy-Oci.ps1 `
  -HostName '<verified-host>' -UserName '<deploy-user>' -Port 22 `
  -KeyPath '<private-key-outside-repo>' -KnownHostsPath '<verified-known-hosts>' `
  -Archive '.\artifacts\jarvis-mcp-server-1.0.16-linux-arm64.tar.gz' `
  -PrivateConfigDirectory '<private-config-directory>'
```

Review output before adding `-Install`. The script uploads only this app's artifacts/config and calls the supplied installer. It does not overwrite an existing private server configuration. The scripts themselves have been statically checked, not exercised against a VM; first run in a staging VM is mandatory.

## Isolation model

Application releases: `~/.local/share/jarvis-mcp-server/releases/<release>`; active symlink `current`; persistent data sibling `data`; configuration/PFX `~/.config/jarvis-mcp-server`; user unit `~/.config/systemd/user/jarvis-mcp-server.service`. Bind only `127.0.0.1:18765`, not the public NIC. User unit has memory768MiB, CPU100% (one CPU capacity), TasksMax256 and mode0077. Review resource limits against VM size; no benchmark or capacity guarantee is implied.

Tar entries are validated (no traversal, link or special-device entries), checksum checked, release IDs constrained, and an existing unrelated unit is not overwritten. A health failure attempts rollback of the Jarvis binary symlink only. It cannot roll back data already changed by the application. Server 1.0.103 uses additive database schema **v3**: v2 introduced Tool Catalog publication state and v3 adds `ApplicationSessionTombstones`. Neither migration drops existing tables, but application rollback does not reverse a migrated database, so create and verify a consistent backup before promotion.

## Shared ingress

`deploy/nginx-location.example.conf` is only a reviewed fragment for a **new dedicated TLS virtual host**. It is not a replacement nginx.conf. It supports HTTP streaming without buffering and WebSocket upgrade. Set the real server_name/certificates separately. Check your existing proxy configuration before adding it. Run nginx config validation and reload only after administrator review; no script in this package automatically reloads shared nginx, Caddy, Docker, firewall or OCI networking.

The application trusts forwarded headers from loopback by default. A proxy in another container/network requires an explicit trusted-proxy configuration change; never trust all proxy IPs. Public HTTPS must have a valid certificate covering its DNS name or IP address. Do not open port18765 to the Internet. OCI inbound 443 requirements and TLS certificate issuance are operator tasks.

For direct-IP Agent enrollment, set `Jarvis:AgentOrigin` to an HTTPS IP origin in the existing external private configuration; leave `Jarvis:PublicOrigin` unchanged so OAuth clients keep their issuer/resource. On the existing IP virtual host, proxy `/agent/connect` (including WebSocket upgrades) to `127.0.0.1:18765`, preserve unrelated routes, and include the IP in the application's `AllowedHosts` if host filtering is enabled. Validate and reload the ingress before advertising the new address. Obtain a trusted IP SAN certificate and enable automatic renewal; Caddy's default internal certificate for an IP is not trusted by remote Agents. Let's Encrypt IP certificates use its `shortlived` ACME profile and require a compatible client. Existing Agent installations need only the new Server URL, not a new binary or device enrollment.

## Backup, rollback and cleanup

On the existing `jarvis01` system service, use `sudo` only as needed for installation of the deployment files. Run `jarvis-mcp-promote <archive> <sha256> <version>` as the deployment account. This command is the installed `deploy/promote-existing-service.sh` with `deploy/prune-releases.py` beside it. When staging the scripts yourself, upload both files to the same directory. The repository's `Deploy-Oci.ps1` sends the same cleanup helper for its separate user-service workflow.

Both workflows serialize deployments. After the new process is running and its health check passes, they keep the running release and its immediate predecessor. Cleanup targets only recognized, complete release directories. The application data, certificate storage and backup directories are outside that scope. If the predecessor cannot be verified, cleanup reports a warning and the successful deployment stays active.

Back up SQLite with a consistent SQLite backup operation or stop **only** this user service before copying its DB/WAL/key data. Back up OAuth PFX + configuration + Data Protection keys encrypted together. Do not copy only `jarvis.db` while active WAL transactions exist. Keep at least the previous verified release. After first successful admin creation, remove Bootstrap from the private configuration and retain only approved credentials in your password manager.

For a 1.0.103 promotion, verify the backup with `PRAGMA quick_check`, record the current `SchemaInfo.Version`, then confirm the restarted service reports version 1.0.103 and schema version 3. Verify `ApplicationSessionTombstones` exists before testing deletion synchronization. An older application binary may not understand a newer schema even though the migration is additive; use the reviewed release/backup rollback plan rather than deleting or editing migration rows manually.

Inspect `journalctl --user -u jarvis-mcp-server.service`. To roll back a reviewed release, stop only the Jarvis user unit, point `current` to a known previous application release, and start the same unit. Do not delete data as a troubleshooting step. A service restart disconnects agents/MCP calls and clears in-memory routing. Verify user status, local agent arm and job completion before retrying work.
