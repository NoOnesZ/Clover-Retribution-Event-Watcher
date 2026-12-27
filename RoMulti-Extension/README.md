# Clover Event Watcher (RoMulti Extension)

Official standalone **Clover Retribution Event Watcher** add-on for **RoMulti v1.5.0+**.

## Features
- Built-in Windows WinRT Multi-Pass Color-Isolation OCR (no Python / Tesseract / external APIs).
- DualAuto capture (1st Kingdom bottom-left chat + Jungle top-left chat).
- 30+ Clover Retribution event rules, each set to **Off**, **Notify** or **Ping** with one click, with search and filters.
- Discord Rich Embed alerts with optional chat crop screenshot, Place ID / Job ID / Join URI, Private Server code, and Clover Library map-change alerts.
- Integrated directly into RoMulti's **Extensions** tab: follows Dark/Light theme, shares focus-lock & `PhysicalInputMonitor` safety with RoMulti Anti-AFK, and imports legacy `romulti-config.json` on demand.

## Install in RoMulti
1. Open **RoMulti v1.5.0+** → **Extensions** tab → **Add**.
2. Paste `https://github.com/NoOnesZ/Clover-Retribution-Event-Watcher` (or click **Browse .zip...** to install `CloverEventWatcher-Extension-<version>.zip` locally).
3. Confirm the install prompt and enable the watcher when ready.

## Build & Package
```powershell
powershell -ExecutionPolicy Bypass -File .\package.ps1
powershell -ExecutionPolicy Bypass -File .\test.ps1
```
