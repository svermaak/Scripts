# VM Traffic Monitoring (Firewalla-like)

A VirtualBox VM that gives per-device bandwidth visibility and history for a home LAN, comparable to a Firewalla Blue / Simple. No router replacement, no managed switch, no inline cabling — the VM joins the LAN as a normal client and uses ARP redirection to pull other devices' traffic through itself, then exposes it in ntopng's web UI.

## Decisions (locked in)

| Decision | Choice | Why |
|---|---|---|
| Capture method | ARP spoof / monitor mode | Plug-and-play, no network rewiring, Firewalla Blue-style |
| Feature scope | Per-device bandwidth + history | Core ask; everything else is out of scope for v1 |
| Stack | Debian 12 + ntopng + bettercap | Lightweight, fits 2 vCPU / 2 GB; ntopng is the de-facto FOSS per-host traffic UI |
| VM size | 2 vCPU, 2 GB RAM, ~20 GB disk | Always-on, sub-Gbps home WAN |
| Hypervisor | VirtualBox | User-specified |

Originally considered OPNsense/pfSense + ntopng, but those distros expect to be inline router/bridge — incompatible with ARP-spoof mode. Switched to plain Debian.

## Architecture

```
       ┌──────────────┐                   ┌───────────────┐
       │   Internet   │                   │  Home Router  │
       └──────┬───────┘                   │   (gateway)   │
              │                           └───┬───────┬───┘
              ▼                               │       │
      ┌───────────────┐    bridged NIC        │       │
      │ VirtualBox VM │◄──────────────────────┘       │
      │ Debian 12     │                               │
      │ ntopng + ARP  │   ARP-spoofs gateway + LAN    │
      │ redirector    │   so client↔gateway traffic   │
      │               │   flows through VM, then      │
      │               │   out the same NIC.           │
      └───────────────┘                               │
                                                      ▼
                                              ┌──────────────┐
                                              │ LAN devices  │
                                              │ (phones, TV, │
                                              │  laptops…)   │
                                              └──────────────┘
```

Traffic is **forwarded** (not just sniffed): VM enables `net.ipv4.ip_forward=1` so spoofed clients keep working. ntopng listens on the bridged interface in promiscuous mode and produces per-host (= per-device) bandwidth, flows, and historical timeseries.

## VirtualBox setup (the part that breaks if you skip it)

1. **Network adapter: Bridged** (not NAT, not Host-only). The VM must get a real LAN IP from your home router's DHCP, on the same broadcast domain as the devices being monitored.
2. **Promiscuous Mode: Allow All** on the bridged adapter. Default is "Deny" and silently drops traffic that's not addressed to the VM's MAC.
3. **Host NIC**: prefer wired Ethernet on the host. Most Wi-Fi drivers refuse promiscuous mode or refuse to forward frames they don't own — Wi-Fi will often half-work and waste hours debugging.
4. Reserve a DHCP lease for the VM on your router so its IP is stable.

## VM build (Debian 12 minimal)

Provisioning will be a single shell script (TBD: `provision.sh`) that, on a fresh Debian netinst:

- Installs: `ntopng`, `redis-server` (ntopng dep), `bettercap`, `tcpdump`, `ethtool`, `iproute2`
- Sets `net.ipv4.ip_forward=1` and `net.ipv4.conf.all.send_redirects=0` persistently in `/etc/sysctl.d/`
- Configures ntopng to:
  - Listen on the bridged interface (e.g. `enp0s3`) in promiscuous mode
  - Persist flows to `/var/lib/ntopng` with a sane retention (e.g. 30 days of minute-resolution timeseries)
  - Bind web UI to `0.0.0.0:3000` with an admin password set on first run
- Installs two systemd units:
  - `arp-redirect.service` — runs bettercap with an `arp.spoof` caplet targeting the gateway + a configurable subnet (default: whole `/24`), with `arp.spoof.fullduplex on`
  - `arp-restore.service` (Type=oneshot, `RemainAfterExit=yes`, `ExecStop=`) — on shutdown, sends corrective ARP replies so devices don't lose connectivity until cache expires
- Enables both at boot, plus `ntopng.service`

## Things that will bite us (call out in the script comments)

- **HTTPS + DoH/DoT**: you'll see *how much* each device sends and to which IPs/SNIs, but not page contents. That matches Firewalla.
- **ARP spoofing is detectable and invasive.** Some routers (UniFi, eero, mesh systems) flag it and may quarantine the VM. Some IoT devices misbehave. Document a kill-switch (`systemctl stop arp-redirect`) prominently.
- **VM is now a single point of failure** for any device it's spoofing. If the VM hard-crashes without `arp-restore` running, devices lose internet until their ARP cache expires (typically 1–20 min). Mitigations: short ARP poison interval, `arp-restore` on shutdown, watchdog that stops spoofing if ntopng dies.
- **Throughput ceiling**: 2 vCPU + userspace ARP forwarding will cap somewhere around a few hundred Mbps. Fine for typical home use; not fine if anyone runs a 1 Gbps speedtest while monitoring.
- **VirtualBox bridged + Wi-Fi host**: see "Host NIC" above. If host is Wi-Fi only, expect to spend a session debugging this; consider a USB Ethernet adapter for the host.
- **Legal/ethical**: only monitor networks you own. This setup actively MITMs every device on the LAN — make sure household members are aware.

## Repo layout (planned)

```
vm-traffic-monitoring/
├── CLAUDE.md                ← this file
├── provision.sh             ← idempotent first-boot setup on Debian 12
├── config/
│   ├── ntopng.conf
│   ├── bettercap-arp.cap    ← bettercap caplet for ARP spoof
│   └── sysctl-forwarding.conf
└── systemd/
    ├── arp-redirect.service
    └── arp-restore.service
```

Nothing in this directory has been written yet except `CLAUDE.md`. `provision.sh` is the next deliverable.

## Out of scope (for v1, may revisit)

- Application/flow identification beyond what nDPI gives ntopng for free
- DNS-based ad/tracker/malware blocking (Pi-hole) — would slot in cleanly later
- Alerts, parental controls, scheduled blocking
- IPv6 (ntopng handles it, but ARP-spoof doesn't apply — would need NDP spoofing, separate problem)
- HA / failover

## Working agreements for Claude on this project

- Develop on branch `claude/vm-traffic-monitoring-VH5VN`. Don't push elsewhere.
- All scripts must be **idempotent** — re-running `provision.sh` on an already-set-up VM should be a no-op, not a re-install.
- Prefer system packages (`apt`) over curl-pipe-bash. ntopng and bettercap are both in Debian.
- Any change that could leave devices ARP-poisoned without a working forwarder must include a corresponding restore/cleanup path. Don't ship a foot-gun.
- Keep the VM's role single-purpose: monitoring. No SSH-as-root, no extra services, no random crontabs.
- When writing the README/runbook, include the exact VirtualBox network settings — that's the #1 thing people get wrong.
