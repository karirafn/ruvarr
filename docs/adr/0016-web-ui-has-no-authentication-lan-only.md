---
reaches: non-functional
---

# The web UI has no authentication; Ruvarr runs on the local network only

## Context

Ruvarr runs on a home server and is reachable only from the local network: there is no
reverse proxy, VPN or port forward in front of it. The UI can change settings, trigger
downloads, match programs, and delete programs through the ignore lists. The Sonarr webhook
is already unauthenticated for the same reason (ADR 0014).

## Decision

Ruvarr has no authentication on its UI or endpoints. The network is the trust boundary:
anyone who can reach Ruvarr on the LAN is trusted. API keys stay on the server.
`GetSettingsHandler` replaces each stored key with the `****` sentinel before the Settings
page sees it, and `SaveSettingsHandler` keeps the stored key when the sentinel comes back.

## Consequences

Easier: no login page, no credential storage, and `/health` and the Sonarr webhook need no
exemptions.
Harder: anyone on the LAN can change settings, trigger downloads, and delete programs.
Exposing Ruvarr beyond the LAN (reverse proxy, Tailscale, port forward) requires revisiting
this decision first. The `****` sentinel is the only thing keeping API keys out of the
browser. A page or endpoint that reads `RuvarrSettings` straight from `ISettingsStore` and
renders it would leak the keys.
