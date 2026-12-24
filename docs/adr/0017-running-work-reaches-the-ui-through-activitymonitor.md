---
reaches: structure
---

# Running work reaches the UI through ActivityMonitor and a toast host in the layout

## Context

Download and episode-sync progress used to live on dashboard cards, so you only saw it on the
dashboard. The layout (`MainLayout.razor`) renders as static HTML, and each page picks its own
render mode. Progress comes from singleton notifiers (`DownloadProgressNotifier`,
`ProgramRefreshNotifier`) that publish on every ffmpeg tick or queue change.

## Decision

`ActivityMonitor` (singleton, `src/Ruvarr/Activity/`) is the only source of "what is running
now". It reads the notifiers, exposes a snapshot, and broadcasts `ActivityChanged` at most once
per second. `ToastHost`, an `InteractiveServerRenderMode(prerender: false)` island in
`MainLayout`, renders that snapshot as toasts on every page. Failure toasts are left out on the dashboard,
where "Needs you" already lists the same failures; they are still announced there. Enhanced navigation keeps the
island and its circuit alive, so toasts survive page changes, and hidden runs are held in a
circuit-scoped `ToastDismissals` service. The dashboard's episode track reads the same snapshot.

## Consequences

Easier: one place decides what is running. Toasts and the track always agree, and pages
don't subscribe to raw progress events.
Harder: new long-running work shows up only if it reports through `ActivityMonitor`.
`ToastHost` must stay `prerender: false`, because prerendering creates and disposes a
throwaway instance on every navigation request. Turning off enhanced navigation, or making the
layout fully static, would re-create the host on every page and forget hidden runs.

## Revisions
- 2026-12-24 — Failure toasts are left out on the dashboard (#577)
