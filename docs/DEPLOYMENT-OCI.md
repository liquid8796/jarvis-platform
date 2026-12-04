# OCI deployment runbook — shared VM safety

**No deployment was performed for this source delivery.** The provided archive supplied SSH keys but no host/IP, SSH username/port or trusted host fingerprint. The execution environment also lacked an SSH client and .NET SDK. No key content was printed or included in this source package. Do not paste private keys into chat or source.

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
