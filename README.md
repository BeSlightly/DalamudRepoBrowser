<div align="center">
  <img src="images/logo.png" alt="DalamudRepoBrowser Logo" width="150" />
  <h1>Dalamud Repo Browser</h1>
  <p>Browse and add third-party Dalamud plugin repositories in-game with <code>/xlrepos</code>.</p>
  <p>Fork of <a href="https://github.com/UnknownX7/DalamudRepoBrowser">DalamudRepoBrowser by UnknownX7</a>.</p>

  <a href="https://github.com/BeSlightly/DalamudRepoBrowser/releases"><img src="https://img.shields.io/github/v/release/BeSlightly/DalamudRepoBrowser?style=for-the-badge&color=blue" alt="Latest Release"></a>
  <a href="https://raw.githubusercontent.com/BeSlightly/DalamudRepoBrowser/master/repo.json"><img src="https://img.shields.io/badge/-Plugin_Repo-blue?style=for-the-badge" alt="Custom Repo"></a>
</div>

## About

Pulls the third-party repository & plugin catalog from [Aetherfeed](https://aetherfeed.github.io/) (rebuilt every 6 hours) so you can browse repositories and plugins, filter by language/API/source status, directly install/enable/disable/uninstall plugins, run repository health checks, and clean up unused or broken custom repositories in-game via `/xlrepos`.

**Commands:** `/xlrepos` (optional subcommands: `repos`, `plugins`, `myplugins`, `myrepos`, `unused`, `settings`).

## Privacy & Technical Notes

- **Network requests:** Fetches the Aetherfeed v2 catalog (`catalog.json` & `priority-repos.json`) from GitHub (`raw.githubusercontent.com`), downloads plugin icons on demand from the icon URLs declared in each plugin's manifest (cached locally up to 16 MB; can be disabled in Settings), and probes configured custom repo URLs only when you run a Health Check.
- **Dalamud integration:** Directly managing custom repositories and installing/uninstalling plugins uses reflection against Dalamud's internal `PluginManager` and `DalamudConfiguration` services. If a future Dalamud update changes those internals, catalog browsing continues to work and management actions will show an unavailable notice until updated.

## AI Disclosure

As of DalamudRepoBrowser 4, AI tools were used to assist with development of this plugin (including UI design, refactoring, and code generation).

## Install

Add this URL under Dalamud Settings -> Experimental -> Custom Plugin Repositories:

```
https://github.com/BeSlightly/DalamudRepoBrowser/raw/refs/heads/master/repo.json
```

## Screenshot

<div align="center">
  <img src="images/preview_new.png" alt="Dalamud Repo Browser" width="85%" />
</div>
